using UnityEngine;
using LiteNetLib;
using LiteNetLib.Utils;
using System.Collections.Generic;
using System.Collections;
using System;

/// <summary>
/// Core network manager
/// </summary>
public class NetworkManager : MonoBehaviour, INetEventListener
{
    public static NetworkManager Instance { get; private set; }
    
    [Header("Configuration")]
    [SerializeField] private NetworkConfig config;
    
    [Header("Local Player")]
    [SerializeField] private string localPlayerId;
    [SerializeField] private string localPlayerUsername = "Player";
    
    // Network state
    private NetManager netManager;
    private ConnectionState state = ConnectionState.Disconnected;
    
    // Identified participants, keyed by stable playerId. NetPeer.Id is connection-local and
    // differs on every machine, so it serves only as a lookup index into this.
    private Dictionary<string, PeerInfo> peers = new Dictionary<string, PeerInfo>();
    private Dictionary<int, string> playerIdByNetPeer = new Dictionary<int, string>();

    // Authoritative participant list. Host builds and broadcasts it; clients cache it.
    private List<RosterEntry> roster = new List<RosterEntry>();

    private string currentHostId;
    private int localSpawnSlot = -1;

    // Measures RTT to every participant and ranks them. Owns the whole latency side of host
    // election; a plain object rather than a component, so none of this needs scene wiring.
    private HostQualityMonitor quality;
    private readonly List<string> meshPeersToDrop = new List<string>();

    private bool isHost;

    public event Action<INetworkMessage, NetPeer> OnMessageReceived;
    
    // Properties
    public ConnectionState State => state;
    public bool IsHost => isHost;
    public string LocalPlayerId => localPlayerId;
    public IReadOnlyDictionary<string, PeerInfo> ConnectedPeers => peers;
    public IReadOnlyList<RosterEntry> Roster => roster;
    public string CurrentHostId => currentHostId;
    public NetworkConfig Config => config;

    // Online mode (OnlineLobby). The relay layer sits under LiteNetLib and is a no-op until a
    // rendezvous server is set on it, so LAN play is byte-for-byte unchanged.
    public RelayLayer Relay => relayLayer;
    public string LocalUsername => localPlayerUsername;
    public string RendezvousHost => config != null ? config.rendezvousHost : "";
    public int RendezvousPort => config != null ? config.rendezvousPort : OnlineProtocol.DefaultServerPort;
    private RelayLayer relayLayer;

    // Election tunables are read through here, never straight off the asset, so a command line
    // can retune a demo without a rebuild. Overriding the ScriptableObject itself would be
    // worse than useless: every instance on one machine shares that asset, and in the Editor a
    // runtime write to it persists into the project.
    public float SimulatedExtraMs => Overridden("rttExtraMs", config != null ? config.rttSimulatedExtraMs : 0f);
    public float RttProbeInterval => Overridden("rttProbeInterval", config != null ? config.rttProbeInterval : 3000f);
    public int RttMinSamples => (int)Overridden("rttMinSamples", config != null ? config.rttMinSamples : 5);
    public float ProactiveCheckInterval => Overridden("proactiveCheckInterval", config != null ? config.proactiveCheckInterval : 30000f);
    public float ProactiveThresholdFactor => Overridden("proactiveThresholdFactor", config != null ? config.proactiveThresholdFactor : 3f);
    public int ProactiveSustainedChecks => (int)Overridden("proactiveSustainedChecks", config != null ? config.proactiveSustainedChecks : 2);
    public float ProactiveCooldown => Overridden("proactiveCooldown", config != null ? config.proactiveCooldown : 60000f);
    public float ProactiveMinCostGap => Overridden("proactiveMinCostGap", config != null ? config.proactiveMinCostGap : 100f);

    // The port actually bound, which after a migration is the ephemeral one this peer took as
    // a client - not config.gamePort. Discovery advertises this.
    public int LocalPort => netManager != null ? netManager.LocalPort : 0;
    public int MaxPlayers => config != null ? config.maxPlayers : 4;

    // Session settings. Chosen by whoever hosted first, then carried in every roster, so the host
    // elected after a migration enforces the same password and re-advertises the same lobby.
    private string sessionLobbyName = "";
    private string sessionPassword = "";
    private float sessionStartedAt; // Time.realtimeSinceStartup on this machine

    // The dial in flight, so its failure is told apart from any other link closing.
    private NetPeer connectingPeer;
    private string joinPassword = "";
    private string lastJoinFailure;

    public string SessionLobbyName => sessionLobbyName;
    public bool HasPassword => !string.IsNullOrEmpty(sessionPassword);
    public int SecondsRunning => state == ConnectionState.Disconnected ? -1 : Mathf.Max(0, (int)(Time.realtimeSinceStartup - sessionStartedAt));
    public ScoreBoard Scores { get; } = new ScoreBoard();
    public bool UsernameFromCommandLine => !string.IsNullOrEmpty(cliUsername);

    /// <summary>Our smoothed RTT to a participant in whole ms; -1 if not measured yet.</summary>
    public int GetPingMs(string playerId)
    {
        float rtt = quality != null ? quality.EstimatedRttTo(playerId) : -1f;
        return rtt < 0f ? -1 : Mathf.RoundToInt(rtt);
    }

    /// <summary>
    /// The name sent in the join request and shown in the roster. Applies from the next host or
    /// join (a host's own roster row updates at once). -username on the command line wins.
    /// </summary>
    public void SetUsername(string name)
    {
        name = OnlineProtocol.ClipName(name);
        if (string.IsNullOrEmpty(name) || name == localPlayerUsername)
            return;

        if (!string.IsNullOrEmpty(cliUsername))
        {
            Debug.Log($"[NetworkManager] Keeping -username {cliUsername}, ignoring '{name}'");
            return;
        }

        localPlayerUsername = name;
        Debug.Log($"[NetworkManager] I am now {localPlayerUsername} ({localPlayerId})");
    }

//peer table

    private PeerInfo RegisterPeer(string playerId, string username, int spawnSlot, NetPeer peer)
    {
        // Drop any stale NetPeer mapping if this player reconnected on a new connection.
        if (peers.TryGetValue(playerId, out PeerInfo existing) && existing.netPeer != null)
            playerIdByNetPeer.Remove(existing.netPeer.Id);

        PeerInfo info = new PeerInfo(playerId, username, spawnSlot, peer);
        peers[playerId] = info;
        playerIdByNetPeer[peer.Id] = playerId;
        peer.Tag = playerId;
        return info;
    }

    /// <summary>
    /// The player behind a connection, or null for a stranger who has not joined. Either it
    /// identified itself (with the password), or it is dialling from a roster member's address.
    /// </summary>
    private string PlayerIdOf(NetPeer peer)
    {
        return peer.Tag as string ?? FindRosterEntryByEndpoint(peer)?.playerId;
    }

    private void UnregisterPeer(string playerId)
    {
        if (!peers.TryGetValue(playerId, out PeerInfo info))
            return;

        if (info.netPeer != null)
            playerIdByNetPeer.Remove(info.netPeer.Id);

        peers.Remove(playerId);
    }

    private PeerInfo FindPeer(NetPeer peer)
    {
        if (peer == null || !playerIdByNetPeer.TryGetValue(peer.Id, out string playerId))
            return null;

        // Ids are reused, so the link itself has to match.
        return peers.TryGetValue(playerId, out PeerInfo info) && info.netPeer == peer ? info : null;
    }

//roster

    // Lowest free slot, so a departing player's slot is reused instead of leaking.
    private int AllocateSpawnSlot()
    {
        for (int slot = 0; slot < config.maxPlayers; slot++)
        {
            if (slot == localSpawnSlot)
                continue;

            bool taken = false;
            foreach (var p in peers.Values)
            {
                if (p.assignedPlayerPosition == slot)
                {
                    taken = true;
                    break;
                }
            }

            if (!taken)
                return slot;
        }

        return -1;
    }

