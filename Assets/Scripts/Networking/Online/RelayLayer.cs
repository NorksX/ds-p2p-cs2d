// Shared between the Unity client and the headless test peer. No UnityEngine here.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using LiteNetLib.Layers;

/// <summary>How traffic to one remote endpoint currently travels.</summary>
public enum PathKind
{
    Pending,  // we have sent, nothing came back yet
    Direct,   // something arrived straight from that endpoint: the hole is open
    Relayed   // traffic is tunnelled through the rendezvous server
}

/// <summary>
/// Transparent relay fallback, implemented as a LiteNetLib packet layer.
///
/// Every packet LiteNetLib sends or receives passes through this class, which may rewrite the
/// destination/source endpoint. For an endpoint in "relayed" mode, an outbound packet to
/// peer P is wrapped as [RelayMagic][P.ip][P.port][original packet] and sent to the server
/// instead; the server rewrites the header to the *sender's* public endpoint and forwards it
/// to P, whose layer unwraps it and reports it as coming from that sender.
///
/// The result: every peer keeps exactly one identity endpoint (its public ip:port as the
/// server observes it), whether its packets travel directly or via the relay. NetManager,
/// NetPeer, the roster, RTT probing and host migration all keep working on plain endpoints
/// and never learn a relay exists.
///
/// Fallback rule (per remote endpoint): after <see cref="FallbackAfterPackets"/> sends and
/// <see cref="FallbackAfterSeconds"/> with nothing received from it, switch to relay. A peer
/// that receives a relayed frame from X also switches X to relay, so both directions agree.
/// A path never goes back from Relayed to Direct within a socket's lifetime (kept simple).
///
/// Thread safety: LiteNetLib calls the two Process* methods from its receive thread and from
/// whichever thread sends (main thread, logic thread). All state is behind one lock.
/// </summary>
public sealed class RelayLayer : PacketLayerBase
{
    public int FallbackAfterPackets = 4;
    public double FallbackAfterSeconds = 2.0;

    /// A pause this long between sends ends an attempt: the next send starts counting afresh.
    /// Without it, a joiner that gave up and returns minutes later would be judged on the old,
    /// unanswered packets and go straight to the relay.
    public double AttemptIdleResetSeconds = 5.0;

    private readonly object gate = new object();
    // Keyed on (IPv4, port) packed into a long, NOT on IPEndPoint: LiteNetLib passes NetPeer
    // instances (an IPEndPoint subclass whose GetHashCode differs on .NET 8) as endpoints.
    private readonly Dictionary<long, PathState> paths = new Dictionary<long, PathState>();
    private readonly Queue<KeyValuePair<IPEndPoint, PathKind>> changes = new Queue<KeyValuePair<IPEndPoint, PathKind>>();

    private IPEndPoint server;
    private bool forceRelay;

    private sealed class PathState
    {
        public IPEndPoint endPoint;
        public long firstSendTimestamp;
        public long lastSendTimestamp;
        public int sendsWithoutReply;
        public bool directOnly; // the server said this peer is not registered: relaying cannot reach it
        public PathKind kind = PathKind.Pending;
    }

    public RelayLayer() : base(OnlineProtocol.RelayHeaderSize) { }

    /// <summary>Relay/rendezvous server. Null disables the layer entirely (LAN mode).</summary>
    public IPEndPoint Server
    {
        get { lock (gate) return server; }
        set { lock (gate) server = value; }
    }

    /// <summary>Set when our own NAT is symmetric: punching cannot work, relay everything.</summary>
    public bool ForceRelay
    {
        get { lock (gate) return forceRelay; }
        set { lock (gate) forceRelay = value; }
    }

    /// <summary>Forget every path. Call whenever the socket is stopped: a new socket means new NAT mappings.</summary>
    public void Reset()
    {
        lock (gate)
        {
            paths.Clear();
            changes.Clear();
        }
    }

