# 5. Testing, evaluation and the defense demo

## 5.1 NAT testbed (`Tools/NatTestbed`)

You cannot test NAT traversal on one machine: loopback has no NAT. The testbed builds a small
internet in Docker:

```
internet 198.51.100.0/24  (TEST-NET-2: public-looking, never routed)
  rendezvous server .10
  router-a .2 ── 10.0.1.0/24 ── Alice (host)
  router-b .3 ── 10.0.2.0/24 ── Bob   (joiner)   [+ Carol in the same-NAT scenario]
  router-c .4 ── 10.0.3.0/24 ── Carol (joiner)
```

- **Routers** are real Linux NATs (`iptables`), each in one of two modes:
  - **cone:** `MASQUERADE`, which keeps the source port. This gives endpoint-independent mapping with port-restricted filtering, like most home routers and RFC-compliant CGNs.
  - **symmetric:** `MASQUERADE --random-fully`, a new random public port per destination, like strict carrier CGNs.
  
  Both routers drop unsolicited inbound traffic, and neither hairpins.
- **Peers** are a headless .NET program compiled from the *same* `LiteNetLib`, `RelayLayer.cs` and `OnlineProtocol.cs` files as the game. It reproduces the traffic that matters:
  - lobby join through the server (JOIN/PUNCH);
  - a host-distributed roster of public endpoints;
  - **all-pairs connectionless pings** (like `HostQualityMonitor`);
  - **client-to-client mesh dials** (like `DialSurvivors` during host migration);
  - 30 Hz game traffic.
- **A pair passes** only if pings were answered, a LiteNetLib connection was established, *and* game packets arrived.

Run it with `Tools/NatTestbed/run-scenarios.sh` (requires Docker). CI runs it on every PR.

## 5.2 Results

| Scenario | Alice (host) | Bob | Carol | Pairs OK | Paths |
|---|---|---|---|---|---|
| all-cone | cone | cone | cone | **6/6** | all **Direct** |
| joiner-symmetric | cone | **symmetric** | cone | **6/6** | Alice↔Carol Direct; every pair with Bob Relayed |
| host-symmetric | **symmetric** | cone | cone | **6/6** | Bob↔Carol Direct; every pair with Alice Relayed |
| all-symmetric | symmetric | symmetric | symmetric | **6/6** | all Relayed |
| same-nat (Bob and Carol behind one NAT, no hairpin) | cone | cone | cone | **6/6** | Bob↔Carol Relayed, others Direct |
| leaky-routers (routers *accept* unsolicited packets) | cone | cone | cone | **6/6** | all Relayed (punching silently broken, fallback rescued it) |

**36/36 peer pairs connected.** Each was connected over the path theory predicts.

## 5.3 A finding worth a section of its own: the "leaky router" failure

The first testbed run had routers that dropped unsolicited traffic only in the FORWARD chain, not
for packets addressed to the router itself. **Punching between two cone NATs then failed.** The
mechanism:
1. Bob's first packet reaches Alice's router before Alice has sent anything to Bob.
2. The packet is addressed to the router itself, and INPUT accepts it, so conntrack *confirms* an entry `Bob → router:43136`.
3. Alice's own packet to Bob now needs the source NAT `router:43136`, but that tuple is already taken by step 2, so Linux SNATs it to a **different port**.
4. Towards Bob, a cone NAT now behaves like a symmetric one. Bob's NAT drops the packets from the unexpected port.