    private void RebuildRoster()
    {
        roster.Clear();

        // Host cannot know which of its addresses clients reached it on, so it leaves
        // ipAddress empty and each client fills in the address it already connected to.
        roster.Add(new RosterEntry(localPlayerId, localPlayerUsername, localSpawnSlot, "", netManager.LocalPort, true));

        foreach (var p in peers.Values)
        {
            roster.Add(new RosterEntry(
                p.peerId,
                p.username,
                p.assignedPlayerPosition,
                p.netPeer.Address.ToString(),
                // The port we see the peer on, i.e. its public NAT mapping - which every other
                // peer can reach too. Its self-reported listenPort is only right on a LAN.
                p.netPeer.Port,
                false));
        }
    }

    private void BroadcastRoster()
    {
        if (!isHost) return;

        RebuildRoster();
        SessionRosterMessage message = new SessionRosterMessage(roster)
        {
            lobbyName = sessionLobbyName,
            password = sessionPassword,
            secondsRunning = Time.realtimeSinceStartup - sessionStartedAt
        };
        SendMessageToAll(message, DeliveryMethod.ReliableOrdered);
        ApplyRoster();

        // Resend is periodic, so only log when the composition actually changed.
        string signature = RosterSignature();
        if (signature != lastLoggedRosterSignature)
        {
            lastLoggedRosterSignature = signature;
            Debug.Log($"[NetworkManager] Roster now {roster.Count} participants: {signature}");
        }

        lastRosterResyncTime = Time.time;
    }

    private string RosterSignature()
    {
        System.Text.StringBuilder sb = new System.Text.StringBuilder();

        foreach (var e in roster)
        {
            if (sb.Length > 0) sb.Append(", ");
            sb.Append(e.username).Append("#").Append(e.spawnSlot);
            if (e.isHost) sb.Append("(host)");
        }

        return sb.ToString();
    }

    // The roster is the single source of truth for who exists, so spawning follows it
    // directly. That is what makes joining mid-game work without a separate code path.
    private void ApplyRoster()
    {
        if (PlayerSpawner.Instance != null)
            PlayerSpawner.Instance.SyncToRoster(roster, localPlayerId);

        // Per-player state keyed to someone who left has to go, or a rejoin inherits a stale
        // estimator and is judged on measurements of a previous session.
        quality?.PruneToRoster();
    }

    private RosterEntry FindRosterEntry(string playerId)
    {
        foreach (var e in roster)
        {
            if (e.playerId == playerId)
                return e;
        }
        return null;
    }

    private RosterEntry FindRosterEntryByEndpoint(NetPeer peer)
    {
        string ip = peer.Address.ToString();
        foreach (var e in roster)
        {
            if (e.ipAddress == ip && (e.listenPort == peer.Port))
                return e;
        }
        return null;
    }
    
    private void Awake()
    {
        if (Instance != null)
        {
            Destroy(gameObject);
            return;
        }
        
        Instance = this;
        DontDestroyOnLoad(gameObject);
        
        // CRITICAL: Allow network processing when window is not focused
        Application.runInBackground = true;
        Debug.Log("[NetworkManager] Set Application.runInBackground = true");
        
        // Generate unique player ID if not set
        if (string.IsNullOrEmpty(localPlayerId))
        {
            localPlayerId = Guid.NewGuid().ToString();
        }
        
        // Initialize LiteNetLib
        relayLayer = new RelayLayer();
        netManager = new NetManager(this, relayLayer);
        if (GetComponent<OnlineLobby>() == null)
            gameObject.AddComponent<OnlineLobby>();
        if (GetComponent<Metrics>() == null)
            gameObject.AddComponent<Metrics>();

        // RTT probes travel as connectionless packets on this same socket, which is what lets
        // clients measure each other without a mesh. LiteNetLib drops them silently otherwise.
        netManager.UnconnectedMessagesEnabled = true;

        ParseCommandLineOverrides();

        quality = new HostQualityMonitor(this);

        if (config != null)
        {
            // Drives LiteNetLib's own peer drop; otherwise transport defaults apply.
            netManager.DisconnectTimeout = config.connectionTimeout;
        }
        else
        {
            Debug.LogError("[NetworkManager] No NetworkConfig assigned - using transport defaults");
        }
    }

    // -rttExtraMs <ms> on the command line beats the config asset, so four builds launched from
    // one script can each carry a different simulated distance. The Editor has no such argument
    // and falls back to the asset.
    // Numeric flags a build accepts, e.g. -rttExtraMs 400 -proactiveCheckInterval 10000.
    private static readonly string[] OverridableKeys =
    {
        "rttExtraMs", "rttProbeInterval", "rttMinSamples",
        "proactiveCheckInterval", "proactiveThresholdFactor",
        "proactiveSustainedChecks", "proactiveCooldown", "proactiveMinCostGap"
    };

    private readonly Dictionary<string, float> cliOverrides = new Dictionary<string, float>();
    private string autoHostPort;
    private string autoJoinEndpoint;
    private string cliUsername;
    private string cliPassword = "";
    private string cliLobbyName = "";

    private float Overridden(string key, float fallback)
    {
        return cliOverrides.TryGetValue(key, out float value) ? value : fallback;
    }

    private void ParseCommandLineOverrides()
    {
        string[] args = Environment.GetCommandLineArgs();

        for (int i = 0; i < args.Length - 1; i++)
        {
            string flag = args[i].StartsWith("-") ? args[i].Substring(1) : null;
            if (flag == null) continue;

            if (flag == "autohost") { autoHostPort = args[i + 1]; continue; }
            if (flag == "autojoin") { autoJoinEndpoint = args[i + 1]; continue; }
            if (flag == "username") { cliUsername = OnlineProtocol.ClipName(args[i + 1]); continue; }
            if (flag == "password") { cliPassword = args[i + 1]; continue; }   // used by -autohost and -autojoin
            if (flag == "lobbyname") { cliLobbyName = args[i + 1]; continue; } // used by -autohost

            if (Array.IndexOf(OverridableKeys, flag) < 0) continue;

            // Invariant culture: a machine with a comma decimal separator would otherwise read
            // "3.0" as 30, silently making the threshold ten times stricter.
            if (float.TryParse(args[i + 1], System.Globalization.NumberStyles.Float,
                               System.Globalization.CultureInfo.InvariantCulture, out float parsed))
                cliOverrides[flag] = parsed;
            else
                Debug.LogWarning($"[NetworkManager] Could not parse -{flag} '{args[i + 1]}'");
        }

        foreach (var kvp in cliOverrides)
            Debug.Log($"[NetworkManager] Override -{kvp.Key} = {kvp.Value}");

        ApplyUsername();
    }

    // The scene ships one username for everybody, so without this every instance on a machine
    // logs as the same name and no roster, vote or cost table can be read. Identity itself was
    // never affected - playerId is a per-instance GUID - but the logs were unusable.
    private void ApplyUsername()
    {
        if (!string.IsNullOrEmpty(cliUsername))
        {
            localPlayerUsername = cliUsername;
        }
        else
        {
            string suffix = localPlayerId.Length >= 4 ? localPlayerId.Substring(0, 4) : localPlayerId;
            localPlayerUsername = $"{localPlayerUsername}-{suffix}";
        }

        Debug.Log($"[NetworkManager] I am {localPlayerUsername} ({localPlayerId})");
    }

