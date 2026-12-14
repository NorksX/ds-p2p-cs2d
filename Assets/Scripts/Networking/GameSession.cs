using System;
using System.Collections.Generic;
using System.Net;

/// <summary>One row of the server browser.</summary>
public struct LobbyListing
{
    public string key;            // stable row id: lobbyId (online) or ip:port (LAN)
    public bool isOnline;
    public string lobbyName;
    public string hostName;
    public bool hasPassword;
    public int players;
    public int maxPlayers;
    public int pingMs;            // -1 = unknown
    public bool pingIsEstimate;   // online: your RTT to the server + the host's RTT to it
    public int minutesRunning;    // -1 = unknown

    public bool IsFull => players >= maxPlayers;
}

/// <summary>One row of the Tab scoreboard.</summary>
public struct PlayerRow
{
    public string playerId;
    public string name;
    public bool isHost;
    public bool isLocal;
    public int kills;
    public int deaths;
    public int pingMs;            // your RTT to this player; -1 = unknown or the local row
    public string path;           // "Direct", "Relayed", "Connecting" or "LAN"; "" for the local row
}

public struct HostOptions
{
    public string playerName;
    public string lobbyName;
    public string password;       // empty = open lobby
    public int port;              // <= 0 = NetworkConfig.gamePort
}

/// <summary>
/// The only networking API the menus and HUD use: hosting, the lobby list, joining,
/// leaving and the scoreboard. Keeps the UI independent of NetworkManager's internals.
///
/// Passwords travel in plaintext inside the join request (and to session members in the
/// roster, so a new host can enforce them after a migration). They keep strangers out of a
/// lobby; they are not a secret.
/// </summary>
public static class GameSession
{
    /// <summary>Main thread. Reason text for the player, e.g. "Wrong password", "Lobby is full", "Could not reach host".</summary>
    public static event Action<string> JoinFailed;

    // Values set before NetworkManager / OnlineLobby existed; handed over when they do.
    private static string pendingPlayerName;
    private static string pendingServerAddress;

    private static readonly List<DiscoveredHost> scratch = new List<DiscoveredHost>();

    // Last listing per key, so a lobby that dropped out of a stale list can still be joined;
    // a host that is really gone then fails with a proper reason.
    private static readonly Dictionary<string, DiscoveredHost> lastListed = new Dictionary<string, DiscoveredHost>();

    private static NetworkManager Net => NetworkManager.Instance;

    /// <summary>
    /// Name in the roster and the join request; max 24 characters, need not be unique. Applies
    /// from the next host or join. -username on the command line wins (see PlayerNameLocked).
    /// </summary>
    public static string PlayerName
    {
        get
        {
            FlushPendingName();
            return Net != null ? Net.LocalUsername : pendingPlayerName ?? "";
        }
        set
        {
            pendingPlayerName = OnlineProtocol.ClipName(value);
            FlushPendingName();
        }
    }

    /// <summary>True when -username was given: setting PlayerName then has no effect.</summary>
    public static bool PlayerNameLocked => Net != null && Net.UsernameFromCommandLine;

    /// <summary>
    /// Rendezvous server as "host" or "host:port"; empty = LAN only. Applies at once in the menu;
    /// set during a game it applies after leaving. -rendezvous on the command line wins.
    /// </summary>
    public static string ServerAddress
    {
        get
        {
            if (OnlineLobby.Instance != null)
                return OnlineLobby.Instance.ServerAddress;
            return pendingServerAddress ?? (Net != null ? Net.RendezvousHost : "");
        }
        set
        {
            string address = value?.Trim() ?? "";
            if (OnlineLobby.Instance != null)
                OnlineLobby.Instance.SetServerAddress(address);
            else
                pendingServerAddress = address;
        }
    }

    /// <summary>True when -rendezvous was given: setting ServerAddress then has no effect.</summary>
    public static bool ServerAddressLocked => OnlineLobby.Instance != null && OnlineLobby.Instance.ServerAddressLocked;

    public static ConnectionState State => Net != null ? Net.State : ConnectionState.Disconnected;
    public static bool IsHost => Net != null && Net.IsHost;

