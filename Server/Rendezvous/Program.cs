using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using LiteNetLib.Utils;

namespace Rendezvous
{
    /// <summary>
    /// Lobby list, NAT introduction and relay on one UDP port; port+1 is the NAT probe.
    /// Env: RDV_PORT (7000), RDV_HTTP_PORT status page (8080, 0 = off), RDV_HTTP_BIND (127.0.0.1, via SSM),
    /// RDV_HEALTH_PORT load-balancer check (0 = off), RDV_LOG event log (reports.log, "" = stdout only).
    /// </summary>
    public static class Program
    {
        public static void Main()
        {
            int port = EnvInt("RDV_PORT", OnlineProtocol.DefaultServerPort);
            int httpPort = EnvInt("RDV_HTTP_PORT", 8080);
            string httpBind = Environment.GetEnvironmentVariable("RDV_HTTP_BIND") ?? "127.0.0.1";
            string log = Environment.GetEnvironmentVariable("RDV_LOG") ?? "reports.log";

            var server = new RendezvousServer(port, log);
            server.Start();

            if (httpPort > 0)
                new StatusPage(server, httpBind, httpPort).Start();

            int healthPort = EnvInt("RDV_HEALTH_PORT", 0);
            if (healthPort > 0)
                new HealthEndpoint(port, healthPort).Start();

            Console.WriteLine($"[rdv] UDP {port} (probe {port + OnlineProtocol.ProbePortOffset}), status http {httpBind}:{httpPort}");
            Thread.Sleep(Timeout.Infinite);
        }

        private static int EnvInt(string name, int fallback) =>
            int.TryParse(Environment.GetEnvironmentVariable(name), out int v) ? v : fallback;
    }

    /// <summary>Monotonic clock for timeouts: a wall-clock jump would expire everyone at once.</summary>
    public static class MonoClock
    {
        private static readonly Stopwatch Clock = Stopwatch.StartNew();
        public static TimeSpan Now => Clock.Elapsed;
    }

    public sealed class ClientInfo
    {
        public IPEndPoint EndPoint;
        public string PlayerId = "";
        public byte Nat;
        public TimeSpan LastSeen;
        public long RelayedBytesOut;
        public double Tokens = RendezvousServer.RelayBurstBytes;
        public TimeSpan TokensAt = MonoClock.Now;
    }

    public sealed class LobbyInfo
    {
        public string Id;
        public string Name;
        public IPEndPoint Host;
        public int Players;
        public int MaxPlayers;
        public byte HostNat;
        public TimeSpan LastSeen;
        public string HostName = "";
        public bool HasPassword;
        public TimeSpan RunningSince;   // on our clock; hosts send an age
        public int HostRttMs = -1;      // host's RTT to us; joiners add theirs for a ping estimate
    }

    public sealed class RendezvousServer : IDisposable
    {
        public static readonly TimeSpan ClientTimeout = TimeSpan.FromSeconds(60);
        public static readonly TimeSpan LobbyTimeout = TimeSpan.FromSeconds(10);
        public const double RelayBytesPerSecond = 256 * 1024; // per sender; a 4-player 2D game needs ~15 KB/s
        public const double RelayBurstBytes = 512 * 1024;
        private const int MaxLobbiesPerList = 20;

        // Under one MTU: fragments die at many NATs.
        public const int MaxListReplyBytes = 1200;

        // Control messages per source IP. A client sends ~1/s; this leaves room for a household behind one NAT.
        private const double ControlPerSecond = 20;
        private const double ControlBurst = 40;
        private readonly Dictionary<IPAddress, (double tokens, TimeSpan at)> controlBuckets = new Dictionary<IPAddress, (double, TimeSpan)>();
        public long ControlDropped;

        // New per start; an old cookie just gets the new one.
        private readonly byte[] cookieSecret = RandomNumberGenerator.GetBytes(32);
        public long HostRejected;

