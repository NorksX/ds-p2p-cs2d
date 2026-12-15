using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using LiteNetLib;
using LiteNetLib.Utils;

/// <summary>
/// Headless stand-in for the Unity game, for the NAT testbed.
///
/// It speaks the same rendezvous protocol as OnlineLobby.cs and runs the same RelayLayer, and
/// reproduces the traffic pattern of the game that matters for NAT traversal:
///   * client -> host connection through the online lobby (JOIN / PUNCH),
///   * host distributes a roster of public endpoints (like SessionRosterMessage),
///   * every peer pings every other peer connectionless (like HostQualityMonitor),
///   * clients dial each other directly (like DialSurvivors during host migration),
///   * 30 Hz game traffic (inputs up, state down).
/// It then prints one RESULT line per remote peer and exits non-zero on any failure.
///
/// Usage: Peer --server 198.51.100.10:7000 --role host|join --name A [--seconds 30]
/// </summary>
public static class Program
{
    public static int Main(string[] args)
    {
        var opts = new Dictionary<string, string>();
        for (int i = 0; i + 1 < args.Length; i += 2)
            opts[args[i].TrimStart('-')] = args[i + 1];

        string[] s = opts["server"].Split(':');
        var server = new IPEndPoint(IPAddress.Parse(s[0]), int.Parse(s[1]));
        var peer = new TestPeer(server, opts["role"] == "host", opts["name"],
            opts.TryGetValue("seconds", out string sec) ? int.Parse(sec) : 30);
        return peer.Run();
    }
}

public sealed class TestPeer : INetEventListener
{
    private readonly IPEndPoint server;
    private readonly IPEndPoint probeServer;
    private readonly bool isHost;
    private readonly string name;
    private readonly int seconds;
    private readonly RelayLayer relay = new RelayLayer();
    private readonly NetManager net;
    private readonly NetDataWriter w = new NetDataWriter();
    private readonly Stopwatch clock = Stopwatch.StartNew();

    private int welcomePort = -1, probedPort = -1;
    private long cookie;
    private byte nat = OnlineProtocol.NatUnknown;
    private string publicEp = "";
    private bool joinSent;
    private IPEndPoint hostEp;

    // roster: public endpoint -> name (host's view, distributed to everyone)
    private readonly Dictionary<string, string> roster = new Dictionary<string, string>();
    private readonly Dictionary<string, int> pongs = new Dictionary<string, int>();
    private readonly Dictionary<string, int> gamePackets = new Dictionary<string, int>();
    private readonly HashSet<string> connected = new HashSet<string>();
    private readonly List<string> log = new List<string>();

    public TestPeer(IPEndPoint server, bool isHost, string name, int seconds)
    {
        this.server = server;
        probeServer = new IPEndPoint(server.Address, server.Port + OnlineProtocol.ProbePortOffset);
        this.isHost = isHost;
        this.name = name;
        this.seconds = seconds;
        net = new NetManager(this, relay) { UnconnectedMessagesEnabled = true, DisconnectTimeout = 10000, IPv6Enabled = false };
    }

    private double Now => clock.Elapsed.TotalSeconds;
    private void Log(string m) => Console.WriteLine($"[{name} {Now,5:F1}s] {m}");

