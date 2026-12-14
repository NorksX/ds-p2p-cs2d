# 2. Architecture: rendezvous, hole punching, transparent relay

## 2.1 Design goals
1. **Keep the P2P game as it is.** The host is authoritative, the topology is a star, and elections run over a temporary mesh. No dedicated game server.
2. **Direct whenever possible, relayed only when necessary**, chosen per peer pair and automatically.
3. **Invisible to game code.** Roster, RTT probing, election and migration must not know whether a pair is relayed.
4. **One small, cheap, explainable server.**

## 2.2 Overview

```mermaid
flowchart LR
  subgraph AWS["AWS (eu-central-1)"]
    RDV["Rendezvous server<br/>UDP 7000: lobby, introductions, relay<br/>UDP 7001: NAT probe"]
  end
  A["Host (cone NAT)"] -- "HELLO/HOST every 2–5 s" --> RDV
  B["Player B (cone NAT)"] -- "HELLO, LIST, JOIN" --> RDV
  C["Player C (symmetric NAT)"] -- "HELLO + relayed game traffic" --> RDV
  A <== "direct UDP (hole punched)" ==> B
  A <-. "relayed via RDV" .-> C
  B <-. "relayed via RDV" .-> C
```

**Every message to the server is sent from the game's own socket.** That is the key point. The
server therefore sees each player's real NAT mapping, the same one the game traffic uses, and
that `public ip:port` becomes the player's single identity everywhere: the lobby list, the roster,
RTT probes, migration dials and relay headers.

## 2.3 Components

| Component | Where | Lines | Role |
|---|---|---|---|
| `OnlineProtocol.cs` | shared (Unity, server, testbed) | ~60 | Message tags, relay header layout |
| `RelayLayer.cs` | shared | ~275 | LiteNetLib `PacketLayerBase`: per-endpoint path state, transparent wrap/unwrap |
| `OnlineLobby.cs` | Unity | ~400 | Registration, NAT classification, lobby advertise/list/join, punch on request |
| `Server/Rendezvous` | AWS | ~620 | Lobby registry, introductions, NAT probe, relay, rate limits, metrics, status page |
| `NetworkManager.cs` changes | Unity | ~45 lines | Wire in the layer, keep one socket alive, advertise *observed* ports in the roster |

The server compiles the **same** `LiteNetLib` and `OnlineProtocol.cs` sources as the game, so the
wire format cannot drift.

## 2.4 Protocol

All control messages are LiteNetLib **unconnected messages**: one property byte `0x08` followed by
a `NetDataWriter` body whose first field is a string tag.

| Tag | Direction | Body | Purpose |
|---|---|---|---|
| `HELLO` | client → server, every 5 s | playerId, natType, timestamp | Registration + keepalive (CGNAT mappings can expire after 10–35 s idle) |
| `WELCOME` | server → client | your ip, your port, the HELLO's timestamp | "This is how I see you" (STUN-like); the echoed timestamp gives the client its RTT to the server |
| `COOKIE` | server → client | cookie | Sent instead of acting on a message that has no valid cookie yet. After its tag, every client message carries the game key and the cookie (§2.10) |
| `PROBE` → `PROBED` | client ↔ server **port 7001** | your port | NAT classification (§2.5) |
| `HOST` | host → server, every 2 s | lobbyId, name, players, max, natType, host name, has password, seconds running, host RTT | Advertise a lobby (soft state, expires after 10 s) |
| `UNHOST` | host → server | lobbyId | Withdraw |
| `LIST` → `LOBBIES` | client ↔ server | lobby list: the `HOST` fields + host public endpoint | Server browser. The password itself never reaches the server, only the flag. Ping is estimated as client↔server RTT + host↔server RTT |
| `JOIN` | client → server | lobbyId | Ask to be introduced |
| `PUNCH` | server → host | joiner ip, port, natType | "Start sending to this joiner" |
| `JOINING` | server → client | host ip, port, natType | "Dial the host now" |
| `REPORT` | client → server | free text (`nat=…`, `path peer=… kind=…`) | Evaluation data → CloudWatch |
| `NORELAY` | server → client | peer ip, port | "That peer is not registered, I won't relay to it". The client marks it direct-only (e.g. a host joined by typing its address) |
| `HEALTH` → `HEALTHY` | server ↔ itself (loopback only) | — | End-to-end self-probe behind the load balancer's `/healthz` check |