    /// <summary>Pre-select relay for an endpoint known to be unreachable directly (e.g. a symmetric-NAT host).</summary>
    public void MarkRelayed(IPEndPoint endPoint)
    {
        if (endPoint.AddressFamily != AddressFamily.InterNetwork)
            return;
        lock (gate)
            SetKind(GetOrAdd(endPoint), endPoint, PathKind.Relayed);
    }

    /// <summary>
    /// The server refused to relay to this endpoint (NORELAY): it is not using the service, e.g.
    /// a host joined by typing its address. Never relay to it - direct is the only possible path.
    /// </summary>
    public void MarkDirectOnly(IPEndPoint endPoint)
    {
        if (endPoint.AddressFamily != AddressFamily.InterNetwork)
            return;
        lock (gate)
        {
            PathState state = GetOrAdd(endPoint);
            if (state.directOnly)
                return;
            state.directOnly = true;
            state.sendsWithoutReply = 0;
            SetKind(state, endPoint, PathKind.Pending);
        }
    }

    public PathKind GetPath(IPEndPoint endPoint)
    {
        lock (gate)
            return endPoint.AddressFamily == AddressFamily.InterNetwork && paths.TryGetValue(Key(endPoint), out PathState s) ? s.kind : PathKind.Pending;
    }

    public List<KeyValuePair<IPEndPoint, PathKind>> Snapshot()
    {
        var list = new List<KeyValuePair<IPEndPoint, PathKind>>();
        lock (gate)
        {
            foreach (var s in paths.Values)
                list.Add(new KeyValuePair<IPEndPoint, PathKind>(s.endPoint, s.kind));
        }
        return list;
    }

    /// <summary>Path transitions since the last call. Drain from the main thread for logging/UI.</summary>
    public bool TryDequeueChange(out IPEndPoint endPoint, out PathKind kind)
    {
        lock (gate)
        {
            if (changes.Count > 0)
            {
                var c = changes.Dequeue();
                endPoint = c.Key;
                kind = c.Value;
                return true;
            }
        }
        endPoint = null;
        kind = PathKind.Pending;
        return false;
    }

    public override void ProcessOutBoundPacket(ref IPEndPoint endPoint, ref byte[] data, ref int offset, ref int length)
    {
        lock (gate)
        {
            if (!Eligible(endPoint))
                return;

            PathState state = GetOrAdd(endPoint);
            bool relay;

            if (state.directOnly)
            {
                relay = false;
            }
            else if (forceRelay)
            {
                if (state.kind != PathKind.Relayed)
                    SetKind(state, endPoint, PathKind.Relayed);
                relay = true;
            }
            else if (state.kind == PathKind.Pending)
            {
                long now = Stopwatch.GetTimestamp();
                if (state.sendsWithoutReply > 0 &&
                    (now - state.lastSendTimestamp) / (double)Stopwatch.Frequency > AttemptIdleResetSeconds)
                    state.sendsWithoutReply = 0; // a new attempt, not a continuation of an old one

                if (state.sendsWithoutReply == 0)
                    state.firstSendTimestamp = now;
                state.sendsWithoutReply++;
                state.lastSendTimestamp = now;

                double waited = (now - state.firstSendTimestamp) / (double)Stopwatch.Frequency;
                if (state.sendsWithoutReply > FallbackAfterPackets && waited >= FallbackAfterSeconds)
                    SetKind(state, endPoint, PathKind.Relayed);

                relay = state.kind == PathKind.Relayed;
            }
            else
            {
                relay = state.kind == PathKind.Relayed;
            }

            if (!relay)
                return;

            // The packet buffer is allocated with ExtraPacketSizeForLayer spare bytes, so the
            // payload can be shifted right to make room for the header. BlockCopy is overlap-safe.
            Buffer.BlockCopy(data, offset, data, offset + OnlineProtocol.RelayHeaderSize, length);
            WriteHeader(data, offset, endPoint);
            length += OnlineProtocol.RelayHeaderSize;
            endPoint = server;
        }
    }