    /// <summary>A join is in flight: waiting for the lobby server's introduction or for the host to accept.</summary>
    public static bool IsJoining =>
        State == ConnectionState.ConnectingToLobby || (OnlineLobby.Instance != null && OnlineLobby.Instance.IsJoining);

    /// <summary>True once the local player is spawned (in a game, as host or client).</summary>
    public static bool InGame =>
        Net != null && PlayerSpawner.Instance != null && PlayerSpawner.Instance.GetPlayer(Net.LocalPlayerId) != null;

    /// <summary>Name of the game we are in; "" in the menu.</summary>
    public static string CurrentLobbyName => Net != null && Net.State != ConnectionState.Disconnected ? Net.SessionLobbyName : "";

    /// <summary>Player limit of the game we are in (or would host).</summary>
    public static int MaxPlayers => Net != null ? Net.MaxPlayers : 4;

    /// <summary>One line for the scoreboard footer, e.g. "Online - 1.2.3.4:5000 - cone NAT (direct P2P)" or "LAN only".</summary>
    public static string ConnectionSummary
    {
        get
        {
            OnlineLobby online = OnlineLobby.Instance;
            return online != null ? online.StatusText : "LAN only";
        }
    }

    public static bool Host(HostOptions options, out string error)
    {
        error = null;
        if (Net == null)
        {
            error = "Network not ready";
            return false;
        }

        if (!string.IsNullOrWhiteSpace(options.playerName))
            PlayerName = options.playerName;
        FlushPendingName();

        if (Net.State != ConnectionState.Disconnected)
        {
            error = "Already in a game";
            return false;
        }

        int port = options.port > 0 ? options.port : DefaultPort;
        if (!Net.HostLobby(port, options.lobbyName, options.password))
        {
            error = $"Could not host on port {port} - is it in use?";
            return false;
        }

        return true;
    }

    public static void RefreshLobbies()
    {
        if (LanDiscovery.Instance != null)
            LanDiscovery.Instance.Refresh();
        if (OnlineLobby.Instance != null && OnlineLobby.Instance.IsActive)
            OnlineLobby.Instance.RequestList();
    }

    public static void GetLobbies(List<LobbyListing> into)
    {
        into.Clear();
        CollectHosts();

        foreach (DiscoveredHost host in scratch)
        {
            into.Add(new LobbyListing
            {
                key = KeyOf(host),
                isOnline = host.IsOnline,
                lobbyName = !string.IsNullOrEmpty(host.name) ? host.name : host.Endpoint,
                hostName = host.hostName ?? "",
                hasPassword = host.hasPassword,
                players = host.players,
                maxPlayers = host.maxPlayers,
                pingMs = host.pingMs,
                pingIsEstimate = host.pingIsEstimate,
                minutesRunning = host.MinutesRunning,
            });
        }
    }

    /// <summary>Join a row of the browser. Failures arrive through <see cref="JoinFailed"/>.</summary>
    public static void Join(string lobbyKey, string password)
    {
        FlushPendingName();
        CollectHosts();

        if (string.IsNullOrEmpty(lobbyKey) || !lastListed.TryGetValue(lobbyKey, out DiscoveredHost host))
        {
            RaiseJoinFailed("Lobby no longer exists");
            return;
        }

        Metrics.JoinStarted();
        if (host.IsOnline)
        {
            if (OnlineLobby.Instance != null)
                OnlineLobby.Instance.Join(host, password);
            else
                RaiseJoinFailed("Not connected to the lobby server");
        }
        else if (Net != null)
        {
            Net.JoinLobby(host.address, host.port, password);
        }
    }

    /// <summary>Join by address: "1.2.3.4" with a port, or "host:port" with port &lt;= 0. LAN or a forwarded port.</summary>
    public static void JoinDirect(string address, int port, string password)
    {
        if (Net == null)
        {
            RaiseJoinFailed("Network not ready");
            return;
        }

        FlushPendingName();
        address = address?.Trim() ?? "";

        int colon = address.LastIndexOf(':');
        if (port <= 0 && colon > 0 && int.TryParse(address.Substring(colon + 1), out int parsed))
        {
            port = parsed;
            address = address.Substring(0, colon);
        }

        if (address.Length == 0)
        {
            RaiseJoinFailed("Enter the host's address");
            return;
        }

        Metrics.JoinStarted();
        Net.JoinLobby(address, port > 0 ? port : DefaultPort, password);
    }