**Relay frame** (not a LiteNetLib packet): `[0xFE][IPv4 ×4][port, big-endian ×2][original LiteNetLib packet]`.
`0xFE` has low bits `0x1E`, which is not a valid LiteNetLib packet property, so a frame can never
be mistaken for game traffic.

## 2.5 NAT classification

The client sends `HELLO` to port 7000 and `PROBE` to port 7001 **from the same socket**:
- **Same public port in both replies:** the NAT reuses one mapping per socket (EIM). The NAT is punchable, so try direct.
- **Different ports:** per-destination mapping (symmetric). Peers would see yet another port, so `RelayLayer.ForceRelay = true` and everything goes through the relay from the first packet.

This is the RFC 5780 "mapping behaviour" test, reduced to what we need. **Limitation:** with one
server IP it detects *port*-dependent mapping, not purely *address*-dependent mapping, which needs
a second IP and is rare. Even when that case is missed, the automatic fallback (§2.7) still
catches it, just about 2 s later.

## 2.6 Joining a lobby

```mermaid
sequenceDiagram
  participant B as Joiner (game socket)
  participant S as Rendezvous server
  participant H as Host (game socket)
  H->>S: HOST lobby, … (every 2 s, from the host's game socket)
  B->>S: LIST
  S-->>B: LOBBIES [lobby, host public ip:port, host NAT]
  B->>S: JOIN lobby
  S->>H: PUNCH joiner public ip:port
  S-->>B: JOINING host public ip:port
  par
    H->>B: CS2D_PUNCH ×6 (opens H's NAT for B)
  and
    B->>H: LiteNetLib ConnectRequest every 0.5 s (opens B's NAT for H)
  end
  Note over B,H: first packets may be dropped; once both NATs have an<br/>entry for the other side, packets flow → path = Direct
  H-->>B: ConnectAccept → JoinLobbyRequest/Response, roster …
```

From here the **existing game code** takes over unchanged. The joiner calls `JoinLobby(hostIp, hostPort)`,
reusing the already-registered socket. Calling `Start()` again would bind a new port and throw the
mapping away, which is one of the bugs fixed.

## 2.7 The transparent relay (`RelayLayer`)

LiteNetLib passes every outgoing and incoming datagram through an optional `PacketLayerBase`,
which may change the bytes **and the endpoint**. `RelayLayer` keeps a small state machine per
remote public endpoint:

```mermaid
stateDiagram-v2
  [*] --> Pending: first packet sent to E
  Pending --> Direct: any packet received from E
  Pending --> Relayed: more than 4 sends and ≥ 2 s, nothing received
  Pending --> Relayed: a relay frame from E arrives (peer chose relay)
  Pending --> Pending: server answers NORELAY (E is direct-only)
  [*] --> Relayed: our NAT is symmetric (ForceRelay) or E's NAT is (MarkRelayed)
  Direct --> [*]: socket stopped
  Relayed --> [*]: socket stopped
```

- **Outbound to a Relayed endpoint E:** the payload is shifted right by 7 bytes, the header `[0xFE][E]` is written, and the packet is sent to the server instead.
- **Server:** reads E, checks that both sender and E are registered and that the sender is within its rate limit, **rewrites the header to the sender's public endpoint**, and forwards to E.
- **Attempts age out:** after 5 s with no sends to E, the counters reset, so a joiner returning minutes later gets a fresh chance at a direct path.
- **Unregistered peer:** if E is not registered with the server, the server answers `NORELAY` instead of forwarding. The client then never relays to E. This keeps a symmetric-NAT player able to connect directly to a host joined by address.
- **Inbound frame from the server:** the header is stripped and the packet is handed to LiteNetLib *as if it came from the sender's public endpoint*. That peer is marked Relayed too, so both directions agree.