    // Autostart exists purely so a scripted multi-instance demo does not depend on clicking the
    // same buttons in four windows in the right order.
    private IEnumerator Start()
    {
        yield return null; // let PlayerSpawner and LanDiscovery come up

        if (!string.IsNullOrEmpty(autoHostPort) && int.TryParse(autoHostPort, out int port))
        {
            Debug.Log($"[NetworkManager] -autohost {port}{(cliPassword.Length > 0 ? " (password set)" : "")}");
            HostLobby(port, cliLobbyName, cliPassword);
            yield break;
        }

        if (string.IsNullOrEmpty(autoJoinEndpoint))
            yield break;

        string[] parts = autoJoinEndpoint.Split(':');
        if (parts.Length != 2 || !int.TryParse(parts[1], out int joinPort))
        {
            Debug.LogError($"[NetworkManager] -autojoin needs ip:port, got '{autoJoinEndpoint}'");
            yield break;
        }

        // Stagger so several instances do not all dial on the same frame.
        yield return new WaitForSeconds(1.0f + UnityEngine.Random.Range(0f, 0.5f));

        // Retry rather than give up: a scripted demo usually launches the clients before the
        // host finishes coming up, and one failed dial would otherwise need a manual relaunch.
        float deadline = Time.time + AutoJoinRetryWindow;
        int attempt = 0;

        while (Time.time < deadline)
        {
            if (state == ConnectionState.InLobby)
            {
                Debug.Log($"[NetworkManager] -autojoin connected after {attempt} attempt(s)");
                yield break;
            }

            // A wrong password will not get any better by retrying.
            if (lastJoinFailure == RefusedWrongPassword)
            {
                Debug.LogError("[NetworkManager] -autojoin refused: wrong -password");
                yield break;
            }

            if (state == ConnectionState.Disconnected)
            {
                attempt++;
                Debug.Log($"[NetworkManager] -autojoin attempt {attempt} -> {parts[0]}:{joinPort}");
                JoinLobby(parts[0], joinPort, cliPassword);
            }

            yield return new WaitForSeconds(1f);
        }

        Debug.LogError($"[NetworkManager] -autojoin gave up after {attempt} attempt(s) - is the host running on {parts[0]}:{joinPort}?");
    }

    private const float AutoJoinRetryWindow = 60f;

    // Join failure reasons the UI shows as-is.
    public const string RefusedWrongPassword = "Wrong password";
    public const string RefusedFull = "Lobby is full";
    public const string RefusedIdTaken = "Already in this lobby";
    public const string RefusedVersion = "Different game version";
    public const string Unreachable = "Could not reach host";

    private float lastHeartbeatSendTime = 0f;
    private float lastRosterResyncTime = 0f;
    private float connectAttemptDeadline = 0f;
    private string lastLoggedRosterSignature = "";
    private float HostTimeout => config != null ? config.hostTimeout / 1000f : 5f;
    private float HeartbeatInterval => config != null ? config.heartbeatInterval / 1000f : 0.2f;
    private float RosterResyncInterval => config != null ? config.fullStateInterval / 1000f : 0.5f;

    private void Update()
    {
        // Recompiling during play mode wipes non-serialized fields like this one while Update
        // keeps running, so never assume it survived.
        if (netManager == null)
            return;

        netManager.PollEvents();

        // Give up on a dial that never landed, so the UI returns to the browser instead of
        // sitting in ConnectingToLobby forever.
        if (state == ConnectionState.ConnectingToLobby && Time.time > connectAttemptDeadline)
        {
            Debug.LogError("Connection attempt timed out - wrong address or port, or the host is gone");
            FailJoin(Unreachable);
            return;
        }

        // Reliable, and only on change: kills are rare, and every client keeps the last table.
        if (isHost && Scores.TakeDirty() && peers.Count > 0)
            SendMessageToAll(Scores.ToMessage(), DeliveryMethod.ReliableOrdered);

        // Heartbeat Logic
        if (state != ConnectionState.Disconnected)
        {
            // Only heartbeat sender - a second tick-driven one used to run in parallel.
            if (Time.time - lastHeartbeatSendTime > HeartbeatInterval)
            {
                SendHeartbeat();
                lastHeartbeatSendTime = Time.time;
            }

            // Periodic roster resync, so a peer that somehow diverged heals itself.
            if (isHost && peers.Count > 0 && Time.time - lastRosterResyncTime > RosterResyncInterval)
                BroadcastRoster();

            // RTT probing, plus the periodic "is the host still the right one" check.
            quality.Tick();

            if (quality.TryConsumeProposal(out string challengerId))
                BeginProactiveElection(challengerId);
            
            // 2. Check for Host Failure (Clients only)
            if (!isHost)
            {
                CheckHostTimeout();
            }
        }
    }
    
    private void SendHeartbeat()
    {
        byte[] data = MessageSerializer.Serialize(new Heartbeat());

        // Transport-level list, so unidentified mesh connections are covered too.
        foreach (var peer in netManager.ConnectedPeerList)
            ((NetPeer)peer).Send(data, DeliveryMethod.Unreliable);
    }
    
    // Only the host's silence means anything - a quiet mesh peer used to trigger a
    // false host failure and a spurious election.
    private void CheckHostTimeout()
    {
        if (string.IsNullOrEmpty(currentHostId)) return;

        if (!peers.TryGetValue(currentHostId, out PeerInfo host)) return;

        if (state == ConnectionState.HostMigration)
        {
            // The host had only stalled (a dragged window, a long pause) and is talking again.
            // Go back to it, or the session splits around a host that never left.
            if (host.lastHeartbeatReceiveTime > migrationBeganAt)
                ResumeWithCurrentHost();
            return;
        }

        if (Time.time - host.lastHeartbeatReceiveTime > HostTimeout)
        {
            Debug.LogError($"[NetworkManager] HOST TIMEOUT: last heard {Time.time - host.lastHeartbeatReceiveTime:F1}s ago");

            BeginHostMigration(localPlayerId, Time.time - host.lastHeartbeatReceiveTime);
        }
    }
    
    // Election state. Votes are kept per voter, so a repeated or late yes counts once.
    private readonly HashSet<string> votesForUs = new HashSet<string>();
    private bool isCandidate = false;
    private Coroutine migrationRoutine;
    private float migrationBeganAt;

    // Set while an election is replacing a host that is still alive. It changes who counts as
    // a participant: a dead host is gone, a challenged one is still a voter.
    private bool proactiveElectionActive;
    private Coroutine proactiveRoutine;

    // The one claimant we agreed may demote our host. A live host stands down for nobody else.
    private string grantedProactiveVoteTo;

    private readonly List<string> electionPool = new List<string>();
    private readonly List<string> electionVoters = new List<string>();

    private const int MaxElectionRounds = 5;

    // When we won an election, and how long another winner of the same one may still turn up.
    private float claimedHostAt = float.NegativeInfinity;
    private const float RivalClaimWindow = 10f;

    // How long round 1 waits for survivors that are still connecting. A lost packet costs a
    // 500 ms retry, and whoever votes alone elects itself.
    private const float MeshTimeout = 3f;

    private void BeginHostMigration(string reporterId, float hostSilentFor)
    {
        if (state == ConnectionState.HostMigration)
            return;

        Debug.Log($"[HostMigration] Host failure detected by {reporterId}, dead host: {currentHostId}");

        // A real failure supersedes a proactive vote in flight. The mesh links already dialled
        // are kept - DialSurvivors would only have to open them again.
        if (proactiveRoutine != null)
        {
            StopCoroutine(proactiveRoutine);
            proactiveRoutine = null;
        }

        proactiveElectionActive = false;

        state = ConnectionState.HostMigration;
        migrationBeganAt = Time.time;
        Metrics.HostLost(hostSilentFor);
        votesForUs.Clear();
        isCandidate = false;

        if (migrationRoutine != null)
            StopCoroutine(migrationRoutine);

        migrationRoutine = StartCoroutine(RunMigration());
    }

