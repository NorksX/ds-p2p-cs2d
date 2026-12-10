# Thesis work: status and index (updated 2026-12-10)

The work is on branch `testing`, pushed to GitHub, and will be tested next on the Windows PC (see `CLAUDE.md`
in the repo root). The AWS stack was deployed once to verify it and then destroyed. **Nothing is running.**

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
- **Server (.NET 8):** 24 xUnit tests pass (protocol over loopback UDP, lobby ownership, plus `RelayLayer` path selection).
- **NAT testbed:** all 6 scenarios pass (36/36 peer pairs), with the expected Direct/Relayed paths. Last rerun 2026-11-27, after two server fixes:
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
- **Unity:** `.meta` files added for the new `Online/` scripts. All edited Unity files parse as C# 9 (syntax only).

## Not yet verified
- **The Unity scripts have not been compiled in Unity.** Unity is not installed on the Mac, so it will be done on the Windows PC (05 §5.4). Nobody has checked whether the game code has anything Windows-specific.
- **The game over the real internet:** home vs. home vs. phone hotspot, collecting `REPORT` data.
- **The GitHub workflow has not run.** It needs the repo pushed and the variables set (03 §3.8).

## Next steps
1. Windows PC: open in Unity 6000.3, fix compile errors if any, LAN regression, then online test against a freshly applied stack.
2. Real-internet test across different networks. Gather `REPORT` data with CloudWatch Logs Insights.
3. Optional improvements (02 §2.11):
   - upgrading a relayed path back to direct;
   - IPv6 path;
   - HMAC registration cookie;
   - lobby-sharded relays.

## Repository map (new or changed)
```
Assets/Scripts/Networking/Online/   OnlineProtocol.cs, RelayLayer.cs (shared), OnlineLobby.cs (Unity)
Assets/Scripts/Networking/          NetworkManager.cs, NetworkConfig.cs, LanDiscovery.cs, ServerBrowserUI.cs, NetworkTestUI.cs (small edits)
Server/Rendezvous/                  the server (.NET 8 console app)
Server/Rendezvous.Tests/            xUnit tests (server + RelayLayer)
Tools/NatTestbed/                   Docker NAT testbed + headless peer
infra/                              Terraform (terraform-aws-modules): VPC, NLB, ASG, S3 + SSM release, CloudWatch Logs, IAM/OIDC
infra/tests/                        offline terraform test + AL2023 systemd boot test
scripts/deploy-server.sh            build, upload, point; first deploy scales 0→1, later deploys refresh (or roll back)
.github/workflows/rendezvous.yml    server tests, NAT testbed, Terraform checks; main: OIDC deploy
docs/thesis/                        these documents, the diagram (+ img/ PNGs, tools/ generator)
```