        private readonly int port;
        private readonly string logPath;
        private readonly object gate = new object();
        private Socket main;
        private Socket probe;
        private volatile bool stopping;

        public readonly Dictionary<long, ClientInfo> Clients = new Dictionary<long, ClientInfo>();
        public readonly Dictionary<string, LobbyInfo> Lobbies = new Dictionary<string, LobbyInfo>();
        public readonly Dictionary<(long, long), long> RelayPairs = new Dictionary<(long, long), long>();
        public readonly List<string> RecentReports = new List<string>();
        public long ControlPackets, RelayPackets, RelayBytes, RelayDropped;
        public readonly TimeSpan StartedAt = MonoClock.Now;

        public object Gate => gate;

        public RendezvousServer(int port, string logPath)
        {
            this.port = port;
            this.logPath = logPath;
        }

        public void Start()
        {
            main = Bind(port);
            probe = Bind(port + OnlineProtocol.ProbePortOffset);
            new Thread(() => ReceiveLoop(main, false)) { IsBackground = true, Name = "rdv-main" }.Start();
            new Thread(() => ReceiveLoop(probe, true)) { IsBackground = true, Name = "rdv-probe" }.Start();
            new Thread(Housekeeping) { IsBackground = true, Name = "rdv-gc" }.Start();
        }

        /// <summary>Stops all loops and releases both ports. Used by tests; the service itself runs until killed.</summary>
        public void Dispose()
        {
            stopping = true;
            main?.Dispose();
            probe?.Dispose();
        }

        private static Socket Bind(int p)
        {
            var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            s.Bind(new IPEndPoint(IPAddress.Any, p));
            return s;
        }

        private void ReceiveLoop(Socket socket, bool isProbe)
        {
            byte[] buffer = new byte[2048];
            EndPoint from = new IPEndPoint(IPAddress.Any, 0);

            while (!stopping)
            {
                int length;
                try
                {
                    length = socket.ReceiveFrom(buffer, 0, buffer.Length, SocketFlags.None, ref from);
                }
                catch (ObjectDisposedException)
                {
                    return; // Dispose()
                }
                catch (SocketException)
                {
                    if (stopping) return;
                    continue; // e.g. ICMP unreachable from a vanished client
                }

                if (length <= 0)
                    continue;

                var sender = (IPEndPoint)from;
                try
                {
                    if (isProbe)
                        HandleProbe(buffer, length, sender);
                    else if (buffer[0] == OnlineProtocol.RelayMagic)
                        HandleRelay(buffer, length, sender);
                    else if ((buffer[0] & 0x1F) == OnlineProtocol.UnconnectedProperty)
                        HandleControl(buffer, length, sender);
                    // anything else is ignored
                }
                catch (Exception e)
                {
                    Console.WriteLine($"[rdv] bad packet from {sender}: {e.Message}");
                }
            }
        }

        // ---------------------------------------------------------------- control

        private void HandleProbe(byte[] buffer, int length, IPEndPoint sender)
        {
            if ((buffer[0] & 0x1F) != OnlineProtocol.UnconnectedProperty)
                return;
            var reader = new NetDataReader(buffer, 1, length);
            if (reader.GetString() != OnlineProtocol.Probe || reader.GetString() != OnlineProtocol.GameKey)
                return;

            // No cookie: a symmetric NAT shows a different endpoint here. Reply is never bigger than the request.
            var w = Reply(OnlineProtocol.Probed);
            w.Put(sender.Port);
            if (w.Length <= length)
                probe.SendTo(w.Data, 0, w.Length, SocketFlags.None, sender);
        }