    public int Run()
    {
        net.Start();
        relay.Server = server;
        Log($"socket on local port {net.LocalPort}, role {(isHost ? "host" : "joiner")}");

        double nextHello = 0, nextHost = 0, nextList = 0, nextPing = 0, nextRoster = 0, nextGame = 0, meshAt = isHost ? double.MaxValue : 10;
        bool meshDialled = false;

        while (Now < seconds)
        {
            net.PollEvents();
            while (relay.TryDequeueChange(out IPEndPoint ep, out PathKind kind))
                Log($"path {ep} -> {kind}");

            if (Now >= nextHello)
            {
                nextHello = Now + 5;
                SendHello();
                if (nat == OnlineProtocol.NatUnknown) { Begin(OnlineProtocol.Probe); Send(probeServer); }
            }

            if (isHost && Now >= nextHost)
            {
                nextHost = Now + 2;
                Begin(OnlineProtocol.Host); w.Put("lobby-" + name); w.Put(name + "'s game"); w.Put(roster.Count + 1); w.Put(4); w.Put(nat); Send(server);
            }

            // From 2 s on, so the hosts are listed; once a second, as the game does.
            if (!isHost && !joinSent && nat != OnlineProtocol.NatUnknown && Now > 2 && Now >= nextList)
            {
                nextList = Now + 1;
                Begin(OnlineProtocol.List); Send(server);
            }

            if (isHost && Now >= nextRoster)
            {
                nextRoster = Now + 1;
                BroadcastRoster();
            }

            if (Now >= nextPing)
            {
                nextPing = Now + 1;
                foreach (string ep in roster.Keys)
                {
                    if (ep == publicEp) continue;
                    BeginPeer("PING"); w.Put(name);
                    Send(Parse(ep));
                }
            }

            if (!meshDialled && Now >= meshAt)
            {
                meshDialled = true;
                foreach (string ep in roster.Keys)
                {
                    if (ep == publicEp || (hostEp != null && ep == hostEp.ToString())) continue;
                    Log($"mesh: dialling {roster[ep]} at {ep}");
                    net.Connect(Parse(ep), "");
                }
            }

            if (Now >= nextGame)
            {
                nextGame = Now + 1.0 / 30;
                var g = new NetDataWriter();
                g.Put((byte)1);
                g.Put(new byte[isHost ? 300 : 100]);
                foreach (NetPeer p in net.ConnectedPeerList)
                    p.Send(g, DeliveryMethod.Sequenced);
            }

            Thread.Sleep(5);
        }

        return Summarise();
    }

    private void BroadcastRoster()
    {
        var r = new NetDataWriter();
        r.Put((byte)2);
        var entries = new List<(string ep, string n)>();
        foreach (NetPeer p in net.ConnectedPeerList)
            if (roster.TryGetValue(p.ToString(), out string n)) entries.Add((p.ToString(), n));
        r.Put(entries.Count);
        foreach (var e in entries) { r.Put(e.ep); r.Put(e.n); }
        foreach (NetPeer p in net.ConnectedPeerList)
            p.Send(r, DeliveryMethod.ReliableOrdered);
    }

    private int Summarise()
    {
        int failures = 0;
        Log($"SUMMARY nat={NatName(nat)} public={publicEp} relayForced={relay.ForceRelay}");
        foreach (var kv in roster)
        {
            if (kv.Key == publicEp) continue;
            IPEndPoint ep = Parse(kv.Key);
            pongs.TryGetValue(kv.Key, out int pg);
            gamePackets.TryGetValue(kv.Key, out int gp);
            bool isConnected = connected.Contains(kv.Key);
            bool ok = pg > 0 && isConnected && gp > 0;
            if (!ok) failures++;
            Console.WriteLine($"RESULT {name} -> {kv.Value} path={relay.GetPath(ep)} pongs={pg} connected={isConnected} gamePackets={gp} {(ok ? "OK" : "FAIL")}");
        }
        if (roster.Count == 0)
        {
            Console.WriteLine($"RESULT {name} -> nobody FAIL");
            failures++;
        }
        net.Stop();
        return failures == 0 ? 0 : 1;
    }

    private static string NatName(byte n) => n == OnlineProtocol.NatEndpointIndependent ? "cone" : n == OnlineProtocol.NatSymmetric ? "symmetric" : "unknown";

    // ---------------------------------------------------------------- unconnected