    // Retries, because a single round can produce no host at all: the best candidate may be
    // unreachable, or votes may not arrive. Without this the session hangs in HostMigration.
    private System.Collections.IEnumerator RunMigration()
    {
        for (int round = 1; round <= MaxElectionRounds; round++)
        {
            DialSurvivors();

            float meshDeadline = Time.time + MeshTimeout;

            // Random so candidates do not all broadcast on the same frame.
            yield return new WaitForSeconds(UnityEngine.Random.Range(0.5f, 1.0f));

            // Only once: somebody who died together with the host never answers.
            while (round == 1 && Time.time < meshDeadline && CountReachableParticipants() < CountSurvivors())
                yield return null;

            if (state != ConnectionState.HostMigration)
                yield break;

            StartElection(round);

            yield return new WaitForSeconds(1.5f);

            if (state != ConnectionState.HostMigration)
                yield break;

            Debug.LogWarning($"[HostMigration] Round {round} produced no host, retrying");
            votesForUs.Clear();
            isCandidate = false;
        }

        Debug.LogError("[HostMigration] Election failed - no host could be established");
        LeaveLobby();
    }

    private void DialSurvivors()
    {
        foreach (var entry in roster)
        {
            if (entry.playerId == localPlayerId) continue;

            // Skip a dead host. A challenged live one is still a participant and a voter, and
            // we already hold a link to it, so ContainsKey below skips it anyway.
            if (!proactiveElectionActive && entry.playerId == currentHostId) continue;

            if (peers.ContainsKey(entry.playerId)) continue;

            Debug.Log($"[HostMigration] Connecting to peer {entry.ipAddress}:{entry.listenPort}");
            netManager.Connect(entry.ipAddress, entry.listenPort, OnlineProtocol.GameKey);
        }
    }

    // Candidacy and quorum are judged over peers we actually reached. A roster entry we never
    // connected to cannot host us, and counting it would put a majority permanently out of
    // reach - which is how the old version could deadlock.
    private int CountReachableParticipants()
    {
        BuildReachable(electionVoters);
        return electionVoters.Count;
    }

    // Everyone in the roster except the dead host, connected or not.
    private int CountSurvivors()
    {
        int count = 1; // ourselves

        foreach (var entry in roster)
        {
            if (entry.playerId != localPlayerId && entry.playerId != currentHostId) count++;
        }

        return count;
    }

    // Everyone we can actually hear from. Serves as both the candidate pool and the electorate,
    // which is what keeps quorum reachable when part of the roster is unreachable.
    private void BuildReachable(List<string> into)
    {
        into.Clear();
        into.Add(localPlayerId);

        foreach (var entry in roster)
        {
            if (entry.playerId == localPlayerId) continue;
            if (!proactiveElectionActive && entry.playerId == currentHostId) continue;
            if (!peers.ContainsKey(entry.playerId)) continue;

            into.Add(entry.playerId);
        }
    }

    private static string LowestId(List<string> ids)
    {
        string lowest = null;

        foreach (string id in ids)
        {
            if (lowest == null || string.CompareOrdinal(id, lowest) < 0)
                lowest = id;
        }

        return lowest;
    }

    /// <summary>
    /// Who should stand. The aggregate argmin when RTT data exists, so exactly one peer
    /// campaigns and a majority is actually attainable; lowest ordinal id when it does not,
    /// which is the original behaviour and the reason a fresh session still elects normally.
    /// Costs are measured separately by each peer, so near-equal ones can give everybody a
    /// different answer and nobody stands. From round 2 the id decides: it cannot tie.
    /// </summary>
    private string ChooseCandidate(int round)
    {
        BuildReachable(electionVoters);

        electionPool.Clear();
        foreach (string id in electionVoters)
        {
            // A live host being challenged cannot stand to replace itself.
            if (proactiveElectionActive && id == currentHostId) continue;
            electionPool.Add(id);
        }

        if (round > 1 && !proactiveElectionActive)
            return LowestId(electionPool);

        return quality.PickByAggregateCost(electionPool, electionVoters, 1) ?? LowestId(electionPool);
    }

    private void StartElection(int round)
    {
        string candidate = ChooseCandidate(round);
        bool amIBestCandidate = candidate == localPlayerId;

        Debug.Log($"[HostMigration] Round {round}: reachable={CountReachableParticipants()}, candidate={candidate}, me={amIBestCandidate}, proactive={proactiveElectionActive}");

        if (!amIBestCandidate)
            return;

        isCandidate = true;
        votesForUs.Clear();
        votesForUs.Add(localPlayerId); // a candidate votes for itself

        HostElectionRequest req = new HostElectionRequest(localPlayerId, round, proactiveElectionActive);
        SendMessageToAll(req, DeliveryMethod.ReliableOrdered);

        CheckElectionVictory();
    }

    private void HandleHostElectionRequest(HostElectionRequest request, NetPeer peer)
    {
        // A host that is being replaced as dead has no say; it learns the result when the
        // winner closes its link.
        if (isHost && !request.proactive)
            return;

        bool accepted;

        if (request.proactive)
        {
            // Re-derive the verdict independently rather than trusting the claim. Agreeing here
            // is also the permission a live host needs before it will step down for this peer.
            accepted = quality.ValidateProactive(request.candidateId);

            // Overwrite either way. A stale yes left over from an earlier failed round must not
            // authorise a later claim we have since voted against.
            grantedProactiveVoteTo = accepted ? request.candidateId : null;
        }
        else
        {
            accepted = request.candidateId == PreferredHost(request.round);
        }

        Debug.Log($"[HostMigration] Vote for {request.candidateId}: {(accepted ? "yes" : "no")} (round={request.round}, proactive={request.proactive})");

        HostElectionResponse response = new HostElectionResponse(localPlayerId, request.candidateId, accepted);
        SendMessage(response, peer, DeliveryMethod.ReliableOrdered);
    }

    /// <summary>
    /// Round 1 is the rule as specified: vote for whoever WE have the best ping to. If that
    /// produces no host, round 2 onwards goes by lowest id, as in <see cref="ChooseCandidate"/>.
    /// With no RTT data at all, round 1 does the same.
    /// </summary>
    private string PreferredHost(int round)
    {
        BuildReachable(electionVoters);

        if (round > 1)
            return LowestId(electionVoters); // ourselves included: then we are standing too

        electionPool.Clear();
        foreach (string id in electionVoters)
        {
            // Never rank ourselves: our cost to ourselves is zero, so including it would make
            // every peer prefer itself and no candidate could ever collect a vote.
            if (id == localPlayerId) continue;
            if (proactiveElectionActive && id == currentHostId) continue;
            electionPool.Add(id);
        }

        return quality.PickByLocalCost(electionPool) ?? LowestId(electionPool);
    }

    private void HandleHostElectionResponse(HostElectionResponse response)
    {
        // Ignore votes when not campaigning, otherwise stale replies leak into a later round.
        if (!isCandidate || !response.accepted || response.candidateId != localPlayerId)
            return;

        votesForUs.Add(response.voterId);
        CheckElectionVictory();
    }

    private void CheckElectionVictory()
    {
        // A live host steps down only for a claimant it voted for itself (HandleHostClaim).
        // Claiming on a majority without its yes would leave two hosts.
        if (proactiveElectionActive && !votesForUs.Contains(currentHostId))
            return;

        int totalVoters = CountReachableParticipants();

        if (votesForUs.Count > totalVoters / 2)
        {
            Debug.Log($"[HostMigration] Election won with {votesForUs.Count}/{totalVoters} votes");
            ClaimHostRole();
        }
    }
    
    private void ClaimHostRole()
    {
        bool proactive = proactiveElectionActive;

        Debug.Log($"[HostMigration] CLAIMING HOST ROLE (proactive={proactive})...");

        string previousHostId = currentHostId;

        isCandidate = false;
        StopMigrationRoutine();
        StopProactiveRoutine();

        proactiveElectionActive = false;
        grantedProactiveVoteTo = null;

        isHost = true;
        claimedHostAt = Time.time;
        currentHostId = localPlayerId;
        state = ConnectionState.InLobby;

        // A failed host is gone and must leave the roster. A host that merely stepped down is
        // still connected and becomes an ordinary client, so it stays. The link is closed too:
        // a host that had only stalled would otherwise go on hosting a session nobody is in.
        if (!proactive && !string.IsNullOrEmpty(previousHostId))
            DisconnectAndForget(previousHostId);

        foreach (var p in peers.Values)
            p.isHost = false;

        RefreshPeerIdentitiesFromRoster();

        HostClaimMessage claimMsg = new HostClaimMessage(localPlayerId, proactive);
        SendMessageToAll(claimMsg, DeliveryMethod.ReliableOrdered);

        BroadcastRoster();
        Scores.MarkDirty(); // our copy is now the authoritative one
        quality.NoteMigration();

        Metrics.HostReplaced(becameHost: true);

        Debug.Log("[HostMigration] Host claim broadcast. I am now the host.");
    }