        private void HandleControl(byte[] buffer, int length, IPEndPoint sender)
        {
            // TryGet* checks the length; Get* would read the previous packet's bytes.
            var reader = new NetDataReader(buffer, 1, length);
            if (!reader.TryGetString(out string tag))
                return;

            // HealthEndpoint's loopback self-check.
            if (tag == OnlineProtocol.Health)
            {
                if (IPAddress.IsLoopback(sender.Address))
                    Send(Reply(OnlineProtocol.Healthy), sender);
                return;
            }

            Interlocked.Increment(ref ControlPackets);

            if (!reader.TryGetString(out string key) || key != OnlineProtocol.GameKey)
                return; // not our game: no answer

            // First prove the sender really is at this address; the answer is never bigger than the request.
            long cookie = CookieFor(sender);
            if (!reader.TryGetLong(out long echoed) || echoed != cookie)
            {
                var w = Reply(OnlineProtocol.Cookie);
                w.Put(cookie);
                if (w.Length <= length)
                    Send(w, sender);
                return;
            }

            lock (gate)
            {
                if (!TakeControlToken(sender.Address))
                {
                    ControlDropped++;
                    return;
                }

                switch (tag)
                {
                    case OnlineProtocol.Hello:
                    {
                        ClientInfo c = Touch(sender);
                        c.PlayerId = reader.GetString();
                        c.Nat = reader.GetByte();
                        reader.TryGetLong(out long stamp); // echoed for RTT
                        var w = Reply(OnlineProtocol.Welcome);
                        w.Put(sender.Address.ToString());
                        w.Put(sender.Port);
                        w.Put(stamp);
                        Send(w, sender);
                        break;
                    }

                    case OnlineProtocol.Host:
                    {
                        Touch(sender);

                        // Parse it all first: a short HOST must not leave a half-filled lobby.
                        if (!reader.TryGetString(out string id) || !reader.TryGetString(out string name)
                            || !reader.TryGetInt(out int players) || !reader.TryGetInt(out int maxPlayers)
                            || !reader.TryGetByte(out byte hostNat))
                            break;

                        // Optional tail (the testbed peer omits it).
                        string hostName = reader.TryGetString(out string hn) ? OnlineProtocol.ClipName(hn) : "";
                        bool hasPassword = reader.TryGetBool(out bool hp) && hp;
                        int seconds = reader.TryGetInt(out int s) ? Math.Clamp(s, 0, 7 * 24 * 3600) : 0;
                        int hostRtt = reader.TryGetInt(out int rtt) && rtt >= 0 ? Math.Min(rtt, 10_000) : -1;

                        if (Lobbies.TryGetValue(id, out LobbyInfo owned) && !owned.Host.Equals(sender)
                            && MonoClock.Now - owned.LastSeen <= LobbyTimeout)
                        {
                            // A live lobby belongs to its opener, or anyone could take it over from LIST.
                            HostRejected++;
                            Log($"lobby {id}: HOST from {sender} rejected, owned by {owned.Host}");
                            break;
                        }
                        if (!Lobbies.TryGetValue(id, out LobbyInfo lobby))
                        {
                            lobby = new LobbyInfo { Id = id };
                            Lobbies[id] = lobby;
                            Log($"lobby {id} opened by {sender}");
                        }
                        lobby.Name = OnlineProtocol.ClipName(name);
                        lobby.Players = players;
                        lobby.MaxPlayers = maxPlayers;
                        lobby.HostNat = hostNat;
                        lobby.Host = sender;
                        lobby.LastSeen = MonoClock.Now;
                        lobby.HostName = hostName;
                        lobby.HasPassword = hasPassword;
                        lobby.RunningSince = lobby.LastSeen - TimeSpan.FromSeconds(seconds);
                        lobby.HostRttMs = hostRtt;
                        break;
                    }

                    case OnlineProtocol.Unhost:
                    {
                        string id = reader.GetString();
                        if (Lobbies.TryGetValue(id, out LobbyInfo lobby) && lobby.Host.Equals(sender))
                        {
                            Lobbies.Remove(id);
                            Log($"lobby {id} closed by host");
                        }
                        break;
                    }

                    case OnlineProtocol.List:
                    {
                        Touch(sender);
                        TimeSpan now = MonoClock.Now;
                        var body = new NetDataWriter();
                        var entry = new NetDataWriter();
                        int count = 0;
                        int header = Reply(OnlineProtocol.Lobbies).Length + sizeof(int);

                        foreach (var l in Lobbies.Values.OrderBy(l => l.Name).Take(MaxLobbiesPerList))
                        {
                            entry.Reset();
                            entry.Put(l.Id);
                            entry.Put(l.Name);
                            entry.Put(l.Host.Address.ToString());
                            entry.Put(l.Host.Port);
                            entry.Put(l.Players);
                            entry.Put(l.MaxPlayers);
                            entry.Put(l.HostNat);
                            entry.Put(l.HostName);
                            entry.Put(l.HasPassword);
                            entry.Put((int)(now - l.RunningSince).TotalSeconds);
                            entry.Put(l.HostRttMs);

                            if (header + body.Length + entry.Length > MaxListReplyBytes)
                                break;
                            body.Put(entry.Data, 0, entry.Length);
                            count++;
                        }

                        var w = Reply(OnlineProtocol.Lobbies);
                        w.Put(count);
                        w.Put(body.Data, 0, body.Length);
                        Send(w, sender);
                        break;
                    }

                    case OnlineProtocol.Join:
                    {
                        ClientInfo joiner = Touch(sender);
                        string id = reader.GetString();

                        if (!Lobbies.TryGetValue(id, out LobbyInfo lobby))
                        {
                            var nope = Reply(OnlineProtocol.NoLobby);
                            nope.Put(id);
                            Send(nope, sender);
                            break;
                        }

                        // Introduction: the host punches towards the joiner, the joiner dials the host.
                        var punch = Reply(OnlineProtocol.Punch);
                        punch.Put(sender.Address.ToString());
                        punch.Put(sender.Port);
                        punch.Put(joiner.Nat);
                        Send(punch, lobby.Host);

                        var ok = Reply(OnlineProtocol.Joining);
                        ok.Put(lobby.Id);
                        ok.Put(lobby.Host.Address.ToString());
                        ok.Put(lobby.Host.Port);
                        ok.Put(lobby.HostNat);
                        Send(ok, sender);

                        Log($"join {id}: {sender} (nat {joiner.Nat}) -> host {lobby.Host} (nat {lobby.HostNat})");
                        break;
                    }

                    case OnlineProtocol.Report:
                    {
                        Touch(sender);
                        Log($"REPORT {sender} {reader.GetString()}");
                        break;
                    }
                }
            }
        }

