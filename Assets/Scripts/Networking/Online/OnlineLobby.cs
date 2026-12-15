using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using LiteNetLib;
using LiteNetLib.Utils;
using UnityEngine;
using Debug = UnityEngine.Debug;

/// <summary>
/// Client of the lobby server: HELLO keepalive, NAT detection (HELLO vs PROBE port), advertising
/// our lobby (HOST), answering PUNCH, LIST and JOIN. Sends from the game socket, so the server
/// sees the NAT mapping the game uses. Off (LAN only) until a server address is set.
/// </summary>
public class OnlineLobby : MonoBehaviour
{
    public static OnlineLobby Instance { get; private set; }

    private const float HelloInterval = 5f;   // CGNAT mappings expire after ~10-35 s idle
    private const float HostInterval = 2f;
    private const float LobbyListTtl = 4f;
    private const float JoinReplyTimeout = 3f;
    private const float JoinRetryInterval = 0.5f;
    private const int PunchCount = 6;
    private const float PunchSpacing = 0.15f;
    private const float LogSpacing = 0.12f;   // the server takes 20 messages/s from one address
    private const int LogPacketBytes = 1000;  // below one MTU

    private NetworkManager nm;
    private RelayLayer relay;
    private IPEndPoint server;
    private IPEndPoint probeServer;

    // "host[:port]", "" = LAN only. A change mid-game waits for the menu: relayed peers need the current server.
    private string address = "";
    private string queuedAddress;
    private bool addressLocked;     // -rendezvous on the command line
    private bool addressSetByUser;
    private bool started;

    private readonly object resolveGate = new object();
    private int resolveGeneration;  // ignores a lookup for an old address
    private IPEndPoint resolvedServer;
    private bool resolving;
    private bool resolveFailed;

    private int boundPort;
    private float nextHello;
    private bool forceRelayFlag; // -forcerelay 1
    private float nextHost;
    private bool advertising;
    private string advertisedLobbyId;

    private int welcomePort = -1;
    private int probedPort = -1;
    private long cookie; // from the server; 0 until then
    private byte natType = OnlineProtocol.NatUnknown;
    private string publicEndpoint = "";
    private float serverRttMs = -1f;
    private float lastWelcome = -100f;

    // JOIN sent, JOINING/NOLOBBY not back yet.
    private string joiningLobbyId;
    private string joinPassword = "";
    private float joinDeadline;
    private float nextJoinSend;

    private readonly NetDataWriter writer = new NetDataWriter();
    private readonly List<DiscoveredHost> lobbies = new List<DiscoveredHost>();
    private float lobbiesReceivedAt = -100f;

    public bool IsActive => server != null;

    /// <summary>The server answered one of our last HELLOs.</summary>
    public bool IsConnected => server != null && Time.time - lastWelcome < 3 * HelloInterval;

    public IEnumerable<DiscoveredHost> Hosts =>
        Time.time - lobbiesReceivedAt < LobbyListTtl ? lobbies : (IEnumerable<DiscoveredHost>)Array.Empty<DiscoveredHost>();

    /// <summary>The address in use, or the one queued for after this game.</summary>
    public string ServerAddress
    {
        get
        {
            if (started || addressSetByUser)
                return queuedAddress ?? address;
            return CommandLineValue("-rendezvous") ?? (NetworkManager.Instance != null ? NetworkManager.Instance.RendezvousHost : "");
        }
    }

    public bool ServerAddressLocked => started ? addressLocked : CommandLineValue("-rendezvous") != null;

    /// <summary>JOIN sent, no answer from the server yet.</summary>
    public bool IsJoining => joiningLobbyId != null;

    /// <summary>Forget a JOIN in flight, so a late JOINING doesn't dial.</summary>
    public void CancelJoin() => joiningLobbyId = null;

    /// <summary>Smoothed RTT to the rendezvous server in ms; -1 until the first WELCOME.</summary>
    public int ServerRttMs => serverRttMs < 0f ? -1 : Mathf.RoundToInt(serverRttMs);

