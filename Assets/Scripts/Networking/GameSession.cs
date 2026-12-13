using System;
using System.Collections.Generic;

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
    public string path;           // "Direct", "Relayed" or "LAN"; "" for the local row
}

public struct HostOptions
{
    public string playerName;
    public string lobbyName;
    public string password;       // empty = open lobby
    public int port;
}

/// <summary>
/// The only networking API the menus and HUD use: hosting, the lobby list, joining,
/// leaving and the scoreboard. Keeps the UI independent of NetworkManager's internals.
/// </summary>
public static class GameSession
{
    /// <summary>Main thread. Reason text for the player, e.g. "Wrong password", "Lobby is full", "Timed out".</summary>
    public static event Action<string> JoinFailed;

    private static string playerName = "";
    private static string serverAddress = "";
    private static readonly List<DiscoveredHost> scratch = new List<DiscoveredHost>();

    private static NetworkManager Net => NetworkManager.Instance;

    public static string PlayerName
    {
        get => !string.IsNullOrEmpty(playerName) ? playerName : (Net != null ? Net.LocalUsername : "");
        set => playerName = value?.Trim() ?? "";
    }

    /// <summary>Rendezvous server as "host" or "host:port"; empty = LAN only.</summary>
    public static string ServerAddress
    {
        get => !string.IsNullOrEmpty(serverAddress) ? serverAddress : (Net != null ? Net.RendezvousHost : "");
        set => serverAddress = value?.Trim() ?? "";
    }

    public static ConnectionState State => Net != null ? Net.State : ConnectionState.Disconnected;
    public static bool IsHost => Net != null && Net.IsHost;

    /// <summary>True once the local player is spawned (in a game, as host or client).</summary>
    public static bool InGame =>
        Net != null && PlayerSpawner.Instance != null && PlayerSpawner.Instance.GetPlayer(Net.LocalPlayerId) != null;

    /// <summary>One line for the scoreboard footer, e.g. "Online - 1.2.3.4:5000 - cone NAT" or "LAN only".</summary>
    public static string ConnectionSummary
    {
        get
        {
            OnlineLobby online = OnlineLobby.Instance;
            if (online == null || !online.IsActive)
                return "LAN only";
            return $"Online - {online.PublicEndpoint} - {online.NatDescription}";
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

        if (!Net.HostLobby(options.port))
        {
            error = $"Could not host on port {options.port}";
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
                key = host.IsOnline ? host.lobbyId : host.Endpoint,
                isOnline = host.IsOnline,
                lobbyName = host.IsOnline ? host.name : host.Endpoint,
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

        foreach (DiscoveredHost host in scratch)
        {
            string key = host.IsOnline ? host.lobbyId : host.Endpoint;
            if (key != lobbyKey)
                continue;

            if (host.IsOnline && OnlineLobby.Instance != null)
                OnlineLobby.Instance.Join(host);
            else if (Net != null)
                Net.JoinLobby(host.address, host.port);
            return;
        }

        RaiseJoinFailed("Lobby no longer exists");
    }

    public static void JoinDirect(string address, int port, string password)
    {
        if (Net != null)
            Net.JoinLobby(address, port);
    }

    public static void Leave()
    {
        if (Net != null)
            Net.LeaveLobby();
    }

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
                path = "",
            });
        }
    }

    internal static void RaiseJoinFailed(string reason) => JoinFailed?.Invoke(reason);

    private static void CollectHosts()
    {
        scratch.Clear();
        if (LanDiscovery.Instance != null)
            scratch.AddRange(LanDiscovery.Instance.Hosts);
        if (OnlineLobby.Instance != null)
            scratch.AddRange(OnlineLobby.Instance.Hosts);
    }
}