        // ---------------------------------------------------------------- relay

        private void HandleRelay(byte[] buffer, int length, IPEndPoint sender)
        {
            if (length <= OnlineProtocol.RelayHeaderSize)
                return;

            IPEndPoint target = RelayHeaderCodec.Read(buffer);
            long srcKey = Key(sender), dstKey = Key(target);

            lock (gate)
            {
                TimeSpan now = MonoClock.Now;

                // Registered clients at both ends only, or this is an open UDP reflector.
                if (!Clients.TryGetValue(srcKey, out ClientInfo src))
                {
                    RelayDropped++;
                    return;
                }

                if (!Clients.TryGetValue(dstKey, out ClientInfo dst) || now - dst.LastSeen > ClientTimeout)
                {
                    // Target isn't registered (e.g. joined by address): tell the sender, rate-limited, so it goes direct.
                    RelayDropped++;
                    if (TakeControlToken(sender.Address))
                    {
                        var nope = Reply(OnlineProtocol.NoRelay);
                        nope.Put(target.Address.ToString());
                        nope.Put(target.Port);
                        Send(nope, sender);
                    }
                    return;
                }

                src.LastSeen = now;
                src.Tokens = Math.Min(RelayBurstBytes, src.Tokens + (now - src.TokensAt).TotalSeconds * RelayBytesPerSecond);
                src.TokensAt = now;
                if (src.Tokens < length)
                {
                    RelayDropped++;
                    return;
                }
                src.Tokens -= length;
                src.RelayedBytesOut += length;

                RelayPackets++;
                RelayBytes += length;
                var pair = srcKey < dstKey ? (srcKey, dstKey) : (dstKey, srcKey);
                RelayPairs[pair] = RelayPairs.TryGetValue(pair, out long b) ? b + length : length;
            }

            // The header now names the sender, so the receiver sees the packet as coming from it.
            RelayHeaderCodec.Write(buffer, sender);
            main.SendTo(buffer, 0, length, SocketFlags.None, target);
        }

