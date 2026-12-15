// Also compiled by the server tests and the NAT testbed: no UnityEngine.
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
/// Relay fallback as a LiteNetLib packet layer. A packet to a relayed peer is wrapped as
/// [magic][peer ip][peer port][packet] and sent to the server, which forwards it naming the sender.
/// Every peer keeps one endpoint either way, so the rest of the game never sees the relay.
/// Per peer: relay after FallbackAfterPackets sends and FallbackAfterSeconds with no reply; never back.
/// Called from several threads, so all state is behind one lock.
/// </summary>
public sealed class RelayLayer : PacketLayerBase
{
    public int FallbackAfterPackets = 4;
    public double FallbackAfterSeconds = 2.0;

    /// A pause this long between sends starts a new attempt, so an old failed join isn't counted.
    public double AttemptIdleResetSeconds = 5.0;

    private readonly object gate = new object();
    // Packed (ip, port), not IPEndPoint: LiteNetLib's NetPeer endpoints hash differently on .NET 8.
    private readonly Dictionary<long, PathState> paths = new Dictionary<long, PathState>();
    private readonly Queue<KeyValuePair<IPEndPoint, PathKind>> changes = new Queue<KeyValuePair<IPEndPoint, PathKind>>();

    private IPEndPoint server;
    private bool forceRelay;

    private sealed class PathState
    {
        public long firstSendTimestamp;
        public long lastSendTimestamp;
        public int sendsWithoutReply;
        public bool directOnly; // server said NORELAY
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

    /// <summary>Forget every path; call when the socket stops (new socket, new NAT mappings).</summary>
    public void Reset()
    {
        lock (gate)
        {
            paths.Clear();
            changes.Clear();
        }
    }

    /// <summary>Relay from the start, e.g. to a symmetric-NAT host.</summary>
    public void MarkRelayed(IPEndPoint endPoint)
    {
        if (endPoint.AddressFamily != AddressFamily.InterNetwork)
            return;
        lock (gate)
            SetKind(GetOrAdd(endPoint), endPoint, PathKind.Relayed);
    }

    /// <summary>Server said NORELAY (peer not registered, e.g. joined by address): never relay to it.</summary>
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

    /// <summary>Path changes since the last call, for logs and UI on the main thread.</summary>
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
                    state.sendsWithoutReply = 0; // a new attempt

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

            // The buffer has ExtraPacketSizeForLayer spare bytes: shift right to fit the header.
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
                    return; // server control message, for LiteNetLib

                IPEndPoint source = ReadHeader(data);
                Buffer.BlockCopy(data, OnlineProtocol.RelayHeaderSize, data, 0, length - OnlineProtocol.RelayHeaderSize);
                length -= OnlineProtocol.RelayHeaderSize;
                endPoint = source;

                // It relayed to us, so we relay back.
                PathState relayed = GetOrAdd(source);
                relayed.directOnly = false; // came through the relay, so it's registered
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
            return false; // the server itself is always direct
        return IsPublic(endPoint.Address); // the relay can't reach LAN addresses
    }

    /// <summary>Public IPv4: not LAN, loopback or CGNAT space.</summary>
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
            state = new PathState();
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