    public string NatDescription => natType switch
    {
        OnlineProtocol.NatEndpointIndependent => "cone NAT (direct P2P)",
        OnlineProtocol.NatSymmetric => "symmetric NAT (relayed)",
        _ => "NAT type unknown"
    };

    /// <summary>One line for the UI, e.g. "Online - 1.2.3.4:5000 - cone NAT (direct P2P)".</summary>
    public string StatusText
    {
        get
        {
            string text;
            if (string.IsNullOrEmpty(address))
                text = "LAN only";
            else if (server == null)
                text = ResolveFailed ? $"Server {address} not found - LAN only" : $"Looking up {address}...";
            else if (publicEndpoint.Length == 0)
                text = $"Contacting {address}...";
            else
                text = $"Online - {publicEndpoint} - {NatDescription}";

            if (queuedAddress != null)
                text += $" (switching to {(queuedAddress.Length > 0 ? queuedAddress : "LAN only")} after this game)";
            return text;
        }
    }

    private bool ResolveFailed
    {
        get { lock (resolveGate) return resolveFailed; }
    }

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(this);
            return;
        }
        Instance = this;
    }

    private void Start()
    {
        nm = NetworkManager.Instance;
        relay = nm != null ? nm.Relay : null;
        started = true;

        // Priority: -rendezvous, then a value the UI set early, then the config asset.
        forceRelayFlag = CommandLineValue("-forcerelay") == "1";

        string cli = CommandLineValue("-rendezvous");
        if (cli != null)
        {
            addressLocked = true;
            Apply(cli);
        }
        else if (addressSetByUser || GameSession.TakePendingServerAddress(out address))
        {
            addressSetByUser = true;
            Apply(address);
        }
        else
        {
            Apply(nm?.RendezvousHost);
        }
    }

    /// <summary>"host[:port]" or "" for LAN only. At once in the menu, after leaving mid-game; ignored with -rendezvous.</summary>
    public void SetServerAddress(string value)
    {
        value = value?.Trim() ?? "";

        if (addressLocked)
        {
            Debug.Log($"[Online] -rendezvous {address} was given on the command line; ignoring '{value}'");
            return;
        }

        addressSetByUser = true;

        if (!started)
        {
            address = value; // Start applies it
            return;
        }

        if (nm != null && nm.State != ConnectionState.Disconnected)
        {
            queuedAddress = value == address ? null : value;
            if (queuedAddress != null)
                Debug.Log($"[Online] Server change to '{value}' applies after leaving this game");
            return;
        }

        queuedAddress = null;

        // Same address, working or resolving: nothing to do. After a failed lookup this retries.
        if (value == address && (value.Length == 0 || server != null || IsResolving()))
            return;

        Apply(value);
    }

    private bool IsResolving()
    {
        lock (resolveGate) return resolving;
    }

    // Leave the old server, forget what we learned from it, start on the new one.
    private void Apply(string value)
    {
        value = value?.Trim() ?? "";

        if (advertising && server != null)
        {
            Begin(OnlineProtocol.Unhost);
            writer.Put(advertisedLobbyId);
            Send(server);
        }

        advertising = false;
        server = probeServer = null;
        cookie = 0;
        welcomePort = probedPort = -1;
        natType = OnlineProtocol.NatUnknown;
        publicEndpoint = "";
        serverRttMs = -1f;
        lastWelcome = -100f;
        lobbies.Clear();
        lobbiesReceivedAt = -100f;
        joiningLobbyId = null;
        boundPort = 0;
        address = value;

        if (relay != null)
        {
            relay.Server = null;
            relay.ForceRelay = false;
            relay.Reset();
        }

        int generation;
        lock (resolveGate)
        {
            generation = ++resolveGeneration;
            resolvedServer = null;
            resolving = false;
            resolveFailed = false;
        }

        if (relay == null || value.Length == 0)
        {
            Debug.Log("[Online] No rendezvous server configured - LAN only");
            return;
        }

        int port = nm.RendezvousPort;
        string host = value;
        int colon = host.LastIndexOf(':');
        if (colon > 0 && int.TryParse(host.Substring(colon + 1), out int p))
        {
            port = p;
            host = host.Substring(0, colon);
        }

        lock (resolveGate)
            resolving = true;

        // DNS can block for seconds; keep it off the main thread.
        System.Threading.Tasks.Task.Run(() =>
        {
            try
            {
                foreach (IPAddress a in Dns.GetHostAddresses(host))
                {
                    if (a.AddressFamily == AddressFamily.InterNetwork)
                        return new IPEndPoint(a, port);
                }
            }
            catch (Exception) { }
            return null;
        }).ContinueWith(t =>
        {
            lock (resolveGate)
            {
                if (generation != resolveGeneration)
                    return;
                resolving = false;
                resolvedServer = t.Result;
                resolveFailed = t.Result == null;
            }
            if (t.Result == null)
                Debug.LogError($"[Online] Could not resolve {host} - LAN only");
        });
        Debug.Log($"[Online] Resolving rendezvous server {host}:{port}");
    }

    private void Update()
    {
        if (nm == null)
            return;

        if (queuedAddress != null && nm.State == ConnectionState.Disconnected)
        {
            string next = queuedAddress;
            queuedAddress = null;
            Apply(next);
        }

        if (joiningLobbyId != null && Time.time > joinDeadline)
        {
            Debug.LogWarning($"[Online] No answer to JOIN {joiningLobbyId}");
            joiningLobbyId = null;
            GameSession.RaiseJoinFailed("Could not reach the lobby server");
        }

        if (server == null)
        {
            lock (resolveGate)
            {
                server = resolvedServer;
                resolvedServer = null;
            }
            if (server == null)
                return;
            probeServer = new IPEndPoint(server.Address, server.Port + OnlineProtocol.ProbePortOffset);
            relay.Server = server;
            Debug.Log($"[Online] Rendezvous server is {server}");
        }

        // One lost packet, a rate-limited JOIN or a stale cookie must not fail the join.
        if (joiningLobbyId != null && Time.time >= nextJoinSend)
            SendJoin();

        // Keep the socket open between games: its NAT mapping is our identity on the server.
        nm.EnsureSocketRunning();

        if (nm.LocalPort != boundPort)
        {
            // New socket, new NAT mapping: start over.
            boundPort = nm.LocalPort;
            cookie = 0;
            welcomePort = probedPort = -1;
            natType = OnlineProtocol.NatUnknown;
            publicEndpoint = "";
            lastWelcome = -100f;
            relay.ForceRelay = false;
            advertising = false;
            nextHello = 0f;
            nextHost = 0f;
        }

        if (Time.time >= nextHello)
        {
            nextHello = Time.time + HelloInterval;
            SendHello();
            if (natType == OnlineProtocol.NatUnknown)
                SendProbe();
        }

        UpdateAdvertising();
        DrainPathChanges();
    }

    // ------------------------------------------------------------------ public API

    /// <summary>Ask the server for the lobby list. The answer lands in <see cref="Hosts"/>.</summary>
    public void RequestList()
    {
        if (server == null) return;
        Begin(OnlineProtocol.List);
        Send(server);
    }

    /// <summary>Join an online lobby: the server tells the host to punch to us, we dial the host.</summary>
    public void Join(DiscoveredHost host)
    {
        Join(host, "");
    }

    /// <summary>The password goes to the host only, never to the server.</summary>
    public void Join(DiscoveredHost host, string password)
    {
        if (server == null || string.IsNullOrEmpty(host.lobbyId))
        {
            GameSession.RaiseJoinFailed("Not connected to the lobby server");
            return;
        }

        if (nm.State == ConnectionState.InLobby || nm.State == ConnectionState.HostMigration)
        {
            GameSession.RaiseJoinFailed("Already in a game");
            return;
        }

        nm.EnsureSocketRunning();
        joiningLobbyId = host.lobbyId;
        joinPassword = password ?? "";
        joinDeadline = Time.time + JoinReplyTimeout;

        SendJoin();
        Debug.Log($"[Online] Asking to join lobby {host.lobbyId} at {host.Endpoint}");
    }

    // Repeated until JOINING or NOLOBBY arrives.
    private void SendJoin()
    {
        nextJoinSend = Time.time + JoinRetryInterval;
        Begin(OnlineProtocol.Join);
        writer.Put(joiningLobbyId);
        Send(server);
    }

    /// <summary>Before the socket closes: UNHOST while the server still knows our endpoint.</summary>
    public void OnSocketStopping()
    {
        if (!advertising || server == null)
            return;

        Begin(OnlineProtocol.Unhost);
        writer.Put(advertisedLobbyId);
        Send(server);
        advertising = false;
    }

    // ------------------------------------------------------------------ inbound

    /// <summary>Called by NetworkManager for every unconnected packet. Returns true if it was ours.</summary>
    public bool HandleUnconnected(IPEndPoint from, NetPacketReader reader)
    {
        // Port too: with a local server, players' RTT probes share its IP.
        if (server == null || !from.Address.Equals(server.Address)
            || (from.Port != server.Port && from.Port != probeServer.Port))
            return false;

        if (!reader.TryGetString(out string tag))
            return true;

        switch (tag)
        {
            // First contact, a restarted server, or our public endpoint changed.
            case OnlineProtocol.Cookie:
            {
                long issued = reader.GetLong();
                if (issued != cookie)
                {
                    nextHello = 0f;    // register with it at once
                    nextJoinSend = 0f; // a JOIN with the old cookie was dropped
                }
                cookie = issued;
                break;
            }

            case OnlineProtocol.Welcome:
            {
                string ip = reader.GetString();
                welcomePort = reader.GetInt();
                publicEndpoint = $"{ip}:{welcomePort}";
                lastWelcome = Time.time;
                if (reader.TryGetLong(out long stamp) && stamp != 0)
                    NoteServerRtt(stamp);
                Classify();
                break;
            }

            case OnlineProtocol.Probed:
                probedPort = reader.GetInt();
                Classify();
                break;

            case OnlineProtocol.Lobbies:
                ReadLobbies(reader);
                break;

            case OnlineProtocol.Joining:
            {
                string lobbyId = reader.GetString();
                string ip = reader.GetString();
                int port = reader.GetInt();
                byte hostNat = reader.GetByte();

                // Only the JOIN we're waiting for, not a late or duplicate answer.
                if (lobbyId != joiningLobbyId)
                {
                    Debug.Log($"[Online] Ignoring JOINING for {lobbyId}: not waiting for it");
                    break;
                }
                joiningLobbyId = null;

                // A new dial would rebind the socket, away from the endpoint the host punches to.
                if (nm.State != ConnectionState.Disconnected)
                {
                    Debug.Log($"[Online] Ignoring JOINING for {lobbyId}: already {nm.State}");
                    break;
                }

                // A symmetric NAT on either side can't punch: skip the 2 s of direct attempts.
                if (hostNat == OnlineProtocol.NatSymmetric || natType == OnlineProtocol.NatSymmetric)
                    relay.MarkRelayed(new IPEndPoint(IPAddress.Parse(ip), port));

                Debug.Log($"[Online] Lobby {lobbyId}: dialling host {ip}:{port} (host NAT {hostNat})");
                nm.JoinLobby(ip, port, joinPassword);
                break;
            }

            case OnlineProtocol.NoRelay:
            {
                var peer = new IPEndPoint(IPAddress.Parse(reader.GetString()), reader.GetInt());
                Debug.Log($"[Online] {peer} is not registered with the server - direct path only");
                relay.MarkDirectOnly(peer);
                break;
            }

            case OnlineProtocol.NoLobby:
            {
                string lobbyId = reader.GetString();
                Debug.LogWarning($"[Online] Lobby {lobbyId} no longer exists");
                if (lobbyId == joiningLobbyId)
                {
                    joiningLobbyId = null;
                    GameSession.RaiseJoinFailed("Lobby no longer exists");
                }
                break;
            }

            case OnlineProtocol.Punch:
            {
                var target = new IPEndPoint(IPAddress.Parse(reader.GetString()), reader.GetInt());
                byte joinerNat = reader.GetByte();

                if (joinerNat == OnlineProtocol.NatSymmetric || natType == OnlineProtocol.NatSymmetric)
                    relay.MarkRelayed(target);

                Debug.Log($"[Online] Punching towards joiner {target} (joiner NAT {joinerNat})");
                StartCoroutine(PunchRoutine(target));
                break;
            }
        }

        return true;
    }

    private void ReadLobbies(NetPacketReader reader)
    {
        lobbies.Clear();
        int count = reader.GetInt();
        for (int i = 0; i < count; i++)
        {
            var h = new DiscoveredHost
            {
                lobbyId = reader.GetString(),
                name = reader.GetString(),
                address = reader.GetString(),
                port = reader.GetInt(),
                players = reader.GetInt(),
                maxPlayers = reader.GetInt(),
                hostNat = reader.GetByte(),
                hostName = reader.GetString(),
                hasPassword = reader.GetBool(),
                secondsRunning = reader.GetInt(),
                lastSeen = Time.time
            };

            // Estimate: our RTT to the server + the host's. Exact if relayed; direct is usually shorter.
            int hostRtt = reader.GetInt();
            h.pingMs = hostRtt >= 0 && serverRttMs >= 0f ? hostRtt + ServerRttMs : -1;
            h.pingIsEstimate = true;

            // Our own lobby is not something to join.
            if (h.lobbyId != advertisedLobbyId || !advertising)
                lobbies.Add(h);
        }
        lobbiesReceivedAt = Time.time;
    }

    private void NoteServerRtt(long stamp)
    {
        double ms = (Stopwatch.GetTimestamp() - stamp) * 1000.0 / Stopwatch.Frequency;
        if (ms < 0 || ms > 10_000)
            return; // not our stamp (new socket, stale reply)

        // Slow frames only inflate samples: take a lower one at once, smooth only upwards.
        float sample = (float)ms;
        serverRttMs = serverRttMs < 0f || sample < serverRttMs ? sample : Mathf.Lerp(serverRttMs, sample, 0.25f);
    }

    private void Classify()
    {
        if (welcomePort < 0 || probedPort < 0 || natType != OnlineProtocol.NatUnknown)
            return;

        // Same public port to both server ports: cone (punchable). Different: symmetric.
        natType = welcomePort == probedPort ? OnlineProtocol.NatEndpointIndependent : OnlineProtocol.NatSymmetric;
        Metrics.Write($"nat type={(natType == OnlineProtocol.NatSymmetric ? "symmetric" : "cone")} forcerelay={(forceRelayFlag ? 1 : 0)}");

        // -forcerelay: pose as symmetric so both ends relay (to measure direct vs relayed).
        if (forceRelayFlag)
            natType = OnlineProtocol.NatSymmetric;

        relay.ForceRelay = natType == OnlineProtocol.NatSymmetric;

        Debug.Log($"[Online] NAT: {NatDescription} (local port {boundPort}, public port {welcomePort}, probe saw {probedPort})");
        SendReport($"nat={natType} local={boundPort} public={welcomePort} probe={probedPort}");
        nextHello = 0f; // re-register with the NAT type now
        nextHost = 0f;  // and advertise now
    }

    // ------------------------------------------------------------------ hosting

    private void UpdateAdvertising()
    {
        bool shouldAdvertise = nm.IsHost && nm.State != ConnectionState.Disconnected;

        if (!shouldAdvertise)
        {
            if (advertising)
            {
                Begin(OnlineProtocol.Unhost);
                writer.Put(advertisedLobbyId);
                Send(server);
                advertising = false;
            }
            return;
        }

        if (Time.time < nextHost)
            return;
        nextHost = Time.time + HostInterval;

        // Lobby id = host's player id; after a migration the old entry expires on the server.
        advertisedLobbyId = nm.LocalPlayerId;
        advertising = true;

        Begin(OnlineProtocol.Host);
        writer.Put(advertisedLobbyId);
        writer.Put(OnlineProtocol.ClipName(nm.SessionLobbyName));
        writer.Put(Mathf.Max(1, nm.Roster.Count));
        writer.Put(nm.MaxPlayers);
        writer.Put(natType);
        writer.Put(OnlineProtocol.ClipName(nm.LocalUsername));
        writer.Put(nm.HasPassword);
        writer.Put(Mathf.Max(0, nm.SecondsRunning));
        writer.Put(ServerRttMs);
        Send(server);
    }

    private IEnumerator PunchRoutine(IPEndPoint target)
    {
        // Each packet opens our NAT for the joiner; a burst covers either arriving first.
        for (int i = 0; i < PunchCount; i++)
        {
            writer.Reset(); // not Begin: the cookie is between us and the server
            writer.Put(OnlineProtocol.PunchPacket);
            Send(target);
            yield return new WaitForSeconds(PunchSpacing);
        }
    }

    // ------------------------------------------------------------------ outbound helpers

    private void SendHello()
    {
        Begin(OnlineProtocol.Hello);
        writer.Put(nm.LocalPlayerId);
        writer.Put(natType);
        writer.Put(Stopwatch.GetTimestamp());
        Send(server);
    }

    private void SendProbe()
    {
        Begin(OnlineProtocol.Probe);
        Send(probeServer);
    }

    public void SendReport(string text)
    {
        if (server == null) return;
        Begin(OnlineProtocol.Report);
        writer.Put($"player={Short(nm.LocalPlayerId)} {text}");
        Send(server);
    }

    /// <summary>Sends the lines to the server log, several per packet, twice (UDP may lose some).</summary>
    /// <param name="progress">Share sent so far, 0 to 1; -1 if the server stopped answering.</param>
    public IEnumerator SendLog(IEnumerable<string> lines, Action<float> progress)
    {
        var packets = new List<string>();
        foreach (string line in lines)
        {
            string last = packets.Count > 0 ? packets[packets.Count - 1] : null;
            if (last != null && Encoding.UTF8.GetByteCount(last) + Encoding.UTF8.GetByteCount(line) < LogPacketBytes)
                packets[packets.Count - 1] = last + " | " + line;
            else
                packets.Add(line);
        }

        for (int i = 0; i < packets.Count * 2; i++)
        {
            if (!IsConnected)
            {
                progress(-1f);
                yield break;
            }

            int n = i % packets.Count;
            SendReport($"log {n + 1}/{packets.Count} {packets[n]}");
            progress((i + 1f) / (packets.Count * 2));
            yield return new WaitForSecondsRealtime(LogSpacing);
        }
    }

    private void DrainPathChanges()
    {
        while (relay.TryDequeueChange(out IPEndPoint ep, out PathKind kind))
        {
            Debug.Log($"[Online] Path to {ep}: {kind}");
            SendReport($"path peer={ep} kind={kind}");
        }
    }

    // A message for the server. Peers never get the cookie.
    private void Begin(string tag)
    {
        writer.Reset();
        writer.Put(tag);
        writer.Put(OnlineProtocol.GameKey);
        writer.Put(cookie);
    }

    private void Send(IPEndPoint to) => nm.SendUnconnected(writer, to);

    private static string Short(string id) => string.IsNullOrEmpty(id) || id.Length <= 8 ? id : id.Substring(0, 8);

    private static string CommandLineValue(string flag)
    {
        string[] args = Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        }
        return null;
    }
}