    /// <summary>
    /// Back to the menu: despawns everything, state Disconnected, ready to host or join again.
    /// If we were host, the others elect a new host and carry on.
    /// </summary>
    public static void Leave()
    {
        if (OnlineLobby.Instance != null)
            OnlineLobby.Instance.CancelJoin();
        if (Net != null)
            Net.LeaveLobby();
    }

    /// <summary>
    /// Send this PC's measurements (metrics.log) to the lobby server's log. Takes a few seconds;
    /// <paramref name="status"/> gets a line for the player and whether it is still sending.
    /// </summary>
    public static void SendLogs(Action<string, bool> status)
    {
        OnlineLobby online = OnlineLobby.Instance;
        if (online == null || !online.IsConnected)
        {
            status("Not connected to the server.", false);
            return;
        }

        string[] lines = Metrics.ReadAll();
        if (lines.Length == 0)
        {
            status("Nothing to send yet: play a game first.", false);
            return;
        }

        online.StartCoroutine(online.SendLog(lines, p => status(
            p < 0f ? "The server stopped answering. Please try again."
            : p < 1f ? $"Sending... {p * 100f:0} %"
            : $"Sent, thank you! ({lines.Length} lines)", p >= 0f && p < 1f)));
    }

    public static void GetPlayers(List<PlayerRow> into)
    {
        into.Clear();
        if (Net == null)
            return;

        bool online = OnlineLobby.Instance != null && OnlineLobby.Instance.IsActive;

        foreach (RosterEntry entry in Net.Roster)
        {
            bool isLocal = entry.playerId == Net.LocalPlayerId;
            ScoreEntry score = Net.Scores.Get(entry.playerId);

            into.Add(new PlayerRow
            {
                playerId = entry.playerId,
                name = entry.username,
                isHost = entry.playerId == Net.CurrentHostId,
                isLocal = isLocal,
                kills = score.kills,
                deaths = score.deaths,
                pingMs = isLocal ? -1 : Net.GetPingMs(entry.playerId),
                path = isLocal ? "" : PathTo(entry, online),
            });
        }
    }

    internal static void RaiseJoinFailed(string reason) => JoinFailed?.Invoke(reason);

    /// <summary>For OnlineLobby: a ServerAddress set before it existed.</summary>
    internal static bool TakePendingServerAddress(out string address)
    {
        address = pendingServerAddress ?? "";
        bool had = pendingServerAddress != null;
        pendingServerAddress = null;
        return had;
    }

    // The roster carries every member's public endpoint (the host's as we dialled it), and the
    // relay layer tracks the path per endpoint - for clients too, via the RTT probes.
    private static string PathTo(RosterEntry entry, bool online)
    {
        if (!online || !IPAddress.TryParse(entry.ipAddress, out IPAddress ip) || !RelayLayer.IsPublic(ip))
            return "LAN";

        switch (Net.Relay.GetPath(new IPEndPoint(ip, entry.listenPort)))
        {
            case PathKind.Direct: return "Direct";
            case PathKind.Relayed: return "Relayed";
            default: return "Connecting";
        }
    }

    private static int DefaultPort => Net != null && Net.Config != null ? Net.Config.gamePort : 7777;

    private static void FlushPendingName()
    {
        if (pendingPlayerName == null || Net == null)
            return;
        Net.SetUsername(pendingPlayerName);
        pendingPlayerName = null;
    }

    private static string KeyOf(DiscoveredHost host) => host.IsOnline ? host.lobbyId : host.Endpoint;

    private static void CollectHosts()
    {
        scratch.Clear();
        if (LanDiscovery.Instance != null)
            scratch.AddRange(LanDiscovery.Instance.Hosts);
        if (OnlineLobby.Instance != null)
        {
            // Reachable both ways: keep the LAN row, which needs no lobby server.
            foreach (DiscoveredHost online in OnlineLobby.Instance.Hosts)
            {
                if (!scratch.Exists(lan => lan.hostId == online.lobbyId))
                    scratch.Add(online);
            }
        }

        foreach (DiscoveredHost host in scratch)
            lastListed[KeyOf(host)] = host;
    }
}
