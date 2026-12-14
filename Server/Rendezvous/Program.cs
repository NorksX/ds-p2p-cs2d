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
    /// Lobby + rendezvous (NAT introduction) + relay, in one process on one UDP port.
    ///
    /// Environment:
    ///   RDV_PORT          main UDP port                                  (default 7000)
    ///   RDV_HTTP_PORT     status page, 0 = disabled                      (default 8080)
    ///   RDV_HEALTH_PORT   load-balancer health check (GET /healthz on all interfaces), 0 = off (default)
    ///   RDV_HTTP_BIND     status page bind address                       (default 127.0.0.1 -
    ///                     reach it through an SSM port-forwarding session, never a public port)
    ///   RDV_LOG           file the event lines are appended to, "" = stdout only (default reports.log)
    ///   RDV_EMF_ENDPOINT  host:port of a CloudWatch agent EMF listener   (default: metrics off)
    ///   RDV_EMF_LOG_GROUP log group the agent writes EMF events to       (default /rendezvous/metrics)
    ///
    /// UDP RDV_PORT+1 is the NAT-classification probe port.
    /// </summary>
    public static class Program
    {
        public static void Main()
        {
            int port = EnvInt("RDV_PORT", OnlineProtocol.DefaultServerPort);
            int httpPort = EnvInt("RDV_HTTP_PORT", 8080);
            string httpBind = Environment.GetEnvironmentVariable("RDV_HTTP_BIND") ?? "127.0.0.1";
            string log = Environment.GetEnvironmentVariable("RDV_LOG") ?? "reports.log";
            string emf = Environment.GetEnvironmentVariable("RDV_EMF_ENDPOINT");
            string emfGroup = Environment.GetEnvironmentVariable("RDV_EMF_LOG_GROUP") ?? "/rendezvous/metrics";

            var server = new RendezvousServer(port, log);
            server.Start();

            if (httpPort > 0)
                new StatusPage(server, httpBind, httpPort).Start();

            int healthPort = EnvInt("RDV_HEALTH_PORT", 0);
            if (healthPort > 0)
                new HealthEndpoint(port, healthPort).Start();

            if (!string.IsNullOrEmpty(emf))
                new MetricsPublisher(server, emf, emfGroup).Start();

            Console.WriteLine($"[rdv] UDP {port} (probe {port + OnlineProtocol.ProbePortOffset}), status http {httpBind}:{httpPort}, emf {(string.IsNullOrEmpty(emf) ? "off" : emf)}");
            Thread.Sleep(Timeout.Infinite);
        }

        private static int EnvInt(string name, int fallback) =>
            int.TryParse(Environment.GetEnvironmentVariable(name), out int v) ? v : fallback;
    }

    /// <summary>
    /// Monotonic time for every timeout and rate limit. Wall-clock time (DateTime.UtcNow) can jump
    /// when NTP steps the clock or a VM resyncs; a jump forward would make every registered player
    /// look idle at once (relay answering NORELAY, lobbies expiring).
    /// </summary>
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
        public TimeSpan RunningSince;   // on our clock: clients' clocks differ, so hosts send an age, not a time
        public int HostRttMs = -1;      // host's own RTT to this server; joiners add theirs for a ping estimate
    }

    public sealed class RendezvousServer : IDisposable
    {
        public static readonly TimeSpan ClientTimeout = TimeSpan.FromSeconds(60);
        public static readonly TimeSpan LobbyTimeout = TimeSpan.FromSeconds(10);
        public const double RelayBytesPerSecond = 256 * 1024; // per sender; a 4-player 2D game needs ~15 KB/s
        public const double RelayBurstBytes = 512 * 1024;
        private const int MaxLobbiesPerList = 20;

        // Below one MTU, so the reply is never fragmented (fragments die at many NATs).
        public const int MaxListReplyBytes = 1200;

        // Control messages per source IP. A legitimate client sends ~1/s (HELLO every 5 s, HOST
        // every 2 s, LIST every 1 s while browsing); 20/s with a burst of 40 leaves room for a
        // household behind one NAT.
        private const double ControlPerSecond = 20;
        private const double ControlBurst = 40;
        private readonly Dictionary<IPAddress, (double tokens, TimeSpan at)> controlBuckets = new Dictionary<IPAddress, (double, TimeSpan)>();
        public long ControlDropped;

        // New on every start: clients holding an old cookie are simply sent the new one.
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
                    continue; // ICMP port unreachable from a vanished client surfaces here on some OSes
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
                    // anything else (e.g. a stray LiteNetLib packet) is ignored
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

            // No cookie check: behind a symmetric NAT this port sees another endpoint than the one
            // the cookie was issued for. The size rule alone keeps this useless for reflection.
            var w = Reply(OnlineProtocol.Probed);
            w.Put(sender.Port);
            if (w.Length <= length)
                probe.SendTo(w.Data, 0, w.Length, SocketFlags.None, sender);
        }

        private void HandleControl(byte[] buffer, int length, IPEndPoint sender)
        {
            var reader = new NetDataReader(buffer, 1, length);
            string tag = reader.GetString();
            Interlocked.Increment(ref ControlPackets);

            // The server's own health endpoint, over loopback. It proves the UDP receive loop is
            // alive without registering a fake client.
            if (tag == OnlineProtocol.Health)
            {
                if (IPAddress.IsLoopback(sender.Address))
                    Send(Reply(OnlineProtocol.Healthy), sender);
                return;
            }

            if (reader.GetString() != OnlineProtocol.GameKey)
                return; // not our game: no answer, not even an error

            // Before anything is stored, counted or sent elsewhere: does the sender really receive
            // mail at this address? The answer is never bigger than the request, so a forged
            // sender gains nothing from bouncing it off us.
            long cookie = CookieFor(sender);
            if (reader.GetLong() != cookie)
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
                        reader.TryGetLong(out long stamp); // client's clock, echoed so it can time the round trip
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
                        string id = reader.GetString();
                        if (Lobbies.TryGetValue(id, out LobbyInfo owned) && !owned.Host.Equals(sender)
                            && MonoClock.Now - owned.LastSeen <= LobbyTimeout)
                        {
                            // A live lobby belongs to the endpoint that opened it. Otherwise anyone who
                            // read its id from LIST could take it over and have joiners punch to them.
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
                        lobby.Name = OnlineProtocol.ClipName(reader.GetString());
                        lobby.Players = reader.GetInt();
                        lobby.MaxPlayers = reader.GetInt();
                        lobby.HostNat = reader.GetByte();
                        lobby.Host = sender;
                        lobby.LastSeen = MonoClock.Now;

                        // Optional tail; a HOST without it (older client, testbed peer) keeps the defaults.
                        lobby.HostName = reader.TryGetString(out string hostName) ? OnlineProtocol.ClipName(hostName) : "";
                        lobby.HasPassword = reader.TryGetBool(out bool hasPassword) && hasPassword;
                        int seconds = reader.TryGetInt(out int s) ? Math.Clamp(s, 0, 7 * 24 * 3600) : 0;
                        lobby.RunningSince = lobby.LastSeen - TimeSpan.FromSeconds(seconds);
                        lobby.HostRttMs = reader.TryGetInt(out int rtt) && rtt >= 0 ? Math.Min(rtt, 10_000) : -1;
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

                        // Introduction: the host starts sending towards the joiner (opening its
                        // own NAT filter), while the joiner dials the host's public endpoint.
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

                // Only registered clients may use the relay, and only towards registered clients:
                // otherwise this would be an open UDP reflector anyone could aim at a victim.
                if (!Clients.TryGetValue(srcKey, out ClientInfo src))
                {
                    RelayDropped++;
                    return;
                }

                if (!Clients.TryGetValue(dstKey, out ClientInfo dst) || now - dst.LastSeen > ClientTimeout)
                {
                    // The sender is relaying towards a peer that is not using this service (e.g. a
                    // host joined by typing its address). Tell it once per control token so it
                    // falls back to sending directly instead of into a black hole.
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

            // Same buffer, header now names the SENDER, so the receiver's RelayLayer reports the
            // packet as coming from the sender's public endpoint.
            RelayHeaderCodec.Write(buffer, sender);
            main.SendTo(buffer, 0, length, SocketFlags.None, target);
        }

        // ---------------------------------------------------------------- helpers

        /// <summary>
        /// Return-routability check (as QUIC Retry and the DTLS cookie do): a keyed hash of the
        /// sender's ip:port. Only we can compute it and only the real owner of the address receives
        /// it, so nothing has to be remembered per sender.
        /// </summary>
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
                    foreach (var l in Lobbies.Values.Where(l => now - l.LastSeen > LobbyTimeout).ToList())
                    {
                        Lobbies.Remove(l.Id);
                        Log($"lobby {l.Id} expired");
                    }
                }
            }
        }

        // Caller may or may not hold the lock; only touches RecentReports under it.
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

    /// <summary>Tiny live dashboard for the defense: lobbies, clients, NAT types, relay usage.</summary>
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
            // HttpListener matches the Host header, and a browser behind an SSM port-forward
            // sends "localhost": register that name too when bound to loopback.
            if (bind == "127.0.0.1")
                listener.Prefixes.Add($"http://localhost:{port}/");
            listener.Start();
            new Thread(() =>
            {
                while (true)
                {
                    HttpListenerContext ctx = listener.GetContext();
                    try
                    {
                        byte[] body = Encoding.UTF8.GetBytes(Render());
                        ctx.Response.ContentType = "text/html; charset=utf-8";
                        ctx.Response.OutputStream.Write(body, 0, body.Length);
                    }
                    finally
                    {
                        ctx.Response.Close();
                    }
                }
            }) { IsBackground = true, Name = "rdv-http" }.Start();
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
    /// <summary>
    /// Publishes server gauges/counters as CloudWatch Embedded Metric Format events over UDP to
    /// the local CloudWatch agent (logs.metrics_collected.emf). No AWS SDK, no credentials in
    /// the process: the agent owns both. One event per minute; counters are per-minute deltas.
    /// </summary>
    public sealed class MetricsPublisher
    {
        private readonly RendezvousServer server;
        private readonly IPEndPoint agent;
        private readonly string logGroup;
        private readonly int intervalMs =
            int.TryParse(Environment.GetEnvironmentVariable("RDV_EMF_INTERVAL_MS"), out int ms) && ms > 0 ? ms : 60_000;
        private long lastRelayBytes, lastRelayPackets, lastRelayDropped, lastControl, lastControlDropped;

        public MetricsPublisher(RendezvousServer server, string endpoint, string logGroup)
        {
            this.server = server;
            int i = endpoint.LastIndexOf(':');
            agent = new IPEndPoint(IPAddress.Parse(endpoint.Substring(0, i)), int.Parse(endpoint.Substring(i + 1)));
            this.logGroup = logGroup;
        }

        public void Start() =>
            new Thread(Loop) { IsBackground = true, Name = "rdv-emf" }.Start();

        private void Loop()
        {
            using var udp = new UdpClient();
            while (true)
            {
                Thread.Sleep(intervalMs);
                try
                {
                    byte[] payload = Encoding.UTF8.GetBytes(Build());
                    udp.Send(payload, payload.Length, agent);
                }
                catch (Exception e)
                {
                    Console.WriteLine($"[rdv] emf publish failed: {e.Message}");
                }
            }
        }

        private string Build()
        {
            int clients, lobbies, relayPairs;
            long relayBytes, relayPackets, relayDropped, control, controlDropped;
            lock (server.Gate)
            {
                clients = server.Clients.Count;
                lobbies = server.Lobbies.Count;
                relayPairs = server.RelayPairs.Count;
                relayBytes = server.RelayBytes;
                relayPackets = server.RelayPackets;
                relayDropped = server.RelayDropped;
                control = Interlocked.Read(ref server.ControlPackets);
                controlDropped = server.ControlDropped;
            }

            long dBytes = relayBytes - lastRelayBytes, dPackets = relayPackets - lastRelayPackets;
            long dDropped = relayDropped - lastRelayDropped, dControl = control - lastControl;
            long dControlDropped = controlDropped - lastControlDropped;
            lastRelayBytes = relayBytes; lastRelayPackets = relayPackets; lastRelayDropped = relayDropped;
            lastControl = control; lastControlDropped = controlDropped;

            long ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            // Single line, as the agent requires. Hand-written to avoid a JSON dependency.
            return "{\"_aws\":{\"Timestamp\":" + ts + ",\"LogGroupName\":\"" + logGroup + "\"," +
                   "\"CloudWatchMetrics\":[{\"Namespace\":\"Rendezvous\",\"Dimensions\":[[\"Service\"]],\"Metrics\":[" +
                   "{\"Name\":\"RegisteredClients\",\"Unit\":\"Count\"}," +
                   "{\"Name\":\"OpenLobbies\",\"Unit\":\"Count\"}," +
                   "{\"Name\":\"RelayedPairs\",\"Unit\":\"Count\"}," +
                   "{\"Name\":\"RelayBytes\",\"Unit\":\"Bytes\"}," +
                   "{\"Name\":\"RelayDropped\",\"Unit\":\"Count\"}," +
                   "{\"Name\":\"ControlPackets\",\"Unit\":\"Count\"}," +
                   "{\"Name\":\"ControlRateLimited\",\"Unit\":\"Count\"}]}]}," +
                   "\"Service\":\"rendezvous\"," +
                   $"\"RegisteredClients\":{clients},\"OpenLobbies\":{lobbies},\"RelayedPairs\":{relayPairs}," +
                   $"\"RelayBytes\":{dBytes},\"RelayPackets\":{dPackets},\"RelayDropped\":{dDropped}," +
                   $"\"ControlPackets\":{dControl},\"ControlRateLimited\":{dControlDropped}}}";
        }
    }
}

namespace Rendezvous
{
    /// <summary>
    /// Health check for the load balancer: GET /healthz on RDV_HEALTH_PORT answers 200 only if the
    /// UDP service itself answers a HEALTH probe on loopback within 500 ms - so a wedged receive
    /// loop, not just a dead process, takes the instance out of service and gets it replaced.
    /// </summary>
    public sealed class HealthEndpoint
    {
        private readonly int udpPort;
        private readonly int httpPort;
        private readonly string bind;

        // bind "*" = all interfaces (the NLB checks it). Windows reserves "*" for admins, so tests pass "localhost".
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
            new Thread(() =>
            {
                while (true)
                {
                    HttpListenerContext ctx = listener.GetContext();
                    try
                    {
                        bool ok = ProbeUdp();
                        ctx.Response.StatusCode = ok ? 200 : 503;
                        byte[] body = Encoding.UTF8.GetBytes(ok ? "ok\n" : "udp service not answering\n");
                        ctx.Response.OutputStream.Write(body, 0, body.Length);
                    }
                    finally
                    {
                        ctx.Response.Close();
                    }
                }
            }) { IsBackground = true, Name = "rdv-health" }.Start();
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