    // A client records the host as "Host"/slot 0 when it joins, which is harmless until that
    // host steps down and we have to publish a roster describing it.
    private void RefreshPeerIdentitiesFromRoster()
    {
        foreach (var p in peers.Values)
        {
            RosterEntry entry = FindRosterEntry(p.peerId);

            if (entry == null) continue;

            p.username = entry.username;
            p.assignedPlayerPosition = entry.spawnSlot;
        }
    }
    
    private void HandleHostClaim(HostClaimMessage message, NetPeer sender)
    {
        if (message.newHostId == localPlayerId)
            return;

        bool steppedDown = isHost;
        if (isHost)
        {
            // Stepping down while alive is only ever allowed for a claimant we voted for.
            // Without that interlock any peer could demote the host by announcing itself.
            bool grantedByUs = message.proactive && grantedProactiveVoteTo == message.newHostId;

            // Two peers can win the same election. Ordinal comparison gives every peer the same
            // verdict, so the lower id wins and the session cannot split in two. Only right after
            // our own claim: later, a low id is no reason to hand over the session.
            bool lostTie = Time.time - claimedHostAt < RivalClaimWindow
                && string.CompareOrdinal(message.newHostId, localPlayerId) < 0;

            if (!grantedByUs && !lostTie)
            {
                Debug.Log($"[HostMigration] Ignoring claim from {message.newHostId} - we are the host");
                return;
            }

            Debug.LogWarning($"[HostMigration] Standing down for {message.newHostId} (proactive={message.proactive})");
            isHost = false;
        }

        Debug.Log($"[HostMigration] Received host claim from {message.newHostId}");
        AcceptNewHost(message.newHostId, sender, steppedDown);
    }

    // Also reached from a new host's answer to our identity, which is all a survivor gets when
    // its link to the winner came up after the claim had been sent.
    private void AcceptNewHost(string newHostId, NetPeer link, bool steppedDown)
    {
        isCandidate = false;
        StopMigrationRoutine();
        StopProactiveRoutine();

        proactiveElectionActive = false;
        grantedProactiveVoteTo = null;

        // Drop the previous host, alive or not, then promote the new one.
        if (!string.IsNullOrEmpty(currentHostId) && currentHostId != newHostId)
            DisconnectAndForget(currentHostId);

        RosterEntry entry = FindRosterEntry(newHostId);
        int slot = entry != null ? entry.spawnSlot : 0;
        string username = entry != null ? entry.username : "NewHost";

        PeerInfo newHostInfo = RegisterPeer(newHostId, username, slot, link);
        newHostInfo.isHost = true;
        newHostInfo.lastHeartbeatReceiveTime = Time.time;

        currentHostId = newHostId;
        state = ConnectionState.InLobby;

        // Our former clients close their own links to us when the claim reaches them. Closing
        // them here as well raced the claim and sent them into a failure election.
        DropMeshPeers(closeNow: !steppedDown);
        quality.NoteMigration();

        Metrics.HostReplaced(becameHost: false);

        Debug.Log($"[HostMigration] Accepted {newHostId} as host. Resuming.");
    }

    // The host was heard from again before anyone replaced it.
    private void ResumeWithCurrentHost()
    {
        Debug.LogWarning($"[HostMigration] Host {currentHostId} is back - cancelling the election");

        StopMigrationRoutine();
        isCandidate = false;
        votesForUs.Clear();
        state = ConnectionState.InLobby;

        DropMeshPeers(); // currentHostId is unchanged, so only the links dialled for the vote go
        Metrics.HostBack();
    }

    // UnregisterPeer only clears bookkeeping; a live link has to be closed as well.
    private void DisconnectAndForget(string playerId)
    {
        if (peers.TryGetValue(playerId, out PeerInfo info) && info.netPeer != null)
            info.netPeer.Disconnect();

        UnregisterPeer(playerId);
    }

    // Closes a link nobody has claimed by then: a stranger that never sent a join request, or
    // a former client of ours that never heard the new host's claim. Closing it sends that
    // client looking for the new host itself.
    private IEnumerator CloseIfUnused(NetPeer link, float after)
    {
        yield return new WaitForSeconds(after);

        if (link.ConnectionState == LiteNetLib.ConnectionState.Connected && FindPeer(link) == null)
            link.Disconnect();
    }

    // Migration dials everyone into a mesh; once a host exists we go back to a star, so a
    // later migration starts from a clean slate instead of a half-connected graph.
    private void DropMeshPeers(bool closeNow = true)
    {
        meshPeersToDrop.Clear();

        foreach (var kvp in peers)
        {
            if (kvp.Key != currentHostId)
                meshPeersToDrop.Add(kvp.Key);
        }

        foreach (string playerId in meshPeersToDrop)
        {
            if (closeNow)
            {
                DisconnectAndForget(playerId);
                continue;
            }

            NetPeer link = peers[playerId].netPeer;
            UnregisterPeer(playerId);
            if (link != null)
                StartCoroutine(CloseIfUnused(link, ConnectTimeoutSeconds));
        }
    }

    private void StopMigrationRoutine()
    {
        if (migrationRoutine == null)
            return;

        StopCoroutine(migrationRoutine);
        migrationRoutine = null;
    }

    private void StopProactiveRoutine()
    {
        if (proactiveRoutine == null)
            return;

        StopCoroutine(proactiveRoutine);
        proactiveRoutine = null;
    }

//proactive migration - the host is alive, just badly placed

    // Unlike failure migration this must not freeze the simulation and must not touch the
    // roster. If the vote does not carry, nothing whatsoever changed.
    private void BeginProactiveElection(string challengerId)
    {
        if (challengerId != localPlayerId) return;
        if (state != ConnectionState.InLobby) return;
        if (proactiveElectionActive || migrationRoutine != null) return;

        Debug.Log($"[Proactive] Host {currentHostId} is far worse placed than us - standing for election");

        proactiveElectionActive = true;
        votesForUs.Clear();
        isCandidate = false;

        proactiveRoutine = StartCoroutine(RunProactiveElection());
    }

    private IEnumerator RunProactiveElection()
    {
        // The star is intact, so the other clients have no link to us. Dial them for the vote;
        // AbortProactiveElection tears the mesh back down if it fails.
        DialSurvivors();

        yield return new WaitForSeconds(1.0f);

        if (!proactiveElectionActive)
            yield break;

        StartElection(1);

        yield return new WaitForSeconds(1.5f);

        if (!proactiveElectionActive)
            yield break;

        // A split proactive vote is a safe no-op: no retry and no runoff, because the session
        // already has a working host. The cooldown then keeps a stable disagreement - the
        // classic "my neighbour has better ping to me" split - from re-proposing every check.
        Debug.Log("[Proactive] No majority, keeping the current host");
        AbortProactiveElection();
    }

    private void AbortProactiveElection()
    {
        StopProactiveRoutine();

        proactiveElectionActive = false;
        isCandidate = false;
        votesForUs.Clear();
        grantedProactiveVoteTo = null;

        // currentHostId never changed, so this drops exactly the links dialled for the vote
        // and leaves the star as it was.
        DropMeshPeers();
        quality.NoteMigration();
    }

    
    private void OnDestroy()
    {
        netManager?.Stop();
    }
    
//api

