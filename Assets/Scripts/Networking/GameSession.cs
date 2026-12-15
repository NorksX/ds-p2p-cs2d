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
/// STAND-IN until part 6 (the real file is on testing). The only networking API the menus and HUD use: hosting, the lobby list, joining,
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

    private static string playerName = "";

    private static readonly List<DiscoveredHost> scratch = new List<DiscoveredHost>();
    private static readonly Dictionary<string, DiscoveredHost> lastListed = new Dictionary<string, DiscoveredHost>();

    private static NetworkManager Net => NetworkManager.Instance;

    // Stand-in: kept here only; NetworkManager.SetUsername arrives in part 4.
    public static string PlayerName
    {
        get => playerName;
        set => playerName = value?.Trim() ?? "";
    }

    public static bool PlayerNameLocked => false;

    // Stand-in: no lobby server until part 6.
    public static string ServerAddress { get => ""; set { } }
    public static bool ServerAddressLocked => false;

    public static ConnectionState State => Net != null ? Net.State : ConnectionState.Disconnected;
    public static bool IsHost => Net != null && Net.IsHost;
    public static bool IsJoining => State == ConnectionState.ConnectingToLobby;

    public static bool InGame =>
        Net != null && PlayerSpawner.Instance != null && PlayerSpawner.Instance.GetPlayer(Net.LocalPlayerId) != null;

    // Stand-in: lobby names arrive in part 4.
    public static string CurrentLobbyName => "";

    public static int MaxPlayers => Net != null ? Net.MaxPlayers : 4;

    public static string ConnectionSummary => "LAN only";

    // Stand-in: lobby name and password are ignored until part 4.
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

        if (Net.State != ConnectionState.Disconnected)
        {
            error = "Already in a game";
            return false;
        }

        int port = options.port > 0 ? options.port : DefaultPort;
        if (!Net.HostLobby(port))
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
    }

    public static void GetLobbies(List<LobbyListing> into)
    {
        into.Clear();
        CollectHosts();

        foreach (DiscoveredHost host in scratch)
        {
            into.Add(new LobbyListing
            {
                key = host.Endpoint,
                isOnline = false,
                lobbyName = host.Endpoint,
                hostName = "",
                hasPassword = false,
                players = host.players,
                maxPlayers = host.maxPlayers,
                pingMs = -1,
                pingIsEstimate = false,
                minutesRunning = -1,
            });
        }
    }

    public static void Join(string lobbyKey, string password)
    {
        CollectHosts();

        if (string.IsNullOrEmpty(lobbyKey) || !lastListed.TryGetValue(lobbyKey, out DiscoveredHost host))
        {
            RaiseJoinFailed("Lobby no longer exists");
            return;
        }

        if (Net != null)
            Net.JoinLobby(host.address, host.port);
    }

    public static void JoinDirect(string address, int port, string password)
    {
        if (Net == null)
        {
            RaiseJoinFailed("Network not ready");
            return;
        }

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

        Net.JoinLobby(address, port > 0 ? port : DefaultPort);
    }

    public static void Leave()
    {
        if (Net != null)
            Net.LeaveLobby();
    }

    // Stand-in: sending logs arrives in part 6.
    public static void SendLogs(Action<string, bool> status)
    {
        status("Not connected to the server.", false);
    }

    // Stand-in: kills, deaths and ping arrive in part 4, the path in part 6.
    public static void GetPlayers(List<PlayerRow> into)
    {
        into.Clear();
        if (Net == null)
            return;

        foreach (RosterEntry entry in Net.Roster)
        {
            bool isLocal = entry.playerId == Net.LocalPlayerId;
            into.Add(new PlayerRow
            {
                playerId = entry.playerId,
                name = entry.username,
                isHost = entry.playerId == Net.CurrentHostId,
                isLocal = isLocal,
                kills = 0,
                deaths = 0,
                pingMs = -1,
                path = isLocal ? "" : "LAN",
            });
        }
    }

    internal static void RaiseJoinFailed(string reason) => JoinFailed?.Invoke(reason);

    private static int DefaultPort => Net != null && Net.Config != null ? Net.Config.gamePort : 7777;

    private static void CollectHosts()
    {
        scratch.Clear();
        if (LanDiscovery.Instance != null)
            scratch.AddRange(LanDiscovery.Instance.Hosts);

        foreach (DiscoveredHost host in scratch)
            lastListed[host.Endpoint] = host;
    }
}
