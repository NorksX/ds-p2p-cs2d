using System;
using System.Collections;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using LiteNetLib;
using LiteNetLib.Utils;
using UnityEngine;

/// <summary>
/// Client side of the internet lobby / rendezvous service.
///
/// Everything here is sent from the GAME socket (NetworkManager's NetManager), never from a
/// socket of its own - the server must observe the exact NAT mapping the game traffic uses,
/// otherwise the endpoint it hands to other players would be useless.
///
/// Responsibilities:
///  1. Keepalive/registration (HELLO every few seconds) - keeps our CGNAT mapping alive and
///     lets the relay forward to us.
///  2. NAT classification (HELLO to port P, PROBE to port P+1, compare the public ports).
///  3. While hosting: advertise the lobby (HOST), answer the server's PUNCH requests.
///  4. Browsing: LIST, and JOIN -> dial the host's public endpoint.
///
/// Inactive (and the game behaves exactly as before) unless a rendezvous host is configured,
/// either in NetworkConfig.rendezvousHost or with -rendezvous host[:port] on the command line.
/// </summary>
public class OnlineLobby : MonoBehaviour
{
    public static OnlineLobby Instance { get; private set; }

    private const float HelloInterval = 5f;   // CGNAT UDP mappings can expire after ~10-35 s idle
    private const float HostInterval = 2f;
    private const float LobbyListTtl = 4f;
    private const int PunchCount = 6;
    private const float PunchSpacing = 0.15f;

    private NetworkManager nm;
    private RelayLayer relay;
    private IPEndPoint server;
    private IPEndPoint probeServer;

    private int boundPort;
    private float nextHello;
    private float nextHost;
    private bool advertising;
    private string advertisedLobbyId;

    private int welcomePort = -1;
    private int probedPort = -1;
    private byte natType = OnlineProtocol.NatUnknown;
    private string publicEndpoint = "";

    private readonly NetDataWriter writer = new NetDataWriter();
    private readonly List<DiscoveredHost> lobbies = new List<DiscoveredHost>();
    private float lobbiesReceivedAt = -100f;

    public bool IsActive => server != null;
    public byte NatType => natType;
    public string PublicEndpoint => publicEndpoint;
    public IEnumerable<DiscoveredHost> Hosts =>
        Time.time - lobbiesReceivedAt < LobbyListTtl ? lobbies : (IEnumerable<DiscoveredHost>)Array.Empty<DiscoveredHost>();

    public string NatDescription => natType switch
    {
        OnlineProtocol.NatEndpointIndependent => "cone NAT (direct P2P)",
        OnlineProtocol.NatSymmetric => "symmetric NAT (relayed)",
        _ => "NAT type unknown"
    };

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

        string configured = CommandLineValue("-rendezvous") ?? nm?.RendezvousHost;
        if (relay == null || string.IsNullOrWhiteSpace(configured))
        {
            Debug.Log("[Online] No rendezvous server configured - LAN only");
            return;
        }

        int port = nm.RendezvousPort;
        string host = configured.Trim();
        int colon = host.LastIndexOf(':');
        if (colon > 0 && int.TryParse(host.Substring(colon + 1), out int p))
        {
            port = p;
            host = host.Substring(0, colon);
        }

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
            pendingServer = t.Result;
            if (t.Result == null)
                Debug.LogError($"[Online] Could not resolve {host} - LAN only");
        });
        Debug.Log($"[Online] Resolving rendezvous server {host}:{port}");
    }

    private volatile IPEndPoint pendingServer;

    private void Update()
    {
        if (server == null)
        {
            if (pendingServer == null)
                return;
            server = pendingServer;
            probeServer = new IPEndPoint(server.Address, server.Port + OnlineProtocol.ProbePortOffset);
            relay.Server = server;
            Debug.Log($"[Online] Rendezvous server is {server}");
        }

        // Always keep the game socket open while online: we must stay registered and reachable
        // even between games, and the socket's NAT mapping IS our identity.
        nm.EnsureSocketRunning();

        if (nm.LocalPort != boundPort)
        {
            // New socket => new NAT mapping => everything learned so far is stale.
            boundPort = nm.LocalPort;
            welcomePort = probedPort = -1;
            natType = OnlineProtocol.NatUnknown;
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
        if (server == null || string.IsNullOrEmpty(host.lobbyId)) return;
        nm.EnsureSocketRunning();
        Begin(OnlineProtocol.Join);
        writer.Put(host.lobbyId);
        Send(server);
        Debug.Log($"[Online] Asking to join lobby {host.lobbyId} at {host.Endpoint}");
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
        if (server == null || !from.Address.Equals(server.Address))
            return false;

        if (!reader.TryGetString(out string tag))
            return true;

        switch (tag)
        {
            case OnlineProtocol.Welcome:
            {
                string ip = reader.GetString();
                welcomePort = reader.GetInt();
                publicEndpoint = $"{ip}:{welcomePort}";
                Classify();
                break;
            }

            case OnlineProtocol.Probed:
                reader.GetString();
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

                // A duplicate JOINING (double click) must not restart the dial: JoinLobby would
                // abandon the attempt in flight and rebind the socket, i.e. move away from the
                // very endpoint the host was just told to punch towards.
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
                nm.JoinLobby(ip, port);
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
                Debug.LogWarning($"[Online] Lobby {reader.GetString()} no longer exists");
                break;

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
                lastSeen = Time.time
            };

            // Our own lobby is not something to join.
            if (h.lobbyId != advertisedLobbyId || !advertising)
                lobbies.Add(h);
        }
        lobbiesReceivedAt = Time.time;
    }

    private void Classify()
    {
        if (welcomePort < 0 || probedPort < 0 || natType != OnlineProtocol.NatUnknown)
            return;

        // Same public port towards two different server ports => the NAT reuses one mapping
        // for every destination (endpoint-independent mapping): punchable. Different ports =>
        // per-destination mapping (symmetric): the port the server saw is useless to peers.
        natType = welcomePort == probedPort ? OnlineProtocol.NatEndpointIndependent : OnlineProtocol.NatSymmetric;
        relay.ForceRelay = natType == OnlineProtocol.NatSymmetric;

        Debug.Log($"[Online] NAT: {NatDescription} (local port {boundPort}, public port {welcomePort}, probe saw {probedPort})");
        SendReport($"nat={natType} local={boundPort} public={welcomePort} probe={probedPort}");
        nextHello = 0f; // re-register promptly with the NAT type filled in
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
        // under its own id and the old entry expires on the server after a few seconds.
        advertisedLobbyId = nm.LocalPlayerId;
        advertising = true;

        Begin(OnlineProtocol.Host);
        writer.Put(advertisedLobbyId);
        writer.Put($"{nm.LocalUsername}'s game");
        writer.Put(Mathf.Max(1, nm.Roster.Count));
        writer.Put(nm.MaxPlayers);
        writer.Put(natType);
        Send(server);
    }

    private IEnumerator PunchRoutine(IPEndPoint target)
    {
        // Each outbound packet creates/refreshes our NAT's mapping and filter entry for the
        // joiner, so its connect requests are let in. A burst covers the joiner's request
        // arriving before or after ours.
        for (int i = 0; i < PunchCount; i++)
        {
            Begin(OnlineProtocol.PunchPacket);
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

    private void DrainPathChanges()
    {
        while (relay.TryDequeueChange(out IPEndPoint ep, out PathKind kind))
        {
            Debug.Log($"[Online] Path to {ep}: {kind}");
            SendReport($"path peer={ep} kind={kind}");
        }
    }

    private void Begin(string tag)
    {
        writer.Reset();
        writer.Put(tag);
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