The consequences are what make this design work for this game:
- Every player has **one identity endpoint**, whether reached directly or through the relay. `NetPeer`, the roster's `ipAddress:listenPort`, `IsKnownRosterEndpoint`, the RTT probes and `DialSurvivors` all keep working unmodified.
- RTT measured over a relayed path *includes the detour through Frankfurt*. The host election therefore naturally prefers hosts that are reachable directly. No extra code is needed; it is just the right metric.
- The relay is stateless per pair. There are no allocations and no TURN-style permissions. The server only needs its registration table.

Rejected alternative: a port-pair relay (allocate `relay:Pa` ↔ `relay:Pb` per pair) needs no client
code, but each player then has a **different address per viewer**. That breaks the roster, which
broadcasts one endpoint per player, and every endpoint-based lookup in `NetworkManager`.

## 2.8 Client ↔ client pairs need no server help

After a join, the host's roster carries every player's public endpoint, and `HostQualityMonitor`
makes **every peer ping every other peer** every few seconds over the game socket. Two peers
pinging each other *is* simultaneous hole punching. So client↔client paths form by themselves,
and the relay layer silently takes over the pairs that cannot punch. When a host election builds
the mesh, the paths already exist.

## 2.9 Changes to existing game code (complete list)

| File | Change | Why |
|---|---|---|
| `NetworkManager.Awake` | `new NetManager(this, relayLayer)`, add `OnlineLobby` component | Install the layer (a no-op until a server is configured) |
| `NetworkManager.RebuildRoster` | Use `netPeer.Port` instead of the self-reported `listenPort` | Behind NAT the local port is meaningless to others; the observed port is the public mapping. On a LAN both are equal |
| `NetworkManager.HandleSessionRoster` | Patch the host's **port** too, not just its IP | Same reason, for the host entry |
| `NetworkManager.JoinLobby` / `HostLobby` | `EnsureSocketRunning()` / stop before re-binding | Keep the registered socket (and its mapping) |
| `NetworkManager.StopSocket` | `relayLayer.Reset()` after `Stop()` | A new socket means new mappings, so forget all paths |
| `NetworkManager.OnNetworkReceiveUnconnected` | Offer packets to `OnlineLobby` first | Server replies use the same socket |
| `NetworkConfig` | `rendezvousHost`, `rendezvousPort` (+ CLI `-rendezvous host[:port]`) | Empty means LAN-only, behaving exactly as before |
| `GameSession` | One small API for the menus (host, list, join, leave, scoreboard) over `NetworkManager`, `LanDiscovery` and `OnlineLobby` | The UI does not touch networking internals |
| `JoinGameScreen` | Online lobbies listed next to LAN ones; joining goes through `OnlineLobby.Join` | UI |
| `ScoreboardView` (hold Tab) | Public endpoint, NAT type, and ping and Direct/Relayed per peer | Demo visibility |

## 2.10 Server design notes
- **Soft state only.** Lobbies and registrations are refreshed every 2–5 s and expire after 10–60 s, like DNS TTLs or SIP registrations. A restarted or replaced server is fully repopulated within about 5 s, so no database is needed and none is used.
- **Abuse resistance.** A UDP service that answers spoofable requests can be used for reflection:
  - the relay forwards only between registered endpoints, with a 256 KB/s per-sender token bucket;
  - control messages are rate-limited per source IP (20/s, burst 40);
  - LIST replies are capped at 20 lobbies and 1200 bytes;
  - **a live lobby belongs to the endpoint that opened it.** `HOST` or `UNHOST` for that lobby id from any other endpoint is ignored (`HostRejected`). Otherwise anyone who read the id from `LIST` could take the lobby over and have joiners punch towards them. Host migration is unaffected: a migrated host advertises a new lobby under its own id.