        // ---------------------------------------------------------------- helpers

        /// <summary>Stateless cookie (like QUIC Retry): an HMAC of the sender's ip:port.</summary>
        private long CookieFor(IPEndPoint sender)
        {
            byte[] mac = HMACSHA256.HashData(cookieSecret, BitConverter.GetBytes(Key(sender)));
            return BitConverter.ToInt64(mac, 0);
        }

        // Caller holds the lock.
        private bool TakeControlToken(IPAddress ip)
        {
            TimeSpan now = MonoClock.Now;
            (double tokens, TimeSpan at) b = controlBuckets.TryGetValue(ip, out var existing) ? existing : (ControlBurst, now);
            double tokens = Math.Min(ControlBurst, b.tokens + (now - b.at).TotalSeconds * ControlPerSecond);
            bool ok = tokens >= 1;
            controlBuckets[ip] = (ok ? tokens - 1 : tokens, now);
            return ok;
        }

        private ClientInfo Touch(IPEndPoint sender)
        {
            long key = Key(sender);
            if (!Clients.TryGetValue(key, out ClientInfo c))
            {
                c = new ClientInfo { EndPoint = sender };
                Clients[key] = c;
            }
            c.LastSeen = MonoClock.Now;
            return c;
        }

        private static NetDataWriter Reply(string tag)
        {
            var w = new NetDataWriter();
            w.Put(OnlineProtocol.UnconnectedProperty);
            w.Put(tag);
            return w;
        }

        private void Send(NetDataWriter w, IPEndPoint to) =>
            main.SendTo(w.Data, 0, w.Length, SocketFlags.None, to);

        public static long Key(IPEndPoint ep)
        {
            byte[] b = ep.Address.MapToIPv4().GetAddressBytes();
            long ip = ((long)b[0] << 24) | ((long)b[1] << 16) | ((long)b[2] << 8) | b[3];
            return (ip << 16) | (uint)ep.Port;
        }

        private void Housekeeping()
        {
            while (!stopping)
            {
                Thread.Sleep(1000);
                lock (gate)
                {
                    TimeSpan now = MonoClock.Now;
                    foreach (var k in Clients.Where(kv => now - kv.Value.LastSeen > ClientTimeout).Select(kv => kv.Key).ToList())
                        Clients.Remove(k);
                    foreach (var ip in controlBuckets.Where(kv => now - kv.Value.at > ClientTimeout).Select(kv => kv.Key).ToList())
                        controlBuckets.Remove(ip);
                    foreach (var p in RelayPairs.Keys.Where(p => !Clients.ContainsKey(p.Item1) || !Clients.ContainsKey(p.Item2)).ToList())
                        RelayPairs.Remove(p);
                    foreach (var l in Lobbies.Values.Where(l => now - l.LastSeen > LobbyTimeout).ToList())
                    {
                        Lobbies.Remove(l.Id);
                        Log($"lobby {l.Id} expired");
                    }
                }
            }
        }

