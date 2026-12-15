// Thesis-draft text. Markup: **bold** *italic* ~mono~ {{placeholder}} {fig:id} {code:id} {tab:id} {eq:id} {sec:key} {cite:a,b}
const h1 = (key, text) => ({ t: "h1", key, text });
const h2 = (key, text) => ({ t: "h2", key, text });
const h3 = (key, text) => ({ t: "h3", key, text });
const p = (text, o = {}) => ({ t: "p", text, ...o });
const ul = (...items) => ({ t: "ul", items });
const fig = (id, cap, w) => ({ t: "fig", id, file: `diagrams/${id}.png`, cap, w });
const ph = (id, desc, w, h, cap, px) => ({ t: "ph", id, desc, w, h, cap, px });
const code = (id, cap, src) => ({ t: "code", id, cap, code: src });
const tab = (id, cap, head, rows, widths, align) => ({ t: "tab", id, cap, head, rows, widths, align });
const eq = (id, math) => ({ t: "eq", id, math });

module.exports = {
  university: "Ss. Cyril and Methodius University, Skopje",
  faculty: "Faculty of Computer Science and Engineering",
  title: ["Peer-to-peer multiplayer over the", "internet with host migration,", "NAT traversal and a cloud", "rendezvous service"],
  supervisor: "[Prof. Dr. Supervisor Name]",
  candidate: "[Candidate Name]",
  index: "[Index]",
  date: "[Month Year]",
  keywords: "Peer-to-peer networking, Host migration, Leader election, NAT traversal, UDP hole punching, Relay, Unity, LiteNetLib, Amazon Web Services, Terraform",
  abstract: [
    "This thesis presents the networking layer of a cooperative two-dimensional zombie shooter made in Unity, in which up to four players play together without a dedicated game server. One player acts as an authoritative host in a star topology; the others send only their inputs and hide latency with client-side prediction, reconciliation and snapshot interpolation. Because the host is an ordinary player, the session has to survive the host leaving: the remaining players detect the failure through heartbeats, connect to each other in a temporary mesh, elect a new host by majority vote and return to a star.",
    "The same election mechanism is also used proactively. Every player measures round-trip times to every other player, smooths them with the Jacobson/Karels estimator, and the host role is moved when another player is clearly better placed to serve the group. To make the game playable over the internet, including from behind carrier-grade NAT, a small rendezvous service on Amazon Web Services provides a lobby list, introductions for UDP hole punching and a transparent relay for pairs that cannot connect directly. The infrastructure is described entirely in Terraform. In a Docker-based NAT testbed all 36 directed player pairs (18 distinct pairs in six scenarios) connected, 14 directly and 22 through the relay, and in a test over the internet four players on four different networks, three of them behind symmetric NATs, played together through the relay.",
  ],

  body: [
    // =================================================================== 1
    h1("intro", "Introduction"),
    p("Playing together is one of the main reasons people play games, and almost every multiplayer game has to answer the same question: whose computer runs the game? Large studios usually answer it with dedicated servers. A server operated by the developer is always online, has a good network connection, and decides every outcome, which makes cheating harder. It is also a permanent cost. For a small team, a hobby project or a student game, renting servers for every running match is often not an option."),
    p("The alternative is to let one of the players host the match. This costs nothing to operate, but it brings three problems that a dedicated server does not have. First, the host is a single point of failure: when it leaves or crashes, the match ends for everyone. Second, the host's connection decides the experience of all players, although the player who created the lobby is not necessarily the best placed one. Third, most players cannot accept incoming connections at all. Home routers translate addresses (NAT), and more and more internet providers place their customers behind a second, carrier-grade NAT (CGNAT) {cite:rfc6888}. A player behind CGNAT has no public address of its own, so another player cannot simply connect to it."),
    p("This thesis addresses these problems for a concrete game: a top-down cooperative zombie shooter for up to four players, developed in the Unity engine {cite:unity} with the LiteNetLib networking library {cite:litenetlib}. The guiding principle is that the game stays **peer-to-peer**: game traffic flows between the players themselves. A small cloud service is used only for the things players cannot do on their own, namely finding each other, opening a path through their NATs, and forwarding traffic when no direct path exists."),
    p("Peer-to-peer here means that the game itself runs on the players' computers. One of them simulates the match, and the cloud service holds no game state and takes no part in play. Packets between two players take the direct path whenever their networks allow it. When they do not, the relay forwards them without reading them, which is the same compromise that WebRTC and the networking services of commercial game platforms make (Section {sec:related})."),
    p("The main contributions are the following:"),
    ul(
      "a host-authoritative star topology running at a fixed 30 Hz tick, with client-side prediction, reconciliation and interpolation;",
      "reactive host migration through a temporary mesh and a majority election that stays decidable when some players are unreachable;",
      "host selection and proactive migration based on round-trip-time measurements between all players;",
      "internet play through a rendezvous server with NAT classification, UDP hole punching and a relay that is invisible to the game code;",
      "protection of the service and the session against forged senders, flooding and connections that never joined;",
      "the cloud infrastructure on Amazon Web Services, described as code in Terraform, and a Docker-based NAT testbed for repeatable evaluation.",
    ),
    p("The rest of the thesis is organised as follows. Chapter {sec:bg} introduces Unity, LiteNetLib, network topologies and NAT traversal. Chapter {sec:impl} describes the design and implementation of the networking layer, from the simulation loop to host migration and internet play. Chapter {sec:aws} presents the cloud infrastructure, Chapter {sec:eval} the testing and evaluation, and Chapter {sec:concl} concludes with directions for future work."),

    // =================================================================== 2
    h1("bg", "Background and technologies"),
    h2("unity", "The Unity game engine"),
    p("Unity {cite:unity} is a cross-platform game engine with an integrated editor ({fig:ph-editor}). A Unity project consists of **scenes**, and a scene consists of **GameObjects**. A GameObject on its own is only a named object with a position; its behaviour comes from the **components** attached to it, such as a sprite renderer, a collider, a rigid body, or a script. Scripts are written in C# and derive from the ~MonoBehaviour~ class. A configured object can be saved as a **prefab** and instantiated at run time; the game spawns players and zombies this way. Settings that do not belong to any object in the scene can be stored in a **ScriptableObject** asset. All network settings of the game (ports, timeouts and the thresholds of the election) live in one such asset, ~NetworkConfig~, so they can be changed in the editor without touching the code."),
    ph("ph-editor", "Unity editor with the game scene open: hierarchy, scene view, inspector showing the NetworkConfig asset", 16, 9,
      "The Unity editor with the game scene and the network configuration asset"),
    p("The engine calls the methods of every script at fixed points of each frame, in the order shown in {fig:unity-lifecycle} {cite:unitylifecycle}. ~Awake~ and ~Start~ run once, ~Update~ runs once per rendered frame, and ~FixedUpdate~ runs at the fixed rate of the physics engine. The number of frames per second depends on the machine, so two players never execute the same number of ~Update~ calls. Networked simulation therefore needs its own fixed clock, described in Section {sec:tick}. When the game is finished, the editor builds a standalone executable; the Windows build of the game is about 100 MB."),
    fig("unity-lifecycle", "Simplified order of execution of a Unity script (MonoBehaviour)"),

    h2("lnl", "LiteNetLib"),
    p("LiteNetLib {cite:litenetlib} is an open-source networking library for .NET and Unity built on UDP. UDP itself only delivers independent datagrams, without connections, ordering or retransmission. LiteNetLib adds these on top: a connection handshake, keep-alive packets, detection of lost connections, MTU discovery, fragmentation of large messages and several **delivery methods**. The central class ~NetManager~ owns the UDP socket and reports events (a peer connected, data received, a peer disconnected), and every remote endpoint is represented by a ~NetPeer~. The delivery method is chosen for every message separately ({tab:delivery}), so one connection can carry both best-effort state and reliable events, and a lost state packet never delays a reliable one."),
    tab("delivery", "LiteNetLib delivery methods used in the game",
      ["Delivery method", "Guarantee", "Used for"],
      [["Unreliable", "none: packets may be lost or reordered", "heartbeats"],
       ["Sequenced", "only the newest packet is delivered; older ones are dropped, nothing is resent", "inputs, player and zombie state"],
       ["ReliableOrdered", "every packet arrives, in order; lost packets are resent", "joining, roster, shots, election"]],
      [3.4, 6.6, 5.0]),
    p("Two less common features of the library are central to this work. **Unconnected messages** can be sent to any address without establishing a connection; the game uses them for LAN discovery, round-trip-time probes and hole punching. A **packet layer**, a subclass of ~PacketLayerBase~, sees every datagram immediately before it is sent and immediately after it is received. The library intends it for encryption or checksums. Here it is used to implement the relay without the rest of the code knowing about it (Section {sec:internet})."),

    h2("topo", "Network topologies for multiplayer games"),
    p("Three arrangements of players are common, as shown in {fig:topologies}. In the **client–server** model every player connects to a dedicated server that runs the authoritative simulation. In a **full mesh** every player connects to every other player and usually simulates only itself. There is no single point of failure, but there is also no single authority to decide conflicts, such as which of two players hit a zombie first, and the number of connections grows quadratically. In a **star** one of the players takes the role of the server. It is called the *host*, and the other players are its clients. For *n* players the number of links in the two peer-to-peer topologies is"),
    eq("links", (M) => [M.sub([M.r("L")], [M.r("mesh")]), M.r(" = "), M.frac([M.r("n(n−1)")], [M.r("2")]), M.r(",     "), M.sub([M.r("L")], [M.r("star")]), M.r(" = n − 1.")]),
    fig("topologies", "Client–server, full mesh and star topologies for four players"),
    p("The cost of the star is carried by the host's uplink. If the tick rate is *f*, the state message for one peer has *s*_{↓} bytes and an input message has *s*_{↑} bytes, the host sends and receives"),
    eq("hostbw", (M) => [M.sub([M.r("B")], [M.r("host")]), M.r(" = f · (n − 1) · "), M.paren([M.sub([M.r("s")], [M.r("↓")]), M.r(" + "), M.sub([M.r("s")], [M.r("↑")])])]),
    p("bytes per second. In this game a peer receives about 240 bytes of player state and up to about 810 bytes of zombie state per tick, and sends an input of about 60 bytes. With *n* = 4, *f* = 30 Hz and the IP and UDP headers this is at most about 110 kB/s, under 1 Mbit/s, which an ordinary home connection can carry. The game therefore uses a star during normal play and switches to a mesh only for the short time a new host is being elected."),

    h2("nat", "NAT and NAT traversal"),
    p("Most players do not have a public IPv4 address. A home router performs network address and port translation: it maps each private ~ip:port~ to a port on its own public address and forwards an inbound packet only if such a mapping exists and its **filtering** rules allow it. Internet providers increasingly add a second layer of translation, carrier-grade NAT, shared by many customers {cite:rfc6888}. The author's own connection is behind one. RFC 4787 {cite:rfc4787} describes NAT behaviour along two axes, mapping and filtering, and for traversal the mapping is decisive ({fig:nat-types}). With **endpoint-independent mapping** (informally a *cone* NAT) the NAT reuses one public port for all destinations, so the port that a server observes is also valid for other players. With **endpoint-dependent mapping** (a *symmetric* NAT) every destination gets a new port, and the port observed by the server is useless to anyone else."),
    fig("nat-types", "Endpoint-independent and endpoint-dependent mapping, observed from two server ports"),
    p("**UDP hole punching** {cite:ford,rfc5128} relies on endpoint-independent mapping. Both players register with a rendezvous server, which learns their public endpoints and tells each of them about the other. Both then send packets to each other at the same time. The outgoing packets create mapping and filter entries in each player's own NAT, which let the other player's packets in. It works often, but not always: about 82% of NATs tested by Ford et al. supported it {cite:ford}, Halkes and Pouwelse found about 64% of peers punchable {cite:halkes}, and a 2025 measurement of the libp2p network reported 70 ± 7% success {cite:libp2p}. Richter et al. {cite:richter} found that about 11% of fixed-line and about 40% of cellular carrier-grade NATs use symmetric mapping, and that idle UDP mappings expire after a median of 35 s, sometimes after only 10 s. Hole punching alone therefore leaves a significant share of player pairs unconnected. The standard answer is a relay for the rest, as in TURN {cite:rfc8656}, and production systems such as Tailscale combine both {cite:tailscale}. The type of a NAT can be discovered by comparing the mappings it creates toward two different server ports, as in RFC 5780 {cite:rfc5780}."),

    h2("related", "Related work"),
    p("The methods for hiding latency in this thesis come from client–server games. Bernier {cite:bernier} described client-side prediction and lag compensation as used in commercial shooters, and Gambetta {cite:gambetta} explains prediction, server reconciliation and entity interpolation step by step. The fixed simulation step follows Fiedler {cite:fiedler}. Round-trip times (RTT) are smoothed with the estimator of Jacobson {cite:jacobson}, which RFC 6298 {cite:rfc6298} standardised for TCP and which is a standard textbook topic {cite:kurose}."),
    p("For choosing a new host, the classic bully algorithm of Garcia-Molina {cite:garcia} elects the live process with the highest priority. Here the priority is a measured network cost, and the electorate is limited to peers that are actually reachable. Consensus protocols such as Paxos {cite:paxos} and Raft {cite:raft} solve a harder problem: they keep a replicated log consistent and make progress only while a majority of a fixed group is alive. A session of at most four players has no log to replicate, its membership changes with every departure, and it should keep running even when two players are left. A simple election that may let a partitioned group continue on its own is therefore the better fit."),
    p("The standard answer to NAT traversal is Interactive Connectivity Establishment (ICE) {cite:rfc8445}. Each side gathers *candidates*: its local addresses, its public address as reported by a STUN server {cite:rfc8489}, and an address on a TURN relay {cite:rfc8656}. The two sides exchange the candidates through a signalling channel, test the pairs and use the best one that works. WebRTC builds on ICE, adds mandatory DTLS encryption and carries application data over SCTP data channels {cite:rfc8831}. A Unity package for WebRTC exists {cite:unitywebrtc}. The design in this thesis is a reduced form of ICE: LAN discovery provides the local candidates, ~HELLO~ and ~WELCOME~ play the role of a STUN binding request, the punch is the connectivity check, and the relay is a TURN server without allocations. WebRTC was not used for three reasons. The game and its host migration were already built on the reliable and sequenced channels of LiteNetLib, and moving them to data channels would have meant replacing the whole transport. WebRTC also needs a signalling server, a STUN server and a TURN server, so it would not have saved any infrastructure. Finally, every new pair of players goes through ICE and a DTLS handshake, which costs several round trips during the short moment when the survivors of a migration connect to each other. What WebRTC offers and this design lacks is encryption and a more complete search for candidates."),
    p("Commercial platforms combine the same building blocks ({tab:related}). The Steam networking API connects players directly through ICE when possible and otherwise relays them through Valve's network, which also hides the players' addresses {cite:steamsdr,gns}. Epic Online Services attempts NAT traversal and uses a relay automatically when it fails {cite:eosp2p}. Unity Relay sends all traffic through Unity's servers and protects it with DTLS {cite:unityrelay}. Photon Fusion lets the players learn their public addresses from STUN servers, connects them directly in most cases and relays the connection through the Photon Cloud when that fails {cite:photonconn}. Host migration is less often part of the transport. Photon Fusion supports it by uploading snapshots of the game state to the Photon Cloud, from which the new host restarts the match {cite:photonhm}, and for Unity's Netcode the documentation describes host migration for Netcode for Entities, where the new host also has to request a new relay allocation {cite:unityhm}. These services require an account with the provider and tie the game to its cloud. LiteNetLib itself contains a NAT-punching module, but no relay and no handling of symmetric NATs. This thesis builds the same mechanisms on a small scale, which keeps every part visible and measurable."),
    tab("related", "Ways of connecting players, compared with this thesis",
      ["Solution", "Path between players", "Host migration", "Requires"],
      [["WebRTC data channels", "ICE: direct, else TURN relay", "not included", "own signalling, STUN and TURN servers"],
       ["Steam networking", "ICE: direct, else Valve relay", "not included", "Steam account and app"],
       ["Epic Online Services P2P", "NAT traversal, else relay", "not included", "Epic account"],
       ["Unity Relay", "always through the relay", "Netcode for Entities", "Unity Gaming Services"],
       ["Photon Fusion", "STUN: direct, else Photon relay", "state snapshots in the cloud", "Photon account"],
       ["This thesis", "hole punching, else own relay", "election, no state in the cloud", "one small server"]],
      [3.6, 4.0, 3.6, 4.4], ["l", "l", "l", "l"]),

    // =================================================================== 3
    h1("impl", "System design and implementation"),
    h2("arch", "Architecture overview"),
    p("{fig:system-overview} shows the system as it runs over the internet. Up to four players form a session. One of them, the host, runs the authoritative simulation of all players and zombies. The others are peers that send their input and receive the resulting state. Game traffic flows directly between players whenever possible. The only central component is the rendezvous and relay server on AWS. Players register with it, hosts advertise their lobbies there, joiners ask it to introduce them to a host, and for pairs that cannot reach each other it forwards packets without interpreting them. On a local network the server is not needed at all, because hosts are found by UDP broadcast."),
    fig("system-overview", "Overview of the system: a star of players, direct and relayed paths, and the rendezvous server"),
    p("Inside each game client the code is organised in layers ({fig:client-layers}). The gameplay layer is unaware of the network. The simulation layer advances the game in fixed ticks and decides which state is predicted, which is authoritative and which is interpolated. The session layer manages the roster, elections and the connection to the rendezvous server, and the transport layer is LiteNetLib with the relay packet layer. An important design decision is that **everything shares a single UDP socket**, the game port 7777. The NAT mapping that is created when a client registers with the rendezvous server is the same mapping that other players later use to reach it. A second socket would have a different public port, and the introduction would point to the wrong place."),
    fig("client-layers", "Layers of the game client; all traffic goes through one UDP socket"),

    h2("ui", "The game and its user interface"),
    p("The game is a top-down cooperative shooter. Players move with the keyboard, aim with the mouse and defend themselves against waves of zombies on a tile-map level. Zombies find their way with a flow field: one breadth-first search over the tile map serves all of them. The host owns the waves, the zombie AI and all damage, and the peers display the results. The main menu ({fig:ph-menu}) lets a player enter a name and choose to host a game, join one on the local network, or open the server browser. The server browser ({fig:ph-browser}) merges lobbies found by LAN discovery with lobbies listed by the rendezvous server. For each lobby it shows the name, the number of players and whether the host is behind a symmetric NAT. {fig:ph-game} shows a match in progress."),
    ph("ph-menu", "Main menu: player name field, Host, Join (LAN), Online / server browser, Quit", 14, 7.9, "Main menu of the game"),
    ph("ph-browser", "Server browser with LAN and online lobbies: name, players 2/4, NAT type of the host, Join button", 14, 7.9, "Server browser listing LAN and online lobbies"),
    ph("ph-game", "Gameplay: four players fighting a zombie wave, health bars and wave counter in the HUD", 16, 9, "Four players in a match"),

    h2("tick", "Fixed-rate simulation"),
    p("Because frame rates differ between machines, the simulation is decoupled from rendering and runs at a fixed tick rate of *f* = 30 Hz, with a tick period of *T* = 1/*f* ≈ 33.3 ms {cite:fiedler}. ~TickManager~ accumulates the real frame time and executes as many ticks as fit into it ({code:tick}). If *a* is the accumulated time and Δ*t* the duration of the last frame, the number of ticks executed in a frame and the remainder carried to the next frame are"),
    eq("acc", (M) => [M.r("k = ⌊"), M.frac([M.r("a + Δt")], [M.r("T")]), M.r("⌋,     a′ = a + Δt − k·T.")]),
    p("A fast machine simply runs no tick in some frames and a slow one runs several ticks in one frame. Every networked action carries a tick number: inputs are stamped with the tick in which they were sampled, and state updates carry the last input tick the host has processed. Tick numbers are the common clock for prediction and reconciliation."),
    code("tick", "Fixed-step tick loop (TickManager)", `
public class TickManager : MonoBehaviour
{
    public int tickRate = 30;                 // simulation steps per second
    public int CurrentTick { get; private set; }
    public event Action<int> OnTick;

    private float accumulatedTime;
    private float TickInterval => 1f / tickRate;

    private void Update()
    {
        accumulatedTime += Time.deltaTime;

        // Run as many fixed steps as the elapsed frame time allows.
        while (accumulatedTime >= TickInterval)
        {
            accumulatedTime -= TickInterval;
            CurrentTick++;
            OnTick?.Invoke(CurrentTick);
        }
    }
}`),

    h2("p2h", "From peers to the host: input and prediction"),
    p("A peer never tells the host where it is. In every tick it samples its input (the movement vector, the aim direction and the fire button) into an ~InputCommand~ stamped with the tick number and sends it with *Sequenced* delivery. A late input is worthless, so a newer one always replaces an older one and nothing is resent. If the peer waited for the host's answer before moving, the controls would lag by a full round trip. Instead it applies the same input to its own character immediately (client-side prediction {cite:bernier,gambetta}), stores the predicted position for that tick and keeps the input in a buffer."),
    p("The host applies the inputs in tick order. Every ~StateUpdate~ it sends contains the authoritative position and the *ackTick*, the last input tick of that peer which the host has processed. When the update arrives, the peer compares the position it predicted for *ackTick* with the host's answer ({fig:peer-to-host}, {code:reconcile}). If the difference is within a small tolerance, the prediction was right and the history up to *ackTick* is discarded. Otherwise the peer moves to the authoritative position and **replays** all inputs after *ackTick*, so the correction does not lose the input given in the meantime. Only movement and aiming are replayed. Shots are decided by the host and must not be fired twice. The history is limited to 240 ticks, which is eight seconds."),
    fig("peer-to-host", "Peer to host: an input is predicted locally and later confirmed or corrected"),
    code("reconcile", "Reconciliation with the authoritative state (PlayerTickSimulation, shortened)", `
public void ApplyAuthoritativeState(int ackTick, Vector2 hostPosition)
{
    // Nothing acknowledged yet, or no record that far back: accept it.
    if (ackTick <= 0 ||
        !predictedPositions.TryGetValue(ackTick, out Vector2 predicted))
    {
        player.Teleport(hostPosition);
        ForgetThrough(ackTick);
        return;
    }

    float error = (predicted - hostPosition).magnitude;
    if (error <= positionTolerance)
    {
        ForgetThrough(ackTick);               // the prediction was right
        return;
    }

    // Rewind to the host's answer, then replay the unacknowledged inputs.
    player.Teleport(hostPosition);
    Record(ackTick, hostPosition);

    for (int tick = ackTick + 1; tick <= lastSimulatedTick; tick++)
    {
        if (!buffer.TryGet(tick, out InputCommand cmd)) continue;

        player.SimulateMovement(cmd.move);    // movement only: shots stay
        player.SimulateLook(cmd.aimDir);      // with the host
        Record(tick, player.Position);
    }
    ForgetThrough(ackTick);
}`),

    h2("h2p", "From the host to the peers: state and interpolation"),
    p("In every tick the host sends the state of the world to all peers ({fig:host-to-peers}). ~StateUpdate~ carries the positions and rotations of all players together with each peer's *ackTick*, and ~ZombieState~ carries up to 40 zombies. With 40 zombies the message is about 809 bytes, below the usual MTU, so it is never fragmented. Both are sent with *Sequenced* delivery. Shots and changes of the roster are sent *ReliableOrdered*, because a lost shot or a lost join would leave a peer permanently inconsistent with the host."),
    p("The other players' state arrives as discrete snapshots at irregular intervals, because the network adds jitter. Drawing every snapshot as soon as it arrives makes the other players stutter. Instead, each peer draws remote objects slightly in the past and interpolates between the two snapshots that surround the drawing time {cite:gambetta} ({fig:interpolation}):"),
    eq("interp", (M) => [M.sub([M.r("t")], [M.r("render")]), M.r(" = "), M.sub([M.r("t")], [M.r("now")]), M.r(" − D,     t = "),
      M.frac([M.sub([M.r("t")], [M.r("render")]), M.r(" − "), M.sub([M.r("t")], [M.r("i")])], [M.sub([M.r("t")], [M.r("i+1")]), M.r(" − "), M.sub([M.r("t")], [M.r("i")])]),
      M.r(",     p = "), M.sub([M.r("p")], [M.r("i")]), M.r(" + t "), M.paren([M.sub([M.r("p")], [M.r("i+1")]), M.r(" − "), M.sub([M.r("p")], [M.r("i")])])]),
    p("where *D* = 100 ms is the render delay, *t*_{i} ≤ *t*_{render} ≤ *t*_{i+1} are the times of the two surrounding snapshots and *p* is the drawn position. Rotations are interpolated along the shorter angle. With snapshots every 33 ms, a delay of 100 ms survives two consecutive lost snapshots. If the buffer runs out anyway, the newest snapshot is held, and snapshots older than one second are discarded. {code:interp} shows the implementation. After a host migration this component turns itself off on the new host, which now simulates those players itself."),
    fig("host-to-peers", "Host to peers: state is broadcast every tick, inputs flow back"),
    fig("interpolation", "Remote players are drawn 100 ms in the past, between two received snapshots"),
    code("interp", "Interpolation of a remote player (RemoteInterpolator, shortened)", `
private const float RenderDelay = 0.1f;   // draw 100 ms in the past

private void Update()
{
    if (NetworkManager.Instance.IsHost) { snapshots.Clear(); return; }
    if (snapshots.Count == 0) return;

    float renderTime = Time.time - RenderDelay;
    Snapshot newest = snapshots[snapshots.Count - 1];

    // Too little history, or we ran past the buffer: hold the newest.
    if (snapshots.Count == 1 || renderTime >= newest.time)
    {
        Apply(newest.position, newest.rotation);
        return;
    }

    for (int i = 0; i < snapshots.Count - 1; i++)
    {
        Snapshot from = snapshots[i], to = snapshots[i + 1];
        if (renderTime < from.time || renderTime > to.time) continue;

        float t = (renderTime - from.time) / (to.time - from.time);
        Apply(Vector2.Lerp(from.position, to.position, t),
              Mathf.LerpAngle(from.rotation, to.rotation, t));
        return;
    }
    Apply(snapshots[0].position, snapshots[0].rotation);
}`),

    h2("join", "Joining a session"),
    p("On a local network a joiner first has to find the hosts. It broadcasts a ~CS2D_FIND~ datagram to port 47777, and every host answers with ~CS2D_HERE~ followed by its real game port, the number of players and the maximum. The server browser lists every host that answered and removes a host that has not answered for 5 s. Over the internet the same list comes from the rendezvous server instead (Section {sec:internet})."),
    p("{fig:join-sequence} shows how a player joins. The joiner opens a LiteNetLib connection to the host, and the host accepts every connection request. The joiner then identifies itself with a ~JoinLobbyRequest~ that contains a persistent player id, a name and its listening port. The host allocates a spawn slot, refusing the request when four players are already present, answers with a ~JoinLobbyResponse~, and sends every client a ~SessionRoster~: the list of all players with their ids, names, slots and network endpoints."),
    p("The roster is the single source of truth about who is in the session. Every client reconciles its scene with the roster in ~SyncToRoster~, which is idempotent: it spawns the players that are missing and removes those that are no longer listed, so applying the same roster twice changes nothing. The host resends the roster periodically, so a lost or reordered update repairs itself. The endpoints in the roster are also exactly what the remaining players need in order to reach each other if the host disappears. Every message consists of one type byte followed by a binary body; {tab:messages} lists the messages of the game. The messages of the rendezvous service follow in Section {sec:internet}."),
    fig("join-sequence", "Joining a session on the local network"),
    tab("messages", "Messages of the game protocol",
      ["Message", "Direction", "Delivery"],
      [["JoinLobbyRequest / Response", "joiner ↔ host", "ReliableOrdered"],
       ["SessionRoster, PlayerDisconnected", "host → all", "ReliableOrdered"],
       ["InputCommand", "peer → host", "Sequenced"],
       ["StateUpdate, ZombieState", "host → all", "Sequenced"],
       ["ShootEvent, ScoreTable", "host → all", "ReliableOrdered"],
       ["Heartbeat", "every connection", "Unreliable"],
       ["HostElectionRequest / Response", "candidate ↔ voters", "ReliableOrdered"],
       ["HostClaim", "new host → all", "ReliableOrdered"],
       ["CS2D_PING / CS2D_PONG", "all pairs", "unconnected"]],
      [6.2, 4.2, 3.6]),

    h2("migration", "Failure detection and reactive host migration"),
    p("Every client sends a ~Heartbeat~ every 200 ms on every connection. A peer decides that the host has failed when it has heard no heartbeat for 5 s (~hostTimeout~ in the configuration), or immediately when LiteNetLib reports that the connection to the host was closed. Only the host's silence matters to a peer. A peer that goes silent is handled by the host as an ordinary disconnect."),
    p("Migration has three phases ({fig:migration-topology})."),
    p("**Phase 1: mesh.** Every survivor connects to every other survivor listed in the roster and forms a temporary full mesh. This is necessary because in a star the peers had no connections to each other. During migration, clients accept connection requests that they would otherwise refuse."),
    p("**Phase 2: election.** Every survivor first waits a random 0.5 to 1.0 s, so that candidates do not all send in the same frame, and in the first round up to 3 s in total if some survivors are still connecting. It then determines the candidate it considers best, which in the first round is the survivor with the lowest average round-trip time to the others (Section {sec:rtt}). The candidate votes for itself and sends a ~HostElectionRequest~ to the others, and each voter answers *yes* if the candidate is also its own choice. Votes are counted per voter, so a repeated or late answer counts only once. A candidate wins with a strict majority of the participants it can actually reach:"),
    eq("majority", (M) => [M.r("V > ⌊"), M.frac([M.sub([M.r("N")], [M.r("r")])], [M.r("2")]), M.r("⌋")]),
    p("where *V* is the number of votes including its own and *N*_{r} counts the candidate itself and every other survivor it is connected to; the failed host is excluded. Counting only reachable participants is essential. If one survivor cannot be reached at all and is still counted, a majority may become impossible and the session would hang.", { noindent: true }),
    p("**Phase 3: new star.** The winner takes the host role, sends a ~HostClaim~ and a new roster, the others register it as their host and close the remaining mesh connections, and the star is restored ({fig:migration-timeline})."),
    p("**Failed rounds and split sessions.** A round can end without a winner, for example when a vote arrives too late or the survivors prefer different candidates. The election is then repeated, at most five times, and from the second round on the candidate is simply the reachable survivor with the lowest player id. Survivors that reach each other always agree on that, so the election ends even if the chosen host is not the best connected one. Two peers may also claim the host role at the same moment. Every peer then applies the same deterministic rule, the lower player id wins ({code:election}), so all peers that reach each other settle on one host. A host that only stalls for more than 5 s, for example while its window is dragged, is also handled. If the survivors hear its heartbeat again before a new host is elected, they cancel the election and stay with it. If a new host has already been elected, every survivor closes its connection to the old host, which therefore sees that everyone has left instead of continuing as the host of a second session. If the network itself splits the survivors into groups that cannot reach each other, each group continues as its own session: the design accepts two separate sessions rather than leaving anyone unable to play. With the default settings, failure detection takes 5 s and an election usually finishes in its first round, so after a crash of the host play is interrupted for about 6 s in total (Section {sec:local})."),
    fig("migration-topology", "Reactive migration: star, temporary mesh with an election, new star"),
    fig("migration-timeline", "Timeline of a reactive host migration after the host crashes"),
    code("election", "Quorum over reachable peers, majority check and split-brain rule (NetworkManager, shortened)", `
// Quorum is judged over peers we actually reached, never the whole roster.
private void BuildReachable(List<string> into)
{
    into.Clear();
    into.Add(localPlayerId);                         // ourselves
    foreach (var entry in roster)
    {
        if (entry.playerId == localPlayerId) continue;
        if (!proactiveElectionActive && entry.playerId == currentHostId)
            continue;                                // the dead host
        if (peers.ContainsKey(entry.playerId)) into.Add(entry.playerId);
    }
}

private void CheckElectionVictory()
{
    // A live host steps down only for a claimant it voted for itself.
    if (proactiveElectionActive && !votesForUs.Contains(currentHostId))
        return;
    if (votesForUs.Count > CountReachableParticipants() / 2)
        ClaimHostRole();                             // strict majority
}

// In HandleHostClaim: two simultaneous claims, the lower id wins everywhere.
if (isHost && !grantedByUs &&
    string.CompareOrdinal(message.newHostId, localPlayerId) >= 0)
    return;                                          // our claim stands`),

    h2("rtt", "RTT-based host selection and proactive migration"),
    p("Which survivor should become the new host? Picking the lowest id is simple, but it may put the authoritative simulation on the worst-connected player. Instead, every client measures the round-trip time (RTT) to every other player ({fig:rtt-matrix}). Every 3 s it sends a small unconnected ~CS2D_PING~ to the game endpoint of each other player and receives a ~CS2D_PONG~ in reply. The probes need no connection, so they also work between peers that have no link to each other in the star. Each sample *S* is fed into the estimator of Jacobson and Karels {cite:jacobson}, the same one that TCP uses for its retransmission timer {cite:rfc6298,kurose}:"),
    eq("est", (M) => [M.r("E ← (1 − α) · E + α · S")]),
    eq("dev", (M) => [M.r("D ← (1 − β) · D + β · |S − E|")]),
    p("Here *E* is the smoothed RTT, *D* its mean deviation, α = 1/8 and β = 1/4. The deviation is updated first, using the previous estimate, and the first sample sets *E* = *S* and *D* = *S*/2, as in RFC 6298 ({code:rtt}). The **cost** of the link from player *p* to player *x* combines the delay with its variability and penalises unstable links as well as slow ones:"),
    eq("cost", (M) => [M.r("c(p, x) = E + K · D,     K = 4")]),
    p("A link is used only when it has at least five samples from the last 30 s, so there is a warm-up period of 5 × 3 s = 15 s before the first decision. Every client regularly shares its row of measurements with the others, so all participants hold nearly the same matrix. How well player *x* would serve as host is the mean cost of all other participants *toward x*, that is, the mean of a column of the matrix:"),
    eq("aggregate", (M) => [M.r("C(x) = "), M.frac([M.r("1")], [M.r("|P ∖ {x}|")]), M.sum([M.r("p ∈ P ∖ {x}")], [], [M.r("c(p, x)")])]),
    p("The column matters, not the row: the row holds what *x* measures toward the others, which says little about how well the others can reach *x*. Using the mean rather than the sum keeps candidates with fewer measurements comparable. In the first round of a reactive election the survivor with the lowest *C* becomes the candidate, and each voter supports the reachable peer toward which its own link cost is lowest. The matrices of two peers are never exactly equal, because every peer has newer values for its own links than for the others. When two survivors have almost the same cost, the peers can therefore choose different candidates, and nobody is elected. Repeating the same comparison would often repeat the disagreement, so later rounds use the lowest id, which cannot tie. Little is lost, because candidates whose costs differ by less than Δ_{min} are about equally good hosts. Without any RTT data the first round uses the lowest id as well."),
    fig("rtt-matrix", "RTT probes between two peers (left) and the cost matrix with column means (right)"),
    code("rtt", "Jacobson/Karels estimator and link cost (RttStats, shortened)", `
private void AddSample(float sample, float alpha, float beta)
{
    if (!HasEstimate)
    {
        EstimatedRtt = sample;               // first sample, as in RFC 6298
        DevRtt = sample / 2f;
        HasEstimate = true;
        return;
    }
    DevRtt = (1f - beta) * DevRtt + beta * Mathf.Abs(sample - EstimatedRtt);
    EstimatedRtt = (1f - alpha) * EstimatedRtt + alpha * sample;
}

public float TimeoutInterval(float k) => EstimatedRtt + k * DevRtt;`),
    p("The same measurements also run during the game, while the host is alive ({fig:proactive-flow}). Every 30 s the host's cost is compared with the best alternative *b*, and a migration is proposed only if"),
    eq("proactive", (M) => [M.r("C(h) > f · C(b)     ∧     C(h) − C(b) ≥ "), M.sub([M.r("Δ")], [M.r("min")])]),
    p("with factor *f* = 3 and Δ_{min} = 100 ms, and only if this holds in two consecutive checks, at least three players are present (with two players, swapping the host changes no link), every participant has fresh measurements toward both players, and at least 60 s have passed since the last migration. A ratio alone would be misleading at low latencies: 20 ms against 70 ms passes the factor of three but is not worth a migration, which is why an absolute gap is also required. The challenger then connects to the others and sends a *proactive* ~HostElectionRequest~. Every voter checks the claim against its own matrix instead of trusting it, and the live host steps down only for a claimant it has voted for itself ({code:proactive}). The challenger therefore claims the role only if the host's own *yes* is among its majority: a majority of the other players alone would leave two hosts, the old one and the challenger."),
    fig("proactive-flow", "Decision flow of the proactive migration check"),
    p("{tab:example} shows the situation used to demonstrate the feature with four instances on one computer, where artificial delay is added to the RTT probes. With these delays the ratio is 500/233 = 2.14 and the gap is 267 ms. The factor is lowered to 2 for the demonstration. If only the host had extra delay, the ratio for four players would be exactly *n* − 1 = 3, and the strict comparison against a factor of 3 would never fire; giving the clients different delays avoids this."),
    tab("example", "Worked example: column means of the cost matrix (ms) with simulated delays",
      ["Player", "Added delay", "C(x)"],
      [["Host H", "400", "(400 + 500 + 600) / 3 = 500"],
       ["A", "0", "(400 + 100 + 200) / 3 = **233**"],
       ["B", "100", "(500 + 100 + 300) / 3 = 300"],
       ["C", "200", "(600 + 200 + 300) / 3 = 367"]],
      [3.0, 3.0, 6.5], ["l", "c", "l"]),
    p("{tab:params} collects the parameters used in this chapter. Apart from the tick rate, they are fields of the ~NetworkConfig~ asset, so they can be tuned in the editor without recompiling the game. The demonstration above uses a lower factor and a shorter probe interval than the defaults."),
    tab("params", "Main network parameters and their default values",
      ["Parameter", "Default", "Meaning"],
      [["tickRate", "30 Hz", "simulation and send rate"],
       ["gamePort / maxPlayers", "7777 / 4", "UDP port of the game, players per session"],
       ["heartbeatInterval", "200 ms", "heartbeat on every connection"],
       ["hostTimeout", "5 s", "host silence that starts a migration"],
       ["rttProbeInterval", "3000 ms", "period of CS2D_PING probes"],
       ["rttAlpha / rttBeta / K", "0.125 / 0.25 / 4", "Jacobson/Karels gains and deviation weight"],
       ["rttStatsWindow / rttMinSamples", "30 s / 5", "freshness window and samples needed"],
       ["proactiveCheckInterval", "30 s", "period of the proactive check"],
       ["proactiveThresholdFactor", "3", "factor *f* in Equation {eq:proactive}"],
       ["proactiveMinCostGap", "100 ms", "absolute gap Δ_{min}"],
       ["proactiveSustainedChecks", "2", "consecutive checks required"],
       ["proactiveCooldown", "60 s", "minimum time between migrations"]],
      [5.6, 3.2, 6.6], ["l", "c", "l"]),
    code("proactive", "Aggregate cost and the proactive condition (HostQualityMonitor, shortened)", `
// Mean link cost from every participant TOWARD the target: a column.
public bool TryAggregateCost(string target, List<string> group,
                             out float cost, out int coverage)
{
    float total = 0f; coverage = 0; cost = 0f;
    foreach (string p in group)
        if (p != target && TryLinkCost(p, target, out float link))
        { total += link; coverage++; }
    if (coverage == 0) return false;
    cost = total / coverage;
    return true;
}

private bool ConditionHolds(out string challenger)
{
    challenger = null;
    if (owner.State != ConnectionState.InLobby || InCooldown()) return false;
    if (owner.Roster.Count < 3) return false;        // nothing to gain

    int required = participants.Count - 1;           // full coverage
    if (!TryAggregateCost(hostId, participants, out float hostCost,
                          out int coverage) || coverage < required)
        return false;

    string best = PickByAggregateCost(candidates, participants, required);
    if (best == null ||
        !TryAggregateCost(best, participants, out float bestCost, out _))
        return false;

    if (hostCost <= factor * bestCost) return false;     // ratio
    if (hostCost - bestCost < minCostGap) return false;  // absolute gap
    challenger = best;
    return true;
}`),


    h2("internet", "Playing over the internet"),
    p("The rendezvous protocol is a small set of UDP control messages ({fig:nat-punch}) that the ~OnlineLobby~ component sends from the game socket. Every 5 s a client sends ~HELLO~, and the ~WELCOME~ reply tells it its public endpoint as seen by the server. The same message keeps the NAT mapping alive, well below the 10 s minimum lifetime observed by Richter et al. {cite:richter}. A ~PROBE~ to the second server port 7001 returns ~PROBED~ with the port observed there. If both ports are equal, the NAT maps endpoint-independently and punching can work; otherwise it is symmetric and the client switches directly to the relay ({code:classify}). This is the mapping test of RFC 5780 {cite:rfc5780} reduced to what the game needs. Because both probes go to the same server address, the test detects only NATs whose mapping depends on the destination port. A NAT whose mapping depends only on the destination address is classified as cone, punching then fails, and the observation-based fallback described below takes over."),
    p("A host advertises its lobby with ~HOST~ every 2 s, and joiners request the list with ~LIST~, which returns at most 20 lobbies. ~JOIN~ makes the server introduce the two sides: it sends ~PUNCH~ with the joiner's endpoint to the host and ~JOINING~ with the host's endpoint to the joiner. The host then sends six small ~CS2D_PUNCH~ packets toward the joiner, which open its own NAT, while the joiner's LiteNetLib repeats its connection request every 0.5 s. If both NATs map endpoint-independently, the connection is established directly, and from there on the join is the same as on a LAN."),
    code("classify", "NAT classification from two observed ports (OnlineLobby)", `
private void Classify()
{
    if (welcomePort < 0 || probedPort < 0) return;   // wait for both

    // Same public port toward two server ports: one mapping for every
    // destination (endpoint-independent), so punching can work.
    natType = welcomePort == probedPort
        ? OnlineProtocol.NatEndpointIndependent
        : OnlineProtocol.NatSymmetric;

    relay.ForceRelay = natType == OnlineProtocol.NatSymmetric;
    SendReport($"nat={natType} public={welcomePort} probe={probedPort}");
}`),
    fig("nat-punch", "Joining over the internet: registration, NAT classification, introduction and hole punching"),
    p("When one side is symmetric, punching cannot work, and the joiner does not even try. For every other cause of failure, such as strict filtering, missing hairpinning or the faulty router described in Section {sec:testbed}, the decision is made by observation, separately for each destination, in ~RelayLayer~ ({fig:relay-states}, {code:relay}). Every remote endpoint starts as *Pending*: packets go directly, and the layer counts how many were sent without a reply. A packet that arrives directly from the peer makes the path *Direct*. If more than four packets were sent and at least 2 s have passed without a reply, the path becomes *Relayed*. A packet that arrives through the relay also makes the path *Relayed*, so replies take the same way. After 5 s of silence a new attempt starts counting from zero."),
    code("relay", "Path selection and wrapping of outgoing packets (RelayLayer, shortened)", `
public override void ProcessOutBoundPacket(ref IPEndPoint endPoint,
    ref byte[] data, ref int offset, ref int length)
{
    PathState state = GetOrAdd(endPoint);
    bool relay;

    if (state.directOnly)      relay = false;
    else if (forceRelay)       relay = true;
    else if (state.kind == PathKind.Pending)
    {
        if (IdleFor(state) > AttemptIdleResetSeconds)
            state.sendsWithoutReply = 0;            // a fresh attempt
        state.sendsWithoutReply++;

        if (state.sendsWithoutReply > FallbackAfterPackets &&
            WaitedFor(state) >= FallbackAfterSeconds)
            SetKind(state, endPoint, PathKind.Relayed);
        relay = state.kind == PathKind.Relayed;
    }
    else relay = state.kind == PathKind.Relayed;

    if (!relay) return;

    // Shift the payload right and prepend [0xFE][ip][port] of the peer.
    Buffer.BlockCopy(data, offset, data, offset + RelayHeaderSize, length);
    WriteHeader(data, offset, endPoint);
    length += RelayHeaderSize;
    endPoint = server;                              // send it to the relay
}`),
    fig("relay-states", "Path states of one remote endpoint in RelayLayer"),
    p("A relayed packet is the unchanged LiteNetLib datagram with a 7-byte header in front of it ({fig:relay-frame}). The server checks that the sender is registered, that the target is registered and active, and that the sender has not exceeded its budget of 256 KB/s. It then rewrites the header so that it names the sender, and forwards the packet ({code:server}). The receiver's ~RelayLayer~ removes the header and reports the packet as coming from the sender's public endpoint. LiteNetLib, and all the game code above it, therefore sees an ordinary peer at a fixed address and never learns whether the path is direct or relayed. The first byte ~0xFE~ is never a valid first byte of a LiteNetLib packet, so the server can tell relayed frames from rendezvous control messages arriving on the same port 7000. The debug overlay in {fig:ph-overlay} shows the public endpoint, the NAT type and the path to every peer."),
    fig("relay-frame", "Layout of a relayed packet before and after the server rewrites the header"),
    ph("ph-overlay", "Scoreboard (hold Tab): public endpoint, NAT type, and ping and Direct / Relayed per peer", 12, 6.75, "Scoreboard with connection details during an online session"),

    h2("server", "The rendezvous server"),
    p("The server is a single .NET 8 console application. It keeps only **soft state**: registered clients and lobbies expire when their owners stop refreshing them, so a restarted server loses nothing that the clients do not send again within a few seconds. Because the service is reachable by anyone, it protects itself in several ways. Each IP address may send at most 20 control messages per second, with bursts of up to 40. Each sender has a relay budget enforced by a token bucket. Lists are capped, a lobby belongs to the endpoint that opened it, so it cannot be taken over, and all timeouts use a monotonic clock. A small HTTP endpoint on port 8081 answers health checks by sending a ~HEALTH~ message to the server's own UDP port, so a check fails if the UDP loop is stuck, not only when the process has died. A status page on port 8080 is reachable only through an SSM port forward."),
    code("server", "Forwarding of relayed packets on the server (Program.cs, shortened)", `
private void HandleRelay(byte[] buffer, int length, IPEndPoint sender)
{
    IPEndPoint target = RelayHeaderCodec.Read(buffer);

    // Only registered clients, only toward registered clients:
    // otherwise the relay would be an open UDP reflector.
    if (!Clients.TryGetValue(Key(sender), out ClientInfo src)) return;
    if (!Clients.TryGetValue(Key(target), out ClientInfo dst))
    {
        Send(Reply(OnlineProtocol.NoRelay), sender);  // "send directly"
        return;
    }
    if (!src.TakeTokens(length)) return;              // 256 KB/s budget

    RelayHeaderCodec.Write(buffer, sender);  // the header now names the sender
    main.SendTo(buffer, 0, length, SocketFlags.None, target);
}`),

    h2("security", "Protecting the service and the session"),
    p("Both the rendezvous server and every host are open to the whole internet, because the players who will connect are not known in advance. They therefore have to decide for themselves whom to believe. {tab:threats} lists the risks that were considered and how each one is handled. The design goal was to stop what an outsider can do cheaply and at scale, without accounts, certificates or state kept per sender."),
    tab("threats", "Risks to the service and the session, and how they are handled",
      ["Risk", "Example", "Countermeasure"],
      [["Reflection and amplification", "a forged ~LIST~ makes the server send 1200 bytes to a victim", "cookie; an answer is never larger than the request"],
       ["Forged introductions", "a forged ~JOIN~ makes a host punch toward a victim", "cookie"],
       ["Lobby takeover", "a ~HOST~ message with another player's lobby id", "a lobby belongs to the endpoint that opened it"],
       ["Flooding", "control messages in bulk, the relay as free bandwidth", "20 messages/s per IP, relay budget, relay only between registered players"],
       ["Connections that never joined", "moving the host's character, claiming the host role", "every message is checked against its sender"],
       ["Scanners and other programs", "port scans, other software on the same ports", "game key"],
       ["Eavesdropping and tampering", "reading the lobby password on the path", "not handled: future work (Chapter {sec:concl})"],
       ["A cheating player", "a modified game acting as host", "accepted for a cooperative game"]],
      [3.6, 5.6, 5.4], ["l", "l", "l"]),
    p("Three checks do the work, from the outside in. The first is a key that is the same constant in every copy of the game and in the server. The server does not answer messages without it at all, so somebody who scans the internet for open ports learns nothing, and players refuse connections without it. The key can be read out of the game, so it is only a first filter and the other two checks do not depend on it."),
    p("The second check concerns forged addresses. A UDP sender can write any source address on a packet. A ~LIST~ of about 10 bytes sent in somebody else's name would make the server send them up to 1200 bytes, and a forged ~JOIN~ would make a host send punch packets to them. Open UDP services that answer with more than they receive are a well-known tool for denial-of-service attacks {cite:rossow}. The server therefore acts only on messages that carry a *cookie*: a keyed hash (HMAC-SHA256) of the sender's public ~ip:port~ under a secret that only the server knows. Any other message is answered with the correct cookie in a packet that is never larger than the request, and nothing else happens. Only the real owner of the address receives the cookie, and the server has to remember nothing, because it can compute the hash again."),
    p("This is the usual answer to the problem. DTLS sends a cookie in its *HelloVerifyRequest* before it allocates any state {cite:rfc6347}, QUIC validates addresses with a token {cite:rfc9000}, and Valve added a challenge to the server queries of its games in 2020 for the same reason {cite:valvequery}. Commercial networking libraries go further and encrypt and authenticate every packet: GameNetworkingSockets uses AES-GCM {cite:gns}, Unity Relay uses DTLS {cite:unityrelay}, and WebRTC makes DTLS mandatory {cite:rfc8831}. Platforms such as Steam and Epic Online Services also know who every player is through their accounts. This thesis has neither accounts nor keys per player, so the cookie protects the service against outsiders, and encryption is discussed as future work."),
    p("The third check is in the game. Anyone can open a connection to a host, so a connection alone proves nothing. In an earlier version the host handled messages before it had checked the lobby password, and a small test program that never joined could move the host's character, remove it from the game and even take over the host role (Section {sec:sectest}). Now every received message passes one function that compares the sender with the content. A connection that has not joined may only ask to join, players may send input, candidacies, votes and host claims only in their own name, and only the current host may describe the state of the world."),

    // =================================================================== 4
    h1("aws", "Cloud infrastructure"),
    h2("iac", "Requirements and infrastructure as code"),
    p("The rendezvous service has unusual requirements for a cloud service. It must be reachable at a stable address over UDP, it must see the client's real source ~ip:port~ because the introductions depend on it, it must recover from failures by itself, and since it is needed only for tests and the thesis defence, it must be possible to create and destroy it in minutes. The whole stack is therefore described in Terraform {cite:terraform}, using the community modules terraform-aws-modules {cite:tfmodules} for the VPC, load balancer, auto scaling group, S3 bucket, security groups and IAM instead of raw resources. Nothing is created by hand. One ~terraform apply~ creates 40 resources in the ~eu-central-1~ region and one ~terraform destroy~ removes them again."),
    h2("net", "Network and compute"),
    p("{fig:aws-infra} shows the deployed resources. A virtual private cloud (VPC) with the address range ~10.40.0.0/24~ has two public subnets in two availability zones (AZ), which are separate data centres of the region. The entry point is a Network Load Balancer (NLB) {cite:nlb} with two UDP listeners, on ports 7000 and 7001. Two listeners are needed because NAT classification requires two server ports that lead to the same machine. The NLB was chosen because it forwards raw UDP, preserves the client's source address and port all the way to the instance, provides a static address in each zone and checks the health of the real service. A single instance with an Elastic IP address would also keep the source address and would cost a little less. The load balancer was chosen because it replaces a broken instance without changing the address that the players use, and because its health check tests the UDP service itself."),
    p("Behind the load balancer, an auto scaling group (ASG) keeps exactly one ~t4g.small~ instance (ARM64 Graviton, Amazon Linux 2023) running. One instance is deliberate: lobbies and introductions live in memory, and two instances would split them. The group uses the load balancer's health check, so an instance that stops answering is replaced automatically. The instance's security group accepts traffic only from the load balancer's security group. There is no SSH access; administration goes through Session Manager of AWS Systems Manager (SSM), and the instance metadata service requires its version 2 (IMDSv2), which protects the instance's credentials against forged requests. The server runs as a sandboxed systemd unit with a dynamic user, a read-only system and a memory limit of 512 MB."),
    fig("aws-infra", "AWS infrastructure of the rendezvous service in eu-central-1"),
    h2("delivery", "Delivery, observability and cost"),
    p("Releases are delivered without logging in to the machine ({fig:delivery}). A deploy script builds the server for ~linux-arm64~, uploads the archive to an S3 storage bucket as ~releases/<sha>.tar.gz~, sets the SSM parameter ~/rendezvous/release~, a small value stored in AWS, to that commit and starts an *instance refresh*, which launches the new instance before terminating the old one. On boot, the new instance reads the pointer, downloads the release and starts the service, and the load balancer sends it traffic only after its health check passes. A rollback is the same script with an older commit. GitHub Actions runs the server tests, the NAT testbed, Terraform formatting, validation, tests and linting, and a boot test of the instance's start-up script on every pull request. It deploys from the main branch through a role that GitHub assumes with OpenID Connect (OIDC), so no long-lived AWS keys exist anywhere."),
    fig("delivery", "Delivery pipeline: from a commit to a healthy instance behind the load balancer"),
    p("The CloudWatch agent ships the server log to the log group ~/rendezvous/server~. Game clients send ~REPORT~ lines with their NAT type and the path to each peer. When a player presses *Send logs* in the options menu, the game also sends the measurements it has recorded, such as join times and round-trip times, and the results in Chapter {sec:eval} come from these lines. Because the stack runs only during test sessions, its cost is quoted per hour ({tab:cost}). The bandwidth of a relayed player at 30 Hz, in the worst case of 40 zombies, with inputs of about 90 bytes and state of about 1110 bytes per tick including the IP and UDP headers, is"),
    eq("relaybw", (M) => [M.sub([M.r("B")], [M.r("relay")]), M.r(" ≈ 30 · (90 + 1110) B/s ≈ 36 kB/s ≈ 130 MB/h,")]),
    p("so a session with three relayed players sends about 0.4 GB per hour out of AWS. Outbound traffic costs about $0.09 per GB, and the first 100 GB of every month are free, which covers about 250 hours of such sessions.", { noindent: true }),
    tab("cost", "Approximate hourly cost of the running stack (eu-central-1, USD)",
      ["Item", "Per hour", "Note"],
      [["Network Load Balancer", "$0.027", "plus a fraction of one capacity unit"],
       ["Public IPv4 (2 NLB nodes, 1 instance)", "$0.015", "$0.005 each"],
       ["EC2 t4g.small", "$0.019", "two instances briefly during a deploy"],
       ["EBS disk, CloudWatch Logs, S3, SSM", "≈ $0.001", "negligible at this volume"],
       ["**Total**", "**≈ $0.06–0.07**", "≈ $0.25 for a four-hour test evening"]],
      [5.6, 2.2, 6.4], ["l", "c", "l"]),

    h2("dist", "Distribution of the game"),
    p("To test with other players without asking them to install Unity, builds are distributed through itch.io. The command-line tool butler {cite:butler} uploads the build folder to a private project page. Only the differences from the previous version are uploaded, and testers download the new version through the same link. A release is a single script run, labelled with the date and the commit it was built from."),

    p("The measurements in Chapter {sec:eval} are collected the same way. Every copy of the game writes its NAT type, join times, round-trip times and migrations to a local file, and a *Send logs* button in the options menu sends that file to the server log, so testers do not have to find and send files themselves.", { noindent: false }),

    // =================================================================== 5
    h1("eval", "Testing and evaluation"),
    h2("unit", "Automated tests"),
    p("The server has 31 xUnit tests that run it over loopback UDP. They cover registration, forged senders, lobby ownership, introductions, relaying and its refusals, and the path selection of ~RelayLayer~, which is compiled from the same source file as in the game. The Terraform code is checked by an offline ~terraform test~ and by a boot test that runs the instance's real start-up script with systemd in an Amazon Linux 2023 container."),
    h2("testbed", "NAT testbed"),
    p("NAT traversal cannot be tested on one machine, because loopback traffic is never translated. The testbed therefore builds a small internet in Docker ({fig:nat-testbed}). The \"internet\" is a Docker network in the documentation range ~198.51.100.0/24~, which is never routed. The rendezvous server and three routers are attached to it, and every router has its own private network with one player behind it. The routers are real Linux NATs configured with ~iptables~: plain ~MASQUERADE~ keeps the source port and behaves like a cone NAT, and ~MASQUERADE --random-fully~ picks a random port for every destination and behaves like a symmetric NAT. The players are a headless .NET program compiled from the same LiteNetLib, ~RelayLayer~ and protocol files as the game. A pair of players passes only if its probes were answered, a LiteNetLib connection was established and 30 Hz game traffic arrived in both directions."),
    fig("nat-testbed", "Docker NAT testbed: one simulated internet, three routers, three players"),
    p("{tab:testbed} shows the results. All 36 directed pairs in six scenarios connected: 14 directly and 22 through the relay. Every pair that involves a symmetric NAT was relayed, as expected, and every pair of cone NATs connected directly, except in two scenarios."),
    tab("testbed", "Results of the NAT testbed (Alice hosts; pairs are counted in both directions)",
      ["Scenario", "Alice", "Bob", "Carol", "Pairs", "Paths"],
      [["all-cone", "cone", "cone", "cone", "6/6", "all direct"],
       ["joiner-symmetric", "cone", "sym.", "cone", "6/6", "pairs with Bob relayed"],
       ["host-symmetric", "sym.", "cone", "cone", "6/6", "pairs with Alice relayed"],
       ["all-symmetric", "sym.", "sym.", "sym.", "6/6", "all relayed"],
       ["same-nat (Bob, Carol)", "cone", "cone", "cone", "6/6", "Bob ↔ Carol relayed"],
       ["leaky-routers", "cone", "cone", "cone", "6/6", "all relayed"],
       ["**Total**", "", "", "", "**36/36**", "**14 direct, 22 relayed**"]],
      [3.7, 1.4, 1.4, 1.4, 1.5, 4.7], ["l", "c", "c", "c", "c", "l"]),
    p("The first is two players behind the same NAT, which does not support hairpinning. The second was found by accident. In the first version of the testbed the routers dropped unsolicited packets only when forwarding them, not when the packets were addressed to the router itself. Bob's first punch then reached Alice's router before Alice had sent anything, and the Linux connection tracking recorded it as an entry for the router's own port. When Alice's packet to Bob needed the same public port a moment later, that port was taken, so Linux translated it to a different one, and toward Bob a cone NAT suddenly behaved like a symmetric one. Real home routers drop such packets, and the testbed now does too by default. The faulty behaviour is kept as the *leaky-routers* scenario. It shows that classifying a NAT alone cannot predict whether punching will work, and it is the reason the relay decision is based on observation."),
    h2("local", "Host migration on one machine"),
    p("Host migration was tested with four instances on one computer: the host in the Unity editor and three built clients that add 0, 100 and 200 ms of artificial delay to their RTT probes. Closing the host process starts a reactive migration ({fig:ph-console}), and adding 400 ms to the host produces the proactive migration from {tab:example}. Some runs also used LiteNetLib's simulation of latency and packet loss. The measurement log of these tests contains seven crashes of the host, with two or three survivors, and three proactive handovers. Every time the survivors elected a single host and no session split. From the last heartbeat of the old host to the new host, play was interrupted for 5.9 to 8.7 s, with a median of 6.0 s: 5 s of the timeout and usually about 1 s of election. In two runs the election itself took 3.4 and 3.7 s. Earlier, these tests had exposed an election bug: with near-equal round-trip times every survivor chose a different candidate, and in two of four runs with simulated loss the rounds repeated without a host. Since later rounds use the lowest id, all runs have finished in one or two rounds. A host that freezes was tested by blocking its main thread. When it stayed frozen until after the election, the survivors elected a new host 0.7 to 0.8 s after noticing the silence, and the old host, once it ran again, saw all of them leave. When it resumed 0.4 s into the election, all three survivors cancelled the election and play continued with the old host."),
    ph("ph-console", "Console output of a survivor during migration: HOST TIMEOUT, mesh dial, Round 1 candidate, Election won 3/3, Host claim", 14, 6, "Log of a reactive host migration", "console capture"),
    h2("online", "Internet tests"),
    p("The internet tests used the released build and the AWS stack, in three settings. In the first, a desktop computer and a laptop were in the same home, behind one public address. In the second, the laptop was moved to a phone's mobile hotspot. In the third, two more players joined, and four players on four different networks played together. Every copy of the game records its NAT type, join times, round-trip times and migrations in a local file. The players sent these files to the server's log with a button in the options menu."),
    tab("networks", "Networks of the players in the internet tests",
      ["Player", "Internet connection", "Observed NAT type"],
      [["A", "home connection behind carrier-grade NAT", "cone"],
       ["B", "mobile hotspot of a phone", "symmetric"],
       ["C", "home Wi-Fi", "symmetric"],
       ["D", "mobile hotspot of a phone", "symmetric"],
       ["E", "{{[home connection, same provider as A]}}", "{{[cone / symmetric]}}"]],
      [2.2, 8.2, 4.2], ["c", "l", "c"]),
    p("{tab:networks} lists the networks. Player A is the desktop computer, and player B is the laptop of the first two settings. Player E is planned for a further test. Three of the first four use symmetric mapping. Being behind a carrier-grade NAT does not decide the matter by itself: player A is behind one and still keeps the same public port toward every destination, as RFC 6888 {cite:rfc6888} requires, while the home connection of player C does not. Four networks are far too few to say how common each type is. They do show why the relay is needed: every one of the six pairs in the four-player session had at least one symmetric side, so hole punching alone could not be expected to connect any of them."),
    tab("online", "Joining and latency over the internet: median (minimum–maximum)",
      ["Metric", "Direct", "Relayed at once", "Relayed after trying"],
      [["Situation", "{{[two cone NATs]}}", "a symmetric NAT on at least one side", "two cone NATs, same public address"],
       ["Accepted joins", "{{[N]}}", "9", "6"],
       ["From pressing Join to playing", "{{[X.X s]}}", "0.33 s (0.28–0.36)", "2.35 s (2.27–2.60)"],
       ["Round-trip time between players", "{{[XX ms]}}", "113 ms (83–150)", "–"],
       ["Round-trip time samples", "{{[N]}}", "126", "–"]],
      [4.6, 2.9, 3.9, 3.9], ["l", "c", "c", "c"]),
    p("The players pressed Join 20 times. The host accepted 15 joins and refused five because of a wrong password, and none failed because of the network. {tab:online} compares the cases. When one side is symmetric, the game knows in advance that punching will not work and uses the relay at once, so the join takes a third of a second. The two computers in the same home both have a cone NAT, so the game tried the direct path first. They share one public address, however, and their packets to that address were never answered. After 2 s without a reply the relay layer switched to the relay, which explains why this join took about 2 s longer. This is the same situation as the *same-nat* scenario of the testbed in {tab:testbed}."),
    tab("pairs", "Round-trip time between relayed players on different networks",
      ["Pair", "Samples", "Median", "Range"],
      [["A – D", "7", "83 ms", "83–86 ms"],
       ["A – B", "9", "102 ms", "100–115 ms"],
       ["A – C", "6", "106 ms", "101–111 ms"],
       ["B – D", "36", "110 ms", "104–123 ms"],
       ["C – D", "30", "113 ms", "104–132 ms"],
       ["B – C", "38", "126 ms", "112–150 ms"]],
      [3.2, 2.6, 3.0, 4.0], ["c", "c", "c", "c"]),
    p("{tab:pairs} shows the latency of every pair. A relayed packet travels from the sender to the server in Frankfurt and from there to the receiver, so the values depend on how far both players are from the server and not on how far they are from each other. Compared to a direct path, relaying adds about {{[XX ms]}} to the round-trip time. In play, the players did not notice any lag at about 100 ms, which the prediction and interpolation of Sections {sec:p2h} and {sec:h2p} are meant to hide. No proactive migration happened, as expected: the costs of the four players differed by far less than the factor of three in Equation {eq:proactive}."),
    tab("onlinemig", "Host migration over the internet, from noticing the loss to having a new host; a crashed host adds the 5 s timeout",
      ["How the host was lost", "Players before", "New host", "Other survivor"],
      [["Left from the menu", "3", "0.99 s", "1.06 s"],
       ["Left from the menu", "3", "0.94 s", "1.02 s"],
       ["Left from the menu", "2", "0.67 s", "–"],
       ["Left from the menu", "2", "0.58 s", "–"],
       ["Process killed", "{{[3–4]}}", "{{[X.X s]}}", "{{[X.X s]}}"]],
      [5.0, 3.2, 3.2, 3.6], ["l", "c", "c", "c"]),
    p("Host migration also worked when all players were relayed ({tab:onlinemig}). A host that leaves from the menu closes its connections, so the survivors notice the loss almost immediately, about 0.1 s after its last message. With three players, the next host was in place after less than one second, and the remaining player was connected to it after 1.02 s and 1.06 s. The players did not notice these changes during play. A host that crashes says nothing, and the survivors first have to wait for the host timeout of 5 s, as in Section {sec:local}."),
    h2("sectest", "Security tests"),
    p("The protections of Section {sec:security} were tested in two ways. The server tests send forged and malformed messages over loopback UDP. Without the game key the server stays silent; without the correct cookie nothing happens and the answer is never larger than the request; a cookie works only from the address it was issued to; a live lobby cannot be taken over by another endpoint; relaying is refused to and from unregistered addresses; and a flood of control messages from one address is limited. All 31 tests pass."),
    p("The host was tested with the small program mentioned in Section {sec:security}, which opens a connection to a password-protected lobby without joining it. Against the earlier version of the game it learned the host's player id, moved the host's character and made it fire, removed it from the game and took over the host role. Against the current version it had no effect, both with and without the game key. A copy of the game built with a different key is refused with the message *Different game version*. After these changes, host migration worked as before."),

    // =================================================================== 6
    h1("concl", "Conclusion"),
    p("This thesis has shown that a small cooperative game can stay peer-to-peer and still be played reliably over today's internet. A host-authoritative star with prediction, reconciliation and interpolation gives responsive controls with a single authority. Host migration through a temporary mesh and a majority election over reachable peers lets a session survive the loss of its host, and round-trip-time measurements smoothed with the Jacobson/Karels estimator choose a host that serves the whole group well, both after a failure and proactively. For internet play, a rendezvous service that classifies NATs, introduces players for hole punching and relays traffic when that fails made every tested pair of players connect, including pairs behind symmetric and carrier-grade NATs. Because the relay sits below LiteNetLib, none of the game code had to change. The service costs six to seven cents per hour and is created and destroyed by Terraform."),
    p("Three lessons stand out from the work. First, sharing one UDP socket for the game, the probes, the rendezvous protocol and the relay is what makes the introductions correct; every shortcut that opened a second socket broke them. Second, whether two players can punch through their NATs is better observed than predicted: the leaky-router scenario showed that a correctly classified cone NAT can still fail, and only the per-destination fallback in the relay layer handled that case without special code. Third, NAT traversal cannot be trusted until it has been tested against real address translation, and a small Docker testbed made that possible on every change instead of once before the defense."),
    p("The design also has limitations. The host is trusted by everyone, so a modified client acting as host could cheat; this is accepted for a cooperative game played in a private group. The relay runs in a single region, so players far from Frankfurt pay extra latency when they are relayed. A session is limited to four players, which keeps the host's uplink small but would have to be revisited for larger groups. A player whose network address changes during a game has to join again. Finally, a migration after a crash interrupts play for the length of the host timeout, a trade-off between quick recovery and false alarms on a briefly congested connection."),
    p("Several directions remain open. A relayed pair stays relayed even if a direct path becomes possible later, and periodic attempts to upgrade it would save relay bandwidth and latency. IPv6 needs no address translation and could be tried before IPv4. A single relay instance could be replaced by several relays assigned per lobby."),
    p("Encryption is the largest remaining step. Game traffic, including the lobby password, is currently sent in readable form, so anyone on the network path could read or change it. Commercial libraries protect against this: Valve's GameNetworkingSockets encrypts every packet with AES-GCM-256 and agrees on the keys with Curve25519 {cite:gns}. Encrypting the packets would be the simpler part here, because all of them already pass through the relay layer. The harder part is giving two players who have never met a key that nobody else knows, in a way that survives host migration, admits late joiners and also works on a LAN without a server. Unity's Relay service shows one possible answer: the service that sets up the connection also provides its encryption key {cite:unityrelay}. The rendezvous server could likewise create a random key for each lobby and give it to every player who joins, provided that the connection to the server is itself protected. Encryption would not stop a cheating player, whose own copy of the game holds the keys, so the host would still have to check every message it receives."),

    // =================================================================== 7
    h1("bib", "Bibliography"),
  ],

  bib: {
    rfc6888: "S. Perreault, I. Yamagata, S. Miyakawa, A. Nakagawa, H. Ashida. *Common Requirements for Carrier-Grade NATs (CGNs).* RFC 6888, IETF, 2013.",
    unity: "Unity Technologies. *Unity Manual.* URL: https://docs.unity3d.com/Manual/ (accessed December 2026)",
    litenetlib: "RevenantX. *LiteNetLib: lite reliable UDP library for .NET.* URL: https://github.com/RevenantX/LiteNetLib (accessed December 2026)",
    unitylifecycle: "Unity Technologies. *Order of execution for event functions.* Unity Manual. URL: https://docs.unity3d.com/Manual/execution-order.html (accessed December 2026)",
    rfc4787: "F. Audet, C. Jennings. *Network Address Translation (NAT) Behavioral Requirements for Unicast UDP.* RFC 4787, IETF, 2007.",
    ford: "B. Ford, P. Srisuresh, D. Kegel. *Peer-to-Peer Communication Across Network Address Translators.* USENIX Annual Technical Conference, 2005.",
    rfc5128: "P. Srisuresh, B. Ford, D. Kegel. *State of Peer-to-Peer (P2P) Communication across Network Address Translators (NATs).* RFC 5128, IETF, 2008.",
    halkes: "G. Halkes, J. Pouwelse. *UDP NAT and Firewall Puncturing in the Wild.* IFIP Networking, 2011.",
    libp2p: "ProbeLab. *Can libp2p punch through NATs? A large-scale measurement of DCUtR.* 2025. URL: https://probelab.io/blog/can-libp2p-punch-through-nats/ (accessed December 2026)",
    richter: "P. Richter et al. *A Multi-perspective Analysis of Carrier-Grade NAT Deployment.* ACM Internet Measurement Conference (IMC), 2016.",
    rfc8656: "T. Reddy, A. Johnston, P. Matthews, J. Rosenberg. *Traversal Using Relays around NAT (TURN).* RFC 8656, IETF, 2020.",
    tailscale: "D. Anderson. *How NAT traversal works.* Tailscale blog, 2020. URL: https://tailscale.com/blog/how-nat-traversal-works (accessed December 2026)",
    rfc5780: "D. MacDonald, B. Lowekamp. *NAT Behavior Discovery Using Session Traversal Utilities for NAT (STUN).* RFC 5780, IETF, 2010.",
    bernier: "Y. W. Bernier. *Latency Compensating Methods in Client/Server In-game Protocol Design and Optimization.* Game Developers Conference, 2001.",
    gambetta: "G. Gambetta. *Fast-Paced Multiplayer.* Article series. URL: https://www.gabrielgambetta.com/client-server-game-architecture.html (accessed December 2026)",
    fiedler: "G. Fiedler. *Fix Your Timestep!* 2004. URL: https://gafferongames.com/post/fix_your_timestep/ (accessed December 2026)",
    garcia: "H. Garcia-Molina. *Elections in a Distributed Computing System.* IEEE Transactions on Computers, C-31(1):48–59, 1982.",
    jacobson: "V. Jacobson. *Congestion Avoidance and Control.* ACM SIGCOMM, 1988.",
    rfc6298: "V. Paxson, M. Allman, J. Chu, M. Sargent. *Computing TCP's Retransmission Timer.* RFC 6298, IETF, 2011.",
    kurose: "J. F. Kurose, K. W. Ross. *Computer Networking: A Top-Down Approach,* 8th ed. Pearson, 2021.",
    terraform: "HashiCorp. *Terraform Documentation.* URL: https://developer.hashicorp.com/terraform/docs (accessed December 2026)",
    tfmodules: "Terraform AWS Modules. *terraform-aws-modules.* URL: https://github.com/terraform-aws-modules (accessed December 2026)",
    nlb: "Amazon Web Services. *What is a Network Load Balancer?* Elastic Load Balancing documentation. URL: https://docs.aws.amazon.com/elasticloadbalancing/latest/network/introduction.html (accessed December 2026)",
    gns: "Valve Software. *GameNetworkingSockets.* URL: https://github.com/ValveSoftware/GameNetworkingSockets (accessed December 2026)",
    unityrelay: "Unity Technologies. *DTLS encryption.* Unity Relay documentation. URL: https://docs.unity.com/en-us/relay/dtls-encryption (accessed December 2026)",
    rfc9000: "J. Iyengar, M. Thomson. *QUIC: A UDP-Based Multiplexed and Secure Transport.* RFC 9000, IETF, 2021.",
    valvequery: "Valve Developer Community. *Server queries.* URL: https://developer.valvesoftware.com/wiki/Server_queries (accessed December 2026)",
    butler: "itch.io. *butler: the itch.io command-line tool.* URL: https://itch.io/docs/butler/ (accessed December 2026)",
    rfc8445: "A. Keranen, C. Holmberg, J. Rosenberg. *Interactive Connectivity Establishment (ICE): A Protocol for Network Address Translator (NAT) Traversal.* RFC 8445, IETF, 2018.",
    rfc8489: "M. Petit-Huguenin, G. Salgueiro, J. Rosenberg, D. Wing, R. Mahy, P. Matthews. *Session Traversal Utilities for NAT (STUN).* RFC 8489, IETF, 2020.",
    rfc8831: "R. Jesup, S. Loreto, M. Tüxen. *WebRTC Data Channels.* RFC 8831, IETF, 2021.",
    unitywebrtc: "Unity Technologies. *WebRTC package: Data Channel.* URL: https://docs.unity3d.com/Packages/com.unity.webrtc@3.0/manual/datachannel.html (accessed December 2026)",
    steamsdr: "Valve Software. *Steam Datagram Relay.* Steamworks documentation. URL: https://partner.steamgames.com/doc/features/multiplayer/steamdatagramrelay (accessed December 2026)",
    eosp2p: "Epic Games. *NAT P2P Interface.* Epic Online Services documentation. URL: https://dev.epicgames.com/docs/game-services/p-2-p (accessed December 2026)",
    photonconn: "Exit Games. *Client Server Connection Process.* Photon Fusion 2 documentation. URL: https://doc.photonengine.com/fusion/current/manual/connection-and-matchmaking/connection-process (accessed December 2026)",
    photonhm: "Exit Games. *Host Migration.* Photon Fusion documentation. URL: https://doc.photonengine.com/fusion/v1/manual/host-migration (accessed December 2026)",
    unityhm: "Unity Technologies. *Host migration.* Netcode for Entities manual. URL: https://docs.unity3d.com/Packages/com.unity.netcode@1.5/manual/host-migration/host-migration-intro.html (accessed December 2026)",
    paxos: "L. Lamport. *The Part-Time Parliament.* ACM Transactions on Computer Systems, 16(2):133–169, 1998.",
    raft: "D. Ongaro, J. Ousterhout. *In Search of an Understandable Consensus Algorithm.* USENIX Annual Technical Conference, 2014.",
    rossow: "C. Rossow. *Amplification Hell: Revisiting Network Protocols for DDoS Abuse.* Network and Distributed System Security Symposium (NDSS), 2014.",
    rfc6347: "E. Rescorla, N. Modadugu. *Datagram Transport Layer Security Version 1.2.* RFC 6347, IETF, 2012.",
  },
};
