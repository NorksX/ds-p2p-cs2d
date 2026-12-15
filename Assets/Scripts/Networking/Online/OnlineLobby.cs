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
/// Client side of the internet lobby / rendezvous service.
///
/// Everything here is sent from the GAME socket (NetworkManager's NetManager), never from a
/// socket of its own - the server must observe the exact NAT mapping the game traffic uses,
/// otherwise the endpoint it hands to other players would be useless.
///
/// Responsibilities:
///  1. Keepalive/registration (HELLO every few seconds) - keeps our CGNAT mapping alive and
///     lets the relay forward to us. WELCOME echoes the HELLO's timestamp: our RTT to the server.
///  2. NAT classification (HELLO to port P, PROBE to port P+1, compare the public ports).
///  3. While hosting: advertise the lobby (HOST), answer the server's PUNCH requests.
///  4. Browsing: LIST, and JOIN -> dial the host's public endpoint.
///
/// Inactive (and the game behaves exactly as before) unless a rendezvous address is set: in
/// NetworkConfig.rendezvousHost, with -rendezvous host[:port] (which then cannot be changed), or
/// at runtime through GameSession.ServerAddress.
/// </summary>
public class OnlineLobby : MonoBehaviour
{
    public static OnlineLobby Instance { get; private set; }

    private const float HelloInterval = 5f;   // CGNAT UDP mappings can expire after ~10-35 s idle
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

    // "host[:port]", "" = LAN only. A switch requested mid-game is queued until we are back in the
    // menu: relayed peers of the running game depend on the current server.
    private string address = "";
    private string queuedAddress;
    private bool addressLocked;     // -rendezvous on the command line
    private bool addressSetByUser;
    private bool started;

    private readonly object resolveGate = new object();
    private int resolveGeneration;  // a lookup for an address we have since left is ignored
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
    private long cookie; // issued by the server for our public endpoint; 0 until it has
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

    /// <summary>The address in effect, or the one queued to take effect after leaving the game.</summary>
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

    /// <summary>Forget a JOIN in flight, so a late JOINING does not start a dial after the player gave up.</summary>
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

        // -rendezvous beats a value the UI set before we existed, which beats the config asset.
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

    /// <summary>
    /// Switch rendezvous server at runtime ("host" or "host:port"; "" = LAN only). Applies at once
    /// in the menu, or after leaving when called mid-game. Ignored if -rendezvous was given.
    /// </summary>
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

        // Same address and already working (or on its way): nothing to do. After a failed lookup
        // setting it again retries.
        if (value == address && (value.Length == 0 || server != null || IsResolving()))
            return;

        Apply(value);
    }

    private bool IsResolving()
    {
        lock (resolveGate) return resolving;
    }

    // Leave the old server cleanly, forget everything learned through it, start on the new one.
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

        // Always keep the game socket open while online: we must stay registered and reachable
        // even between games, and the socket's NAT mapping IS our identity.
        nm.EnsureSocketRunning();

        if (nm.LocalPort != boundPort)
        {
            // New socket => new NAT mapping => everything learned so far is stale.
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

    /// <summary>Join an internet lobby: the server tells the host to punch towards us, we dial the host.</summary>
    public void Join(DiscoveredHost host)
    {
        Join(host, "");
    }

    /// <summary>As <see cref="Join(DiscoveredHost)"/>; the password goes to the host only, never to the server.</summary>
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

    // Repeated until JOINING or NOLOBBY arrives. The server answers every copy the same way.
    private void SendJoin()
    {
        nextJoinSend = Time.time + JoinRetryInterval;
        Begin(OnlineProtocol.Join);
        writer.Put(joiningLobbyId);
        Send(server);
    }

    /// <summary>
    /// Called by NetworkManager right before it closes the game socket (leave, abort, re-host).
    /// Withdraw our lobby while the socket - the endpoint the server knows as host - still
    /// exists; afterwards the server would reject the UNHOST and list a dead lobby until it expires.
    /// </summary>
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
        // Port too, not just the address: with a server on this machine the players share its IP,
        // and their RTT probes would be swallowed here.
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

                // Only the JOIN we are waiting for: a late answer after we gave up (or a
                // duplicate from a double click) must not start a dial nobody asked for any more.
                if (lobbyId != joiningLobbyId)
                {
                    Debug.Log($"[Online] Ignoring JOINING for {lobbyId}: not waiting for it");
                    break;
                }
                joiningLobbyId = null;

                // Restarting a dial would rebind the socket, i.e. move away from the very
                // endpoint the host was just told to punch towards.
                if (nm.State != ConnectionState.Disconnected)
                {
                    Debug.Log($"[Online] Ignoring JOINING for {lobbyId}: already {nm.State}");
                    break;
                }

                // Two symmetric NATs can never punch; one symmetric side is also hopeless
                // without port prediction. Skip the 2 s of futile direct attempts.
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

            // We cannot time the path to a host we have not met, but both legs through the server
            // are measured: ours, and the host's (it reports it in HOST). A relayed path is exactly
            // that; a direct one is usually shorter.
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

        // A slow frame can only inflate a sample (the first one lands in the scene load), so take
        // a lower value at once and smooth only upwards.
        float sample = (float)ms;
        serverRttMs = serverRttMs < 0f || sample < serverRttMs ? sample : Mathf.Lerp(serverRttMs, sample, 0.25f);
    }

    private void Classify()
    {
        if (welcomePort < 0 || probedPort < 0 || natType != OnlineProtocol.NatUnknown)
            return;

        // Same public port towards two different server ports => the NAT reuses one mapping
        // for every destination (endpoint-independent mapping): punchable. Different ports =>
        // per-destination mapping (symmetric): the port the server saw is useless to peers.
        natType = welcomePort == probedPort ? OnlineProtocol.NatEndpointIndependent : OnlineProtocol.NatSymmetric;
        Metrics.Write($"nat type={(natType == OnlineProtocol.NatSymmetric ? "symmetric" : "cone")} forcerelay={(forceRelayFlag ? 1 : 0)}");

        // For measuring: the same two PCs, once direct and once relayed. Posing as symmetric
        // makes both ends choose the relay.
        if (forceRelayFlag)
            natType = OnlineProtocol.NatSymmetric;

        relay.ForceRelay = natType == OnlineProtocol.NatSymmetric;

        Debug.Log($"[Online] NAT: {NatDescription} (local port {boundPort}, public port {welcomePort}, probe saw {probedPort})");
        SendReport($"nat={natType} local={boundPort} public={welcomePort} probe={probedPort}");
        nextHello = 0f; // re-register promptly with the NAT type filled in
        nextHost = 0f;  // and list our lobby now rather than at the next interval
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

        // Lobby id = current host's player id. After a host migration the new host advertises
        // under its own id and the old entry expires on the server after a few seconds. Name,
        // password flag and running time survive: they travel in the roster.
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
        // Each outbound packet creates/refreshes our NAT's mapping and filter entry for the
        // joiner, so its connect requests are let in. A burst covers the joiner's request
        // arriving before or after ours.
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

    /// <summary>
    /// Puts the lines into the server's log, several per message: "log 3/85 line | line". UDP can
    /// lose some, so all of it goes twice; every line has its own time, so doubles are easy to drop.
    /// </summary>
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