    public override void ProcessInboundPacket(ref IPEndPoint endPoint, ref byte[] data, ref int length)
    {
        lock (gate)
        {
            if (server == null || endPoint == null)
                return;

            if (endPoint.Equals(server))
            {
                if (length <= OnlineProtocol.RelayHeaderSize || data[0] != OnlineProtocol.RelayMagic)
                    return; // a control message from the server - leave it to LiteNetLib

                IPEndPoint source = ReadHeader(data);
                Buffer.BlockCopy(data, OnlineProtocol.RelayHeaderSize, data, 0, length - OnlineProtocol.RelayHeaderSize);
                length -= OnlineProtocol.RelayHeaderSize;
                endPoint = source;

                // Our peer had to relay to us, so we relay back: both directions agree.
                PathState relayed = GetOrAdd(source);
                relayed.directOnly = false; // it reached us through the relay, so it is registered
                if (relayed.kind != PathKind.Relayed)
                    SetKind(relayed, source, PathKind.Relayed);
                return;
            }

            if (!Eligible(endPoint))
                return;

            PathState state = GetOrAdd(endPoint);
            state.sendsWithoutReply = 0;
            if (state.kind == PathKind.Pending)
                SetKind(state, endPoint, PathKind.Direct);
        }
    }

    // Caller holds the lock.
    private bool Eligible(IPEndPoint endPoint)
    {
        if (server == null || endPoint == null)
            return false;
        if (endPoint.AddressFamily != AddressFamily.InterNetwork)
            return false; // relay header is IPv4-only
        if (endPoint.Address.Equals(server.Address))
            return false; // the server itself (main and probe port) is always direct
        return IsPublic(endPoint.Address); // the relay cannot reach LAN/loopback addresses anyway
    }

    /// <summary>Public IPv4, i.e. a path the relay could carry. LAN, loopback and CGNAT space are not.</summary>
    public static bool IsPublic(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork)
            return false;
        byte[] b = address.GetAddressBytes();
        if (b[0] == 10 || b[0] == 127) return false;
        if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return false;
        if (b[0] == 192 && b[1] == 168) return false;
        if (b[0] == 169 && b[1] == 254) return false;
        if (b[0] == 100 && b[1] >= 64 && b[1] <= 127) return false; // CGNAT shared space (RFC 6598)
        return true;
    }

    private PathState GetOrAdd(IPEndPoint endPoint)
    {
        long key = Key(endPoint);
        if (!paths.TryGetValue(key, out PathState state))
        {
            // Keep a private copy: LiteNetLib may reuse or subclass endpoint instances.
            state = new PathState { endPoint = new IPEndPoint(endPoint.Address, endPoint.Port) };
            paths[key] = state;
        }
        return state;
    }

    private static long Key(IPEndPoint endPoint)
    {
        byte[] b = endPoint.Address.GetAddressBytes();
        long ip = ((long)b[0] << 24) | ((long)b[1] << 16) | ((long)b[2] << 8) | b[3];
        return (ip << 16) | (uint)endPoint.Port;
    }

    private void SetKind(PathState state, IPEndPoint endPoint, PathKind kind)
    {
        state.kind = kind;
        changes.Enqueue(new KeyValuePair<IPEndPoint, PathKind>(new IPEndPoint(endPoint.Address, endPoint.Port), kind));
    }

    public static void WriteHeader(byte[] buffer, int offset, IPEndPoint endPoint)
    {
        buffer[offset] = OnlineProtocol.RelayMagic;
        byte[] ip = endPoint.Address.GetAddressBytes();
        Buffer.BlockCopy(ip, 0, buffer, offset + 1, 4);
        buffer[offset + 5] = (byte)(endPoint.Port >> 8);
        buffer[offset + 6] = (byte)endPoint.Port;
    }

    public static IPEndPoint ReadHeader(byte[] buffer)
    {
        byte[] ip = new byte[4];
        Buffer.BlockCopy(buffer, 1, ip, 0, 4);
        int port = (buffer[5] << 8) | buffer[6];
        return new IPEndPoint(new IPAddress(ip), port);
    }
}