- **Return-routability check (cookie).** UDP senders can be forged. Without a check, a forged `LIST` would send up to 1.2 KB to a victim (about 100× amplification), a forged `HELLO` would register the victim as a relay target, and a forged `JOIN` would make a host punch at it.
  - The server acts on a control message only if it carries the cookie issued for that exact ip:port. Otherwise it answers with a `COOKIE` message, or not at all if that would be bigger than the request, and does nothing else.
  - The cookie is an HMAC-SHA256 of the sender's ip:port under a secret made at start-up, cut to 8 bytes. Only the real owner of the address receives it, and the server stores nothing per sender. This is the idea behind QUIC's Retry, the DTLS cookie and the challenge in Valve's server queries (A2S_INFO, December 2020).
  - The check comes before the rate limit, so forged packets can neither fill the server's tables nor use up a real player's allowance.
  - It costs one extra round trip at first contact. After a server restart or a changed public port, the next `HELLO` fetches a new cookie.
  - `PROBE` has no cookie check, because behind a symmetric NAT port 7001 sees another endpoint than the one the cookie belongs to. `PROBED` is simply never bigger than the request.
  - Relay frames are not covered: someone who forges a registered player's address can still have a frame forwarded to another registered player, at no gain (1:1) and within the rate limit.
- **Game key.** `OnlineProtocol.GameKey` is the same constant in every copy of the game and in the server.
  - The server ignores control messages and probes without it and does not answer at all, so somebody scanning for open ports learns nothing.
  - Players need it to connect to each other and to get an answer to an RTT probe (that answer names every player). A copy with another key is refused with "Different game version".
  - It is a safety net and not a secret: it is readable in the game files and in the repository. The cookie, the password and the rules below do not depend on it.
- **Who may say what (in the game, not the server).** Anyone can open a connection to a host: `LIST` gives its address and `JOIN` makes it punch. Until 2026-12-14 the host handled messages before the password check, so a stranger could move players, remove them or claim the host role; this was reproduced with a small test program against a password-protected lobby. Now every message between players passes `NetworkManager.MaySend`:
  - a connection that has not joined may only ask to join, which checks the password;
  - players send input, candidacies and host claims only for themselves, and nobody joins under an id that is in use;
  - only the current host sends world state, the roster, scores and departures;
  - a host steps down only for a claimant it voted for, or for a rival winner within 10 s of its own claim;
  - a message that cannot be parsed is dropped and, on the host, ends the connection.

  The host itself is still trusted by everyone (§2.11).
- **Monotonic time.** Every timeout and rate limit uses `Stopwatch`, never the wall clock. A clock step (NTP, VM resync) would otherwise make every player look idle at once, and the relay would answer `NORELAY` to registered peers. This was found in the NAT testbed when the Docker VM clock jumped 16 minutes mid-run.
- **Status page** on `127.0.0.1:8080`, reached only through an SSM port-forwarding session.
- **Metrics:** the server can emit CloudWatch EMF lines over UDP to a local CloudWatch agent (`RDV_EMF_*`), with no SDK and no credentials in the process. This is not enabled in the current stack (03 §3.6).

## 2.11 Known limitations / future work
- **No upgrade path.** A relayed pair is never upgraded back to direct within a session.
- **Same-LAN players via the online lobby** use hairpinning or, failing that, the relay. LAN discovery still finds them directly.
- **No IPv6 path** yet. It would be a cheap first rung for dual-stack players.
- **Single server.** Scaling out would need lobby-sharded relays, because both peers of a pair must use the same relay.
- **The host is trusted.** A modified copy of the game that hosts can cheat, as in any game without a dedicated server. Accepted for a game among friends.
- **Lobby spam.** One player can open any number of lobbies, and `LIST` shows only 20. Accepted: it is a nuisance, and a limit per address would also hit players who share one.
- **Encryption.** Everything is sent in readable form today: game state, server messages and the lobby password.
  - Other games and libraries: Valve's GameNetworkingSockets encrypts every packet (AES-GCM-256, keys agreed with Curve25519; [README](https://github.com/ValveSoftware/GameNetworkingSockets/blob/master/README.md)). Unity's Relay offers DTLS, with the key supplied by the service that sets up the connection ([docs](https://docs.unity.com/en-us/relay/dtls-encryption)).
  - Encrypting the packets is the easy part: they all pass through `RelayLayer`, and the relay only needs the 7-byte header in readable form.
  - Sharing the keys is the hard part: two strangers need a key nobody else can see, it must survive host migration and late joiners, and LAN games have no server to help.
  - Likely design: the rendezvous server creates a random key per lobby and gives it to each player who joins, over a protected connection to the server.
  - It would not stop a cheating player, whose own copy of the game holds the keys.