    /// <summary>Host with a lobby name (empty = "{username}'s game") and a password (empty = open).</summary>
    public bool HostLobby(int port, string lobbyName, string password)
    {
        if (state != ConnectionState.Disconnected)
        {
            Debug.LogWarning("Cannot host lobby - already connected");
            return false;
        }

        // Online mode keeps the socket open while idle; hosting needs it on the requested port.
        if (netManager.IsRunning)
            StopSocket();

        bool success = netManager.Start(port);

        if (success)
        {
            lobbyName = OnlineProtocol.ClipName(lobbyName);
            sessionLobbyName = lobbyName.Length > 0 ? lobbyName : OnlineProtocol.ClipName($"{localPlayerUsername}'s game");
            sessionPassword = password ?? "";
            sessionStartedAt = Time.realtimeSinceStartup;
            Scores.Clear();
            if (ZombieSpawner.Instance != null)
                ZombieSpawner.Instance.ResetWorld();

            isHost = true;
            claimedHostAt = float.NegativeInfinity;
            localSpawnSlot = 0;
            currentHostId = localPlayerId;
            state = ConnectionState.InLobby;
            RebuildRoster();
            ApplyRoster();
            Debug.Log($"Hosting lobby '{sessionLobbyName}' on port {port}{(HasPassword ? " (password)" : "")}");
        }
        else
        {
            Debug.LogError($"Failed to start host on port {port} - already in use?");
        }
        
        return success;
    }
    
    /// <summary>
    /// Dial a host. Any failure - refused, unreachable, timed out - ends in Disconnected and is
    /// reported through GameSession.JoinFailed.
    /// </summary>
    public bool JoinLobby(string hostAddress, int hostPort, string password)
    {
        // A dial that never completed leaves us in ConnectingToLobby. Abandon it rather than
        // refusing forever - otherwise one failed attempt makes the client unable to retry.
        if (state == ConnectionState.ConnectingToLobby)
        {
            Debug.LogWarning("Abandoning the previous connection attempt");
            AbortConnectionAttempt();
        }

        if (state != ConnectionState.Disconnected)
        {
            Debug.LogWarning($"Cannot join lobby - state is {state}");
            GameSession.RaiseJoinFailed("Already in a game");
            return false;
        }

        lastJoinFailure = null;
        joinPassword = password ?? "";

        // Reuse an already-open socket: in online mode it is registered with the rendezvous
        // server and its NAT mapping is exactly what the host was told to punch towards.
        // Start() on a running socket would bind a NEW port and throw that mapping away.
        EnsureSocketRunning();

        NetPeer peer = null;
        try
        {
            peer = netManager.Connect(hostAddress, hostPort, OnlineProtocol.GameKey);
        }
        catch (Exception e)
        {
            Debug.LogError($"Cannot dial {hostAddress}:{hostPort}: {e.Message}"); // unresolvable name
        }

        if (peer != null)
        {
            connectingPeer = peer;
            state = ConnectionState.ConnectingToLobby;
            connectAttemptDeadline = Time.time + ConnectTimeoutSeconds;
            Debug.Log($"Connecting to {hostAddress}:{hostPort}");
            return true;
        }

        Debug.LogError($"Failed to start a connection to {hostAddress}:{hostPort}");
        FailJoin(Unreachable);
        return false;
    }

    /// <summary>Open the game socket on an ephemeral port if it is not open yet.</summary>
    public void EnsureSocketRunning()
    {
        if (!netManager.IsRunning)
            netManager.Start();
    }

    private void StopSocket()
    {
        if (OnlineLobby.Instance != null)
            OnlineLobby.Instance.OnSocketStopping();

        netManager.Stop();
        relayLayer?.Reset(); // new socket => new NAT mappings => every learned path is stale
    }

    private float ConnectTimeoutSeconds => config != null ? config.connectionTimeout / 1000f : 5f;

    private void AbortConnectionAttempt()
    {
        StopSocket();
        quality.ResetAll();
        peers.Clear();
        playerIdByNetPeer.Clear();
        roster.Clear();
        ApplyRoster();
        state = ConnectionState.Disconnected;
        currentHostId = null;
        localSpawnSlot = -1;
        ClearSession();
    }

    // Back to Disconnected, then tell the UI why. Runs on the main thread (Update or PollEvents).
    private void FailJoin(string reason)
    {
        Debug.LogWarning($"[NetworkManager] Join failed: {reason}");
        lastJoinFailure = reason;
        AbortConnectionAttempt();
        GameSession.RaiseJoinFailed(reason);
    }

    private void ClearSession()
    {
        sessionLobbyName = "";
        sessionPassword = "";
        joinPassword = "";
        connectingPeer = null;
        Scores.Clear();
    }
    
    /// <summary>
    /// Leave current lobby
    /// </summary>
    public void LeaveLobby()
    {
        if (isHost)
        {
            // Host disconnects all clients
            netManager.DisconnectAll();
        }
        
        StopMigrationRoutine();
        StopProactiveRoutine();
        proactiveElectionActive = false;
        grantedProactiveVoteTo = null;
        isCandidate = false;
        votesForUs.Clear();

        StopSocket();
        quality.ResetAll();

        peers.Clear();
        playerIdByNetPeer.Clear();
        roster.Clear();
        ApplyRoster(); // empty roster despawns everyone, including our own player
        state = ConnectionState.Disconnected;
        isHost = false;
        currentHostId = null;
        localSpawnSlot = -1;
        ClearSession();

        // Mirrored or simulated, the zombies belong to the session we just left.
        if (ZombieSpawner.Instance != null)
            ZombieSpawner.Instance.ResetWorld();

        Debug.Log("Left lobby");
    }
    
    /// <summary>
    /// Send a message to a specific peer
    /// </summary>
    public void SendMessage(INetworkMessage message, NetPeer peer, DeliveryMethod deliveryMethod)
    {
        byte[] data = MessageSerializer.Serialize(message);
        peer.Send(data, deliveryMethod);
    }
    
    /// <summary>
    /// Send a message to all connected peers
    /// </summary>
    public void SendMessageToAll(INetworkMessage message, DeliveryMethod deliveryMethod)
    {
        byte[] data = MessageSerializer.Serialize(message);

        foreach (var peerInfo in peers.Values)
        {
            peerInfo.netPeer.Send(data, deliveryMethod);
        }
    }

    /// <summary>
    /// Connectionless send. RTT probing uses it to reach peers we hold no connection to, which
    /// in a star is every client except from the host's point of view.
    /// </summary>
    public void SendUnconnected(NetDataWriter writer, string address, int port)
    {
        netManager?.SendUnconnectedMessage(writer, address, port);
    }

    public void SendUnconnected(NetDataWriter writer, System.Net.IPEndPoint endPoint)
    {
        netManager?.SendUnconnectedMessage(writer, endPoint);
    }
    
 //event handlers default
    
    public void OnPeerConnected(NetPeer peer)
    {
        Debug.Log($"Peer connected: {peer.Address}:{peer.Port}");

        if (isHost)
        {
            // Identity, password and capacity are settled in HandleJoinLobbyRequest, the first
            // point at which we know who this connection belongs to. A link that never gets
            // that far is closed rather than kept on heartbeats for good.
            StartCoroutine(CloseIfUnused(peer, ConnectTimeoutSeconds));
            return;
        }

        if (state == ConnectionState.HostMigration || proactiveElectionActive)
        {
            // Resolve the real playerId from the roster endpoint. The old code invented
            // "peer_<id>" placeholders here, which never matched a spawned player and so
            // left ghosts behind that DespawnPlayer could not find.
            RosterEntry entry = FindRosterEntryByEndpoint(peer);

            if (entry != null)
            {
                RegisterPeer(entry.playerId, entry.username, entry.spawnSlot, peer);
                Debug.Log($"[HostMigration] Mesh peer resolved to {entry.playerId} ({entry.username})");
            }

        }

        // Identify ourselves on every link, matched by endpoint or not. Inferring identity from
        // an address is fragile, and a mesh peer that never registers gets dialled again every
        // retry round - which is the reconnect spam. Inside a session it carries the session
        // password: the peer may already have won and will then treat this as a join, and a
        // former host never typed a join password at all.
        string password = state == ConnectionState.ConnectingToLobby ? joinPassword : sessionPassword;
        JoinLobbyRequest request = new JoinLobbyRequest(localPlayerId, localPlayerUsername, netManager.LocalPort, password);
        SendMessage(request, peer, DeliveryMethod.ReliableOrdered);
    }
    