        // Locks itself, only for RecentReports.
        private void Log(string line)
        {
            string stamped = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture) + " " + line;
            Console.WriteLine("[rdv] " + stamped);
            lock (gate)
            {
                RecentReports.Add(stamped);
                if (RecentReports.Count > 200)
                    RecentReports.RemoveAt(0);
            }
            if (!string.IsNullOrEmpty(logPath))
            {
                try { File.AppendAllText(logPath, stamped + "\n"); } catch (IOException) { }
            }
        }
    }

    /// <summary>Same layout RelayLayer uses: [magic][ipv4 x4][port BE x2].</summary>
    public static class RelayHeaderCodec
    {
        public static IPEndPoint Read(byte[] b) =>
            new IPEndPoint(new IPAddress(new[] { b[1], b[2], b[3], b[4] }), (b[5] << 8) | b[6]);

        public static void Write(byte[] b, IPEndPoint ep)
        {
            byte[] ip = ep.Address.MapToIPv4().GetAddressBytes();
            b[0] = OnlineProtocol.RelayMagic;
            b[1] = ip[0]; b[2] = ip[1]; b[3] = ip[2]; b[4] = ip[3];
            b[5] = (byte)(ep.Port >> 8);
            b[6] = (byte)ep.Port;
        }
    }

    /// <summary>Live status page: lobbies, clients, NAT types, relay usage.</summary>
    public sealed class StatusPage
    {
        private readonly RendezvousServer server;
        private readonly string bind;
        private readonly int port;

        public StatusPage(RendezvousServer server, string bind, int port)
        {
            this.server = server;
            this.bind = bind;
            this.port = port;
        }

        public void Start()
        {
            var listener = new HttpListener();
            listener.Prefixes.Add($"http://{bind}:{port}/");
            // A browser through an SSM port-forward sends Host: localhost.
            if (bind == "127.0.0.1")
                listener.Prefixes.Add($"http://localhost:{port}/");
            listener.Start();
            Http.Serve(listener, "rdv-http", response =>
            {
                byte[] body = Encoding.UTF8.GetBytes(Render());
                response.ContentType = "text/html; charset=utf-8";
                response.OutputStream.Write(body, 0, body.Length);
            });
        }

        private static string Nat(byte n) => n switch
        {
            OnlineProtocol.NatEndpointIndependent => "cone (punchable)",
            OnlineProtocol.NatSymmetric => "symmetric (relay)",
            _ => "unknown"
        };

        private static string Ep(long key) =>
            $"{(key >> 40) & 255}.{(key >> 32) & 255}.{(key >> 24) & 255}.{(key >> 16) & 255}:{key & 0xFFFF}";

        private string Render()
        {
            var sb = new StringBuilder();
            sb.Append("<!doctype html><meta charset=utf-8><meta http-equiv=refresh content=2><title>Rendezvous</title>");
            sb.Append("<style>body{font:14px system-ui;margin:24px;background:#fafafa;color:#222}table{border-collapse:collapse;margin-bottom:24px}td,th{border:1px solid #ccc;padding:4px 10px;text-align:left}th{background:#eee}</style>");

            lock (server.Gate)
            {
                TimeSpan now = MonoClock.Now;
                sb.Append($"<h2>Rendezvous server</h2><p>up {(now - server.StartedAt):hh\\:mm\\:ss} · control packets {server.ControlPackets} (rate-limited {server.ControlDropped}) · relayed {server.RelayPackets} packets / {server.RelayBytes / 1024.0:F1} KiB · dropped {server.RelayDropped}</p>");

                sb.Append("<h3>Lobbies</h3><table><tr><th>name</th><th>host</th><th>host endpoint</th><th>players</th><th>host NAT</th><th>password</th><th>running</th></tr>");
                foreach (var l in server.Lobbies.Values)
                    sb.Append($"<tr><td>{WebUtility.HtmlEncode(l.Name)}</td><td>{WebUtility.HtmlEncode(l.HostName)}</td><td>{l.Host}</td><td>{l.Players}/{l.MaxPlayers}</td><td>{Nat(l.HostNat)}</td><td>{(l.HasPassword ? "yes" : "no")}</td><td>{(now - l.RunningSince).TotalMinutes:F0} min</td></tr>");
                sb.Append("</table>");

                sb.Append("<h3>Registered clients</h3><table><tr><th>public endpoint</th><th>player</th><th>NAT</th><th>last seen</th><th>relayed out</th></tr>");
                foreach (var c in server.Clients.Values)
                    sb.Append($"<tr><td>{c.EndPoint}</td><td>{WebUtility.HtmlEncode(Short(c.PlayerId))}</td><td>{Nat(c.Nat)}</td><td>{(now - c.LastSeen).TotalSeconds:F0}s ago</td><td>{c.RelayedBytesOut / 1024.0:F1} KiB</td></tr>");
                sb.Append("</table>");

                sb.Append("<h3>Relayed pairs</h3><table><tr><th>peer A</th><th>peer B</th><th>bytes</th></tr>");
                foreach (var kv in server.RelayPairs)
                    sb.Append($"<tr><td>{Ep(kv.Key.Item1)}</td><td>{Ep(kv.Key.Item2)}</td><td>{kv.Value / 1024.0:F1} KiB</td></tr>");
                sb.Append("</table>");

                sb.Append("<h3>Recent events</h3><pre>");
                foreach (var r in server.RecentReports.AsEnumerable().Reverse().Take(40))
                    sb.Append(WebUtility.HtmlEncode(r)).Append('\n');
                sb.Append("</pre>");
            }

            return sb.ToString();
        }

        private static string Short(string id) => string.IsNullOrEmpty(id) ? "?" : id.Length > 8 ? id.Substring(0, 8) : id;
    }
}