    public void OnNetworkReceiveUnconnected(IPEndPoint from, NetPacketReader reader, UnconnectedMessageType type)
    {
        string tag = reader.GetString();

        if (from.Address.Equals(server.Address))
        {
            switch (tag)
            {
                case OnlineProtocol.Cookie:
                    cookie = reader.GetLong();
                    SendHello();
                    break;
                case OnlineProtocol.Welcome:
                    string ip = reader.GetString(); welcomePort = reader.GetInt();
                    publicEp = $"{ip}:{welcomePort}";
                    Classify();
                    break;
                case OnlineProtocol.Probed:
                    probedPort = reader.GetInt();
                    Classify();
                    break;
                case OnlineProtocol.Lobbies:
                    if (joinSent) break;
                    int count = reader.GetInt();
                    if (count == 0) break;
                    string lobbyId = reader.GetString();
                    joinSent = true;
                    Begin(OnlineProtocol.Join); w.Put(lobbyId); Send(server);
                    Log($"joining {lobbyId}");
                    break;
                case OnlineProtocol.Joining:
                {
                    reader.GetString();
                    hostEp = new IPEndPoint(IPAddress.Parse(reader.GetString()), reader.GetInt());
                    byte hostNat = reader.GetByte();
                    if (hostNat == OnlineProtocol.NatSymmetric || nat == OnlineProtocol.NatSymmetric)
                        relay.MarkRelayed(hostEp);
                    Log($"dialling host {hostEp} (host nat {NatName(hostNat)})");
                    net.Connect(hostEp, "");
                    break;
                }
                case OnlineProtocol.NoRelay:
                    relay.MarkDirectOnly(new IPEndPoint(IPAddress.Parse(reader.GetString()), reader.GetInt()));
                    break;
                case OnlineProtocol.Punch:
                {
                    var target = new IPEndPoint(IPAddress.Parse(reader.GetString()), reader.GetInt());
                    byte joinerNat = reader.GetByte();
                    if (joinerNat == OnlineProtocol.NatSymmetric || nat == OnlineProtocol.NatSymmetric)
                        relay.MarkRelayed(target);
                    Log($"punching towards {target} (joiner nat {NatName(joinerNat)})");
                    new Thread(() =>
                    {
                        var pw = new NetDataWriter();
                        pw.Put(OnlineProtocol.PunchPacket);
                        for (int i = 0; i < 6; i++) { net.SendUnconnectedMessage(pw, target); Thread.Sleep(150); }
                    }) { IsBackground = true }.Start();
                    break;
                }
            }
            return;
        }

        if (tag == "PING")
        {
            BeginPeer("PONG"); w.Put(name); Send(from);
        }
        else if (tag == "PONG")
        {
            string key = from.ToString();
            pongs[key] = pongs.TryGetValue(key, out int c) ? c + 1 : 1;
        }
    }

    private void Classify()
    {
        if (welcomePort < 0 || probedPort < 0 || nat != OnlineProtocol.NatUnknown) return;
        nat = welcomePort == probedPort ? OnlineProtocol.NatEndpointIndependent : OnlineProtocol.NatSymmetric;
        relay.ForceRelay = nat == OnlineProtocol.NatSymmetric;
        Log($"NAT classified: {NatName(nat)} (public {publicEp}, probe port {probedPort})");
        SendHello();
    }

    // ---------------------------------------------------------------- connected

    public void OnConnectionRequest(ConnectionRequest request) => request.Accept();

    public void OnPeerConnected(NetPeer peer)
    {
        string ep = peer.ToString();
        connected.Add(ep);
        Log($"connected {ep} (path {relay.GetPath(peer)})");

        // Identify ourselves, like JoinLobbyRequest.
        var hello = new NetDataWriter();
        hello.Put((byte)3); hello.Put(name);
        peer.Send(hello, DeliveryMethod.ReliableOrdered);
    }

    public void OnPeerDisconnected(NetPeer peer, DisconnectInfo info)
    {
        // Peers finish at slightly different times, so "connected" means "was connected".
        Log($"disconnected {peer} ({info.Reason})");
    }

    public void OnNetworkReceive(NetPeer peer, NetPacketReader reader, byte channel, DeliveryMethod method)
    {
        string ep = peer.ToString();
        byte kind = reader.GetByte();
        switch (kind)
        {
            case 1:
                gamePackets[ep] = gamePackets.TryGetValue(ep, out int c) ? c + 1 : 1;
                break;
            case 2: // roster from host
                int n = reader.GetInt();
                for (int i = 0; i < n; i++)
                {
                    string e = reader.GetString(), nm = reader.GetString();
                    if (e != publicEp) roster[e] = nm;
                }
                break;
            case 3: // identity
                string who = reader.GetString();
                roster[ep] = who; // host learns joiners' public endpoints exactly as the game's RebuildRoster does
                break;
        }
    }

    public void OnNetworkError(IPEndPoint endPoint, SocketError socketError) => Log($"socket error {socketError} {endPoint}");
    public void OnNetworkLatencyUpdate(NetPeer peer, int latency) { }

    // ---------------------------------------------------------------- helpers

    private void Begin(string tag) { w.Reset(); w.Put(tag); w.Put(OnlineProtocol.GameKey); w.Put(cookie); } // to the server
    private void BeginPeer(string tag) { w.Reset(); w.Put(tag); }
    private void SendHello() { Begin(OnlineProtocol.Hello); w.Put(name); w.Put(nat); Send(server); }
    private void Send(IPEndPoint to) => net.SendUnconnectedMessage(w, to);

    private static IPEndPoint Parse(string ep)
    {
        int i = ep.LastIndexOf(':');
        return new IPEndPoint(IPAddress.Parse(ep.Substring(0, i)), int.Parse(ep.Substring(i + 1)));
    }
}