Real home routers drop unsolicited WAN input (OpenWrt's default zone policy, for example). A
dropped packet's conntrack entry is never confirmed, so the problem disappears. The testbed now
models that by default and keeps `INPUT_POLICY=accept` as the "leaky-routers" scenario.

This is a textbook example of why NAT classification alone cannot predict reachability, and why the
**per-pair fallback is based on observed behaviour** (no reply within 2 s) rather than on the NAT
type.

## 5.4 Testing the Unity build

1. **Compile:** open the project in Unity 6000.3. The new scripts are in `Assets/Scripts/Networking/Online/`. They compile cleanly (Unity 6000.3.21f1, 2026-12).
2. **LAN regression** (`rendezvousHost` empty): run the existing 4-instance demo (`claude/demo-4-instances.bat`). Everything must behave exactly as before, because `RelayLayer` is a no-op without a server.
3. **Local online smoke test:** run the server locally:
   ```bash
   docker run --rm -p 7000-7001:7000-7001/udp nat-testbed:latest dotnet /app/server/Rendezvous.dll
   ```
   Start two builds with `-rendezvous 127.0.0.1`, host in one, and check that the other lists it and joins. On one PC or LAN the lobby is listed once, with the LAN tag; the server's status page shows that it is also registered online. Loopback and LAN addresses never use the relay (it could not reach them anyway), so this tests the lobby flow, not NAT traversal.
4. **Real internet:** deploy (03 §3.8), then test with players on different networks:
   - home broadband vs. home broadband: expect **Direct**;
   - **phone hotspot** (mobile CGNAT, often symmetric): expect **Relayed** for that player;
   - two players on the same home Wi-Fi joining through the online lobby: Direct if the router hairpins, otherwise Relayed.
   
   The scoreboard (hold Tab) shows your NAT type and Direct/Relayed per peer. The server dashboard shows the same live.

## 5.5 Collecting evaluation data

**Main source: `metrics.log` on each player's PC.** The game appends one line per event and sends nothing by itself.
The player presses **Options → Send logs**, and the whole file goes to the server's log. This also works after Direct games,
because every player stays connected to the server. The file itself is here, and has no IP addresses:

```
%USERPROFILE%\AppData\LocalLow\DefaultCompany\2D Zombie p2p\metrics.log
```

| Line | Meaning |
|---|---|
| `nat type=cone\|symmetric forcerelay=0\|1` | NAT class from the lobby server's two ports |
| `join ok=1 ms=…` / `join ok=0 ms=… reason="…"` | from pressing Join to being accepted or refused |
| `rtt peer="…" host=0\|1 path=Direct\|Relayed\|LAN ms=…` | every 10 s per player, smoothed round trip including up to a frame at each end |
| `migration role=client\|new-host silent=… ms=…` | host lost: `silent` is the time since its last heartbeat (sent every 200 ms) when we noticed, `ms` from noticing to having a new host. The players' total interruption is about `silent + ms` |
| `handover role=…` | a live host was replaced by a closer one (no interruption) |

Every line starts with a UTC time and `me="<player name>"`.

**Reading what players sent.** The file arrives as `REPORT <ip:port> player=<id> log 3/85 <line> | <line> ...`. Everything is sent
twice, because UDP can lose messages, and pressing the button again sends it all again, so drop the doubles:

```
aws logs filter-log-events --log-group-name /rendezvous/server --filter-pattern '" log "' --query 'events[].[message]' --output text \
  | sed -nE 's/^.* log [0-9]+\/[0-9]+ //p' | sed -E 's/ \| (20[0-9]{2}-)/\n\1/g' | sort -u
```

Save the whole log **before** `terraform destroy`, which deletes the log group with the stack:
`aws-vault exec personal -- scripts/save-logs.sh` writes it to `server-logs/` (ignored by git: it holds IP addresses).

**Direct vs. relayed on the same two PCs:** play once normally, then start one copy with `-forcerelay 1` and join again.

**Second source: `REPORT` lines on the server** (NAT class and path decisions only).

Every client reports its NAT class and each path decision (`REPORT` lines). In CloudWatch Logs
Insights:

```
fields @timestamp, @message
| filter @message like /REPORT/ and @message like /kind=/
| parse @message /kind=(?<kind>\w+)/
| stats count() by kind
```

```
fields @message
| filter @message like /REPORT/ and @message like /nat=/
| parse @message /nat=(?<nat>\d)/
| stats count() by nat
```

Comparing the direct/relayed ratio from real play sessions against the literature (≈ 70–82%
punchable, §1.4) makes a good evaluation chapter.

## 5.6 Defense demo script (about 5 minutes)

**Before:**
1. `terraform apply` the morning of the defense, then `scripts/deploy-server.sh`. The first deploy scales the ASG from 0 to 1, and the service is reachable once the NLB health check passes (about 1 minute after launch).
2. Open CloudWatch Logs Insights on `/rendezvous/server` and the status page (SSM port-forward to :8080, 03 §3.8).
3. Have three machines ready: laptop on venue Wi-Fi, laptop on a **phone hotspot**, and a friend at home connecting remotely.

**Live:**
1. **"The problem."** Show the WELCOME line: each player sees its public address, and they are behind different NATs (two cone, one symmetric on the hotspot).
2. **Host and join.** The host appears as `[ONLINE]` on the others. Joining shows *Direct* between the two cone players.
3. **"The hard case."** The hotspot player joins and shows *Relayed*. On the dashboard, relay bytes start moving and the pie shows one symmetric client.
4. **Host migration still works.** Close the host. The survivors elect a new host over the already-punched (or relayed) mesh, and the new host's lobby appears on the server within 2 s.
5. **Testbed slide.** The results table from §5.2, including the leaky-router story.

**After:** `terraform destroy`. Nothing in the stack is protected against deletion by default (`enable_deletion_protection = false`).