namespace Rendezvous
{
    /// <summary>Load-balancer check: GET /healthz is 200 only if the UDP loop answers within 500 ms.</summary>
    public sealed class HealthEndpoint
    {
        private readonly int udpPort;
        private readonly int httpPort;
        private readonly string bind;

        // "*" = all interfaces; tests pass "localhost" (Windows reserves "*" for admins).
        public HealthEndpoint(int udpPort, int httpPort, string bind = "*")
        {
            this.udpPort = udpPort;
            this.httpPort = httpPort;
            this.bind = bind;
        }

        public void Start()
        {
            var listener = new HttpListener();
            listener.Prefixes.Add($"http://{bind}:{httpPort}/healthz/");
            listener.Start();
            Http.Serve(listener, "rdv-health", response =>
            {
                bool ok = ProbeUdp();
                response.StatusCode = ok ? 200 : 503;
                byte[] body = Encoding.UTF8.GetBytes(ok ? "ok\n" : "udp service not answering\n");
                response.OutputStream.Write(body, 0, body.Length);
            });
        }

        private bool ProbeUdp()
        {
            try
            {
                using var udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
                udp.Client.ReceiveTimeout = 500;
                var w = new NetDataWriter();
                w.Put(OnlineProtocol.UnconnectedProperty);
                w.Put(OnlineProtocol.Health);
                udp.Send(w.Data, w.Length, new IPEndPoint(IPAddress.Loopback, udpPort));
                IPEndPoint from = null;
                byte[] reply = udp.Receive(ref from);
                var r = new NetDataReader(reply, 1, reply.Length);
                return r.GetString() == OnlineProtocol.Healthy;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }
}

namespace Rendezvous
{
    public static class Http
    {
        /// <summary>Serves requests on a background thread. Nothing may escape: an unhandled exception kills the server.</summary>
        public static void Serve(HttpListener listener, string name, Action<HttpListenerResponse> respond)
        {
            new Thread(() =>
            {
                while (listener.IsListening)
                {
                    HttpListenerContext ctx = null;
                    try
                    {
                        ctx = listener.GetContext();
                        respond(ctx.Response);
                    }
                    catch (Exception)
                    {
                    }
                    finally
                    {
                        try { ctx?.Response.Close(); } catch (Exception) { }
                    }
                }
            }) { IsBackground = true, Name = name }.Start();
        }
    }
}