    public void OnPeerDisconnected(NetPeer peer, DisconnectInfo disconnectInfo)
    {
        Debug.Log($"Peer disconnected: {peer.Address}:{peer.Port}, reason: {disconnectInfo.Reason}");

        // Our dial ended before the host accepted us. A refusing host names the reason in the
        // disconnect itself; anything else (timeout, rejected, no answer) is "unreachable".
        if (state == ConnectionState.ConnectingToLobby && peer == connectingPeer)
        {
            string reason = Unreachable;
            if (disconnectInfo.AdditionalData != null
                && disconnectInfo.AdditionalData.TryGetString(out string sent)
                && !string.IsNullOrEmpty(sent))
                reason = sent;

            FailJoin(reason);
            return;
        }

        PeerInfo peerInfo = FindPeer(peer);

        if (peerInfo != null)
        {
            string disconnectedPlayerId = peerInfo.peerId;
            bool wasHost = peerInfo.isHost;

            UnregisterPeer(disconnectedPlayerId);

            if (isHost)
            {
                // The host owns membership, so a lost connection really is a departure.
                roster.RemoveAll(e => e.playerId == disconnectedPlayerId);
                ApplyRoster();

                PlayerDisconnectedMessage msg = new PlayerDisconnectedMessage(disconnectedPlayerId);
                SendMessageToAll(msg, DeliveryMethod.ReliableOrdered);

                // Rebroadcast so everyone sees the freed spawn slot.
                BroadcastRoster();
                Debug.Log($"[NetworkManager] Broadcasted disconnect for player {disconnectedPlayerId}");
            }
            else if (wasHost)
            {
                Debug.LogWarning("[NetworkManager] Host disconnected! Triggering immediate migration.");

                roster.RemoveAll(e => e.playerId == disconnectedPlayerId);
                ApplyRoster();

                BeginHostMigration(localPlayerId, Time.time - peerInfo.lastHeartbeatReceiveTime);
            }
            else
            {
                // A mesh link closing is not a departure - it is exactly what DropMeshPeers
                // does after a migration. Only the host decides who is still in the session,
                // so leave the roster alone and wait to be told.
                Debug.Log($"[NetworkManager] Peer link closed: {disconnectedPlayerId} (membership unchanged)");
            }
        }

        // Lost the host outright and not migrating - back to the menu, ready to host or join.
        if (!isHost && peers.Count == 0 && state == ConnectionState.InLobby)
            LeaveLobby();
    }
    
    public void OnNetworkReceive(NetPeer peer, NetPacketReader reader, byte channelNumber, DeliveryMethod deliveryMethod)
    {
        // Leaving from inside a network callback does not stop the rest of that PollEvents batch;
        // a late roster or zombie state would respawn the session we just left.
        if (state == ConnectionState.Disconnected)
            return;

        INetworkMessage message = null;

        try
        {
            message = MessageSerializer.Deserialize(reader.GetRemainingBytes());
        }
        catch (Exception e)
        {
            // Must not escape: it would end this PollEvents batch and lose everybody else's messages.
            Debug.LogWarning($"[NetworkManager] Broken message from {peer}: {e.Message}");
        }

        if (message == null)
        {
            if (isHost)
                peer.Disconnect();
            return;
        }

        if (!MaySend(peer, message))
        {
            // Not for strangers: a flood of them must not turn into a flood of log lines.
            if (PlayerIdOf(peer) is string id)
                Debug.LogWarning($"[NetworkManager] Ignoring {message.GetMessageType()} from {id}");
            return;
        }

        // Only place OnMessageReceived is raised - firing it twice double-processed everything.
        HandleMessage(message, peer);
        OnMessageReceived?.Invoke(message, peer);
    }
    
    public void OnNetworkError(System.Net.IPEndPoint endPoint, System.Net.Sockets.SocketError socketError)
    {
        Debug.LogError($"Network error: {socketError} at {endPoint}");
    }
    
    public void OnNetworkReceiveUnconnected(System.Net.IPEndPoint remoteEndPoint, NetPacketReader reader, UnconnectedMessageType messageType)
    {
        // RTT probes arrive here rather than through HandleMessage: LiteNetLib routes an
        // unconnected packet before any peer lookup, which is exactly why one code path can
        // reach the connected host and unconnected clients alike.
        if (OnlineLobby.Instance != null && OnlineLobby.Instance.HandleUnconnected(remoteEndPoint, reader))
            return;

        quality?.HandleUnconnected(remoteEndPoint, reader);
    }
    
    // Required by INetEventListener. LiteNetLib's own latency estimate is not used: host
    // election ranks on HostQualityMonitor's Jacobson/Karels measurements instead.
    public void OnNetworkLatencyUpdate(NetPeer peer, int latency) { }
    
    private bool IsKnownRosterEndpoint(System.Net.IPEndPoint endPoint)
    {
        string ip = endPoint.Address.ToString();

        foreach (var e in roster)
        {
            if (e.playerId != localPlayerId && e.ipAddress == ip && e.listenPort == endPoint.Port)
                return true;
        }

        return false;
    }

    public void OnConnectionRequest(ConnectionRequest request)
    {
        if (!request.Data.TryGetString(out string key) || key != OnlineProtocol.GameKey)
        {
            NetDataWriter why = new NetDataWriter();
            why.Put(RefusedVersion); // so a friend with an old build knows what to do
            request.RejectForce(why);
            return;
        }

        // 1. Host accepts everyone who has the game; the password comes with the join request
        if (isHost)
        {
            request.Accept();
        }
        // 2. Host Migration: Accept peers trying to form a mesh
        else if (state == ConnectionState.HostMigration || proactiveElectionActive)
        {
            Debug.Log($"[HostMigration] Accepting P2P connection from {request.RemoteEndPoint}");
            request.Accept();
        }
        // 3. A peer already in the session dialling us directly - a challenger building the
        // mesh it needs to run a proactive vote while the star is still up.
        else if (IsKnownRosterEndpoint(request.RemoteEndPoint))
        {
            Debug.Log($"[NetworkManager] Accepting roster peer {request.RemoteEndPoint}");
            request.Accept();
        }
        else
        {
            Debug.Log($"[NetworkManager] Rejecting connection from {request.RemoteEndPoint}. isHost={isHost}, State={state}");
            request.Reject();
        }
    }
    
//message handling    

    /// <summary>
    /// Anyone can connect, so a connection alone proves nothing. Strangers may only ask to join,
    /// players speak only for themselves, and only the host describes the world.
    /// </summary>
    private bool MaySend(NetPeer peer, INetworkMessage message)
    {
        // Checks the password itself.
        if (message.GetMessageType() == MessageType.JoinLobbyRequest)
            return true;

        string sender = PlayerIdOf(peer);

        // The host we are dialling, until its answer tells us who it is.
        if (sender == null)
            return peer == connectingPeer;

        switch (message.GetMessageType())
        {
            case MessageType.StateUpdate:
            case MessageType.ZombieState:
            case MessageType.ShootEvent:
            case MessageType.ScoreTable:
            case MessageType.SessionRoster:
            case MessageType.PlayerDisconnected:
                return !isHost && sender == currentHostId;

            case MessageType.InputCommand:
                return ((InputCommandMessage)message).inputCommand.playerId == sender;

            case MessageType.HostElectionRequest:
                return ((HostElectionRequest)message).candidateId == sender;

            case MessageType.HostElectionResponse:
                return ((HostElectionResponse)message).voterId == sender;

            case MessageType.HostClaim:
                return ((HostClaimMessage)message).newHostId == sender;

            default:
                return true;
        }
    }

