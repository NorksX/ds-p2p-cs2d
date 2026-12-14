# Thesis work: status and index (updated 2026-12-13)

The work is on branch `testing`. It now compiles and runs on the Windows PC. The AWS stack was deployed once to verify it and then destroyed. **Nothing is running.**

## Documents
| # | Document | Contents |
|---|---|---|
| 01 | [Research](01-RESEARCH.md) | NAT/CGNAT behaviour, punching success rates, existing solutions, what AWS offers |
| 02 | [Architecture](02-ARCHITECTURE.md) | Protocol, NAT classification, join sequence, transparent relay, all game-code changes |
| 03 | [AWS infrastructure](03-AWS-INFRASTRUCTURE.md) | NLB + one-instance ASG on terraform-aws-modules, rationale, live verification, optional hardening, runbook |
| — | [Architecture diagram](ds-p2p-cs2d_arch_diagram.drawio.xml) | Two pages: runtime path, delivery & operations ([PNG 1](img/arch-runtime.png), [PNG 2](img/arch-operations.png)) |
| 04 | [Cost](04-COST.md) | ≈ $0.07/hour while applied (applied per session, then destroyed) |
| 05 | [Testing and demo](05-TESTING-AND-DEMO.md) | NAT testbed + results (36/36 pairs), the leaky-router finding, Unity test plan, defense script |

## Decisions log
- **Relay fallback is acceptable.** Direct is tried first (user, 2026-11-15).
- **No Lightsail.** Every AWS resource is explicitly provisioned in Terraform (user, 2026-11-15).
- **Cost is not a constraint** (2026-11-16): the stack runs only for a few hours at a time. Docs are in English.
- **Simplify (2026-11-27):** "the simpler it can be while functional the better".
  - The hardened design (private subnets, VPC endpoints, KMS, flow logs, alarms, Elastic IPs) is dropped. It is listed as optional hardening in 03 §3.6.
  - Terraform uses **terraform-aws-modules** instead of hand-written resources.
- **Region:** eu-central-1 (Frankfurt), the closest large region for players in Eastern Europe.

## Done and verified
- **Server (.NET 8):** 31 xUnit tests pass (protocol over loopback UDP, lobby ownership, plus `RelayLayer` path selection).
- **NAT testbed:** all 6 scenarios pass (36/36 peer pairs), with the expected Direct/Relayed paths. Last rerun 2026-12-13, after the lobby messages gained fields. Two server fixes came out of earlier runs:
  - lobby ownership: only the endpoint that opened a lobby may update or close it;
  - timeouts on a monotonic clock: a Docker VM clock jump had caused spurious `NORELAY` replies.
- **Terraform:**
  - `fmt`, `validate` and `tflint` are clean;
  - `terraform test` passes 7 runs offline with a mocked provider;
  - the **boot test** runs the real rendered user data in an Amazon Linux 2023 container under real systemd, with `aws` and `dnf` stubbed. The service runs as a dynamic user, `/healthz` returns 200, HELLO is answered with WELCOME, and the log is written.
- **Live deployment (eu-central-1, then destroyed):**
  - NLB target healthy about 1 min after launch;
  - HELLO and PROBE answered over the internet with the real public endpoint;
  - relay between two clients works;
  - logs reach CloudWatch;
  - the instance is unreachable except through the NLB;
  - all resources removed afterwards. Details in 03 §3.5.
- **CI workflow and scripts:** `actionlint` and `shellcheck` are clean.
- **Unity (2026-12-13, Windows, 6000.3.21f1):** compiles without errors. Tested with up to 5 copies of a development build on one PC, some with a local lobby server:
  - joining with and without a password, wrong password, full lobby, LAN list, online list;
  - kills and deaths match on every copy, including a late joiner;
  - host killed and host leaving with 3+ players: the rest continue, and lobby name, password, running time and scores survive;
  - the migrated lobby is registered again on the lobby server;
  - leaving, then hosting or joining again without a restart;
  - proactive (RTT-based) migration with four copies and simulated latency: the nearest player takes over while the old host stays in the game;
  - options survive a restart;
  - host killed with four copies at about 280 ms RTT and 10 % packet loss (LiteNetLib's simulation). This exposed an election bug:
    with near-equal RTTs each survivor chose a different candidate, so rounds repeated without a host (2 of 4 runs). Since the fix
    (round 1 by RTT, later rounds by lowest id, and a wait for survivors still connecting) 5 of 5 runs finished, in 1 or 2 rounds.
- **`metrics.log`:** the game writes NAT type, join time, RTT per player and path, and migration time to a local file.
  **Options → Send logs** puts that file into the server's log (05 §5.5).
- **The game over the real internet (2026-12-15):** up to 4 players on 4 networks (one cone, three symmetric), all relayed.
  - 20 join attempts: 15 accepted, 5 refused for a wrong password, none failed because of the network;
  - join 0.33 s when one side is symmetric, 2.35 s when direct is tried first (two PCs behind one public address);
  - RTT between relayed players on different networks: median 113 ms (83–150 ms, 126 samples);
  - host left from the menu: new host after 0.58–0.99 s, with 2 or 3 players.
- **Deploying from Windows:** shell scripts and the EC2 user data are pinned to LF line endings, and the deploy script keeps the SSM
  parameter name intact in Git Bash. Both would have broken a deploy from a Windows checkout. `terraform test` passes there.

## Not yet verified
- **A direct connection over the internet:** it needs two cone NATs on different networks.
- **A host killed over the internet** (not leaving from the menu), with 3 or more players.
- **The GitHub workflow has not run.** It needs the repo pushed and the variables set (03 §3.8).

## Next steps
1. Test with a player whose NAT is cone, once normally and once with `-forcerelay 1`, to compare direct and relayed.
2. Kill the host online with at least 3 players.
3. Optional improvements (02 §2.11):
   - upgrading a relayed path back to direct;
   - IPv6 path;
   - encryption, with a key per lobby handed out by the server;
   - lobby-sharded relays.

## Repository map (new or changed)
```
Assets/Scripts/Networking/Online/   OnlineProtocol.cs, RelayLayer.cs (shared), OnlineLobby.cs (Unity)
Assets/Scripts/Networking/          NetworkManager.cs, NetworkConfig.cs, LanDiscovery.cs (small edits); GameSession.cs (API for the UI), ScoreBoard.cs
Assets/Scripts/UI/, Assets/UI/      menus, HUD and scoreboard (UI Toolkit)
Assets/Scripts/Visuals/, Assets/Art/ pixel art and effects; Aseprite sources in ArtSource/
Server/Rendezvous/                  the server (.NET 8 console app)
Server/Rendezvous.Tests/            xUnit tests (server + RelayLayer)
Tools/NatTestbed/                   Docker NAT testbed + headless peer
infra/                              Terraform (terraform-aws-modules): VPC, NLB, ASG, S3 + SSM release, CloudWatch Logs, IAM/OIDC
infra/tests/                        offline terraform test + AL2023 systemd boot test
scripts/deploy-server.sh            build, upload, point; first deploy scales 0→1, later deploys refresh (or roll back)
.github/workflows/rendezvous.yml    server tests, NAT testbed, Terraform checks; main: OIDC deploy
docs/thesis/                        these documents, the diagram (+ img/ PNGs, tools/ generator)
```