    private void HandleMessage(INetworkMessage message, NetPeer peer)
    {
        // Do not raise OnMessageReceived here - OnNetworkReceive does it after this returns.
        switch (message.GetMessageType())
        {
            case MessageType.JoinLobbyRequest:
                HandleJoinLobbyRequest((JoinLobbyRequest)message, peer);
                break;
                
            case MessageType.JoinLobbyResponse:
                HandleJoinLobbyResponse((JoinLobbyResponse)message, peer);
                break;
                
            case MessageType.PlayerDisconnected:
                HandlePlayerDisconnected((PlayerDisconnectedMessage)message);
                break;
                
            case MessageType.Heartbeat:
                HandleHeartbeat(peer);
                break;
                
            case MessageType.SessionRoster:
                HandleSessionRoster((SessionRosterMessage)message, peer);
                break;
                
            case MessageType.HostElectionRequest:
                HandleHostElectionRequest((HostElectionRequest)message, peer);
                break;
                
            case MessageType.HostElectionResponse:
                HandleHostElectionResponse((HostElectionResponse)message);
                break;
                
            case MessageType.HostClaim:
                HandleHostClaim((HostClaimMessage)message, peer);
                break;

            case MessageType.ScoreTable:
                if (!isHost)
                    Scores.Apply((ScoreTableMessage)message);
                break;

            // Gameplay messages are intentionally not handled here - NetworkStateHost,
            // NetworkStateReceiver and NetworkShootReceiver take them off OnMessageReceived.
            case MessageType.InputCommand:
            case MessageType.StateUpdate:
            case MessageType.ShootEvent:
            case MessageType.ZombieState:
                break;

            default:
                Debug.LogWarning($"[NetworkManager] No handler for {message.GetMessageType()}");
                break;
        }
    }
    
    private void HandleJoinLobbyRequest(JoinLobbyRequest request, NetPeer peer)
    {
        if (!isHost)
        {
            // During migration this doubles as mesh identification, so a peer counts as
            // reachable for the election and is not dialled again next round.
            bool meshing = state == ConnectionState.HostMigration || proactiveElectionActive;

            if (meshing && peers.ContainsKey(request.playerId))
            {
                // A second link to somebody we already reached: know who is talking on it too.
                if (PasswordMatches(request))
                    peer.Tag = request.playerId;
            }
            else if (meshing)
            {
                // Every member knows the password, so this only stops strangers slipping in
                // while nobody is host.
                if (!PasswordMatches(request))
                {
                    RefuseJoin(peer, request.playerUsername, RefusedWrongPassword);
                    return;
                }

                RosterEntry known = FindRosterEntry(request.playerId);

                RegisterPeer(
                    request.playerId,
                    request.playerUsername,
                    known != null ? known.spawnSlot : 0,
                    peer);

                Debug.Log($"[HostMigration] Mesh peer identified: {request.playerId}");
            }

            return;
        }

        // Nobody joins as us, or as a player who is here on another connection.
        peers.TryGetValue(request.playerId, out PeerInfo current);
        bool idTaken = request.playerId == localPlayerId
            || (current != null && current.netPeer != peer
                && current.netPeer.ConnectionState == LiteNetLib.ConnectionState.Connected);

        if (idTaken)
        {
            RefuseJoin(peer, request.playerUsername, RefusedIdTaken);
            return;
        }

        // A survivor already registered on this link (by its roster endpoint, during the
        // election) keeps its slot. Allocating would count that slot as taken by itself.
        bool sameLink = current != null && current.netPeer == peer;
        int slot = sameLink ? current.assignedPlayerPosition : AllocateSpawnSlot();

        if (slot < 0)
        {
            RefuseJoin(peer, request.playerUsername, RefusedFull);
            return;
        }

        if (!PasswordMatches(request))
        {
            RefuseJoin(peer, request.playerUsername, RefusedWrongPassword);
            return;
        }

        RegisterPeer(request.playerId, request.playerUsername, slot, peer);

        JoinLobbyResponse response = new JoinLobbyResponse(true, slot, "", localPlayerId);
        SendMessage(response, peer, DeliveryMethod.ReliableOrdered);

        Debug.Log($"Player {request.playerUsername} joined as slot {slot}");

        BroadcastRoster();
        Scores.MarkDirty(); // the newcomer needs the table too
    }

    private bool PasswordMatches(JoinLobbyRequest request)
    {
        return string.IsNullOrEmpty(sessionPassword) || request.password == sessionPassword;
    }

    // The reason rides on the disconnect packet itself: a reliable message queued just before
    // Disconnect() races it and is usually lost, so a separate JoinLobbyResponse is no use.
    private void RefuseJoin(NetPeer peer, string username, string reason)
    {
        NetDataWriter why = new NetDataWriter();
        why.Put(reason);
        peer.Disconnect(why);
        Debug.Log($"Rejected {username}: {reason}");
    }
    
    private void HandleJoinLobbyResponse(JoinLobbyResponse response, NetPeer peer)
    {
        if (isHost) return;

        if (!response.accepted)
        {
            // Current hosts refuse via the disconnect data; this covers an explicit refusal too.
            if (state == ConnectionState.ConnectingToLobby)
                FailJoin(string.IsNullOrEmpty(response.reason) ? Unreachable : response.reason);
            return;
        }

        if (state == ConnectionState.ConnectingToLobby)
        {
            // Until the first roster confirms it.
            sessionPassword = joinPassword;
            state = ConnectionState.InLobby;
            connectingPeer = null;
            Metrics.Joined();

            // Track the host as a peer so SendMessageToAll reaches it.
            currentHostId = !string.IsNullOrEmpty(response.hostId) ? response.hostId : "host";
            PeerInfo hostPeerInfo = RegisterPeer(currentHostId, "Host", 0, peer);
            hostPeerInfo.isHost = true;
        }
        else if (response.hostId != currentHostId && response.hostId == PlayerIdOf(peer))
        {
            // A survivor whose link to the winner came up after the claim was sent hears of the
            // new host only through this answer to its identity.
            AcceptNewHost(response.hostId, peer, steppedDown: false);
        }
        else
        {
            return;
        }

        localSpawnSlot = response.assignedPlayerPosition;
        Debug.Log($"Joined lobby! Assigned slot: {localSpawnSlot}, host={currentHostId}");
    }

    private void HandlePlayerDisconnected(PlayerDisconnectedMessage message)
    {
        Debug.Log($"[NetworkManager] Received PlayerDisconnected for player {message.playerId}");
        
        // Remove player from game
        if (PlayerSpawner.Instance != null)
        {
            PlayerSpawner.Instance.DespawnPlayer(message.playerId);
        }
    }
    
    private void HandleSessionRoster(SessionRosterMessage message, NetPeer sender)
    {
        if (isHost) return;

        roster = message.entries;
        sessionLobbyName = message.lobbyName;
        sessionPassword = message.password;
        sessionStartedAt = Time.realtimeSinceStartup - message.secondsRunning;

        // The host leaves its own address blank, so patch in the one we reached it on.
        foreach (var e in roster)
        {
            if (e.isHost)
            {
                if (string.IsNullOrEmpty(e.ipAddress))
                {
                    e.ipAddress = sender.Address.ToString();
                    e.listenPort = sender.Port; // public port behind NAT; same as before on a LAN
                }

                currentHostId = e.playerId;
            }

            if (e.playerId == localPlayerId)
                localSpawnSlot = e.spawnSlot;
        }

        ApplyRoster();
        Debug.Log($"[NetworkManager] Roster updated: {roster.Count} participants, host={currentHostId}");
    }

    private void HandleHeartbeat(NetPeer peer)
    {
        PeerInfo peerInfo = FindPeer(peer);

        if (peerInfo != null)
            peerInfo.lastHeartbeatReceiveTime = Time.time;
    }
}
