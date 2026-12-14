# CLAUDE.md: ds-p2p-cs2d thesis work

## Goal
Bachelor's thesis (written in Macedonian; working notes in English). Make this Unity 2D zombie game
(LiteNetLib UDP, host-authoritative star topology, RTT-based host election and migration) work
**over the internet while staying peer-to-peer**. A small AWS-hosted service provides three things:
1. a **server browser** (lobby list);
2. **rendezvous for UDP hole punching** through NAT/CGNAT;
3. a transparent **relay fallback** for pairs that cannot punch (e.g. symmetric NAT).

The demo must show that joining **always works**. Direct paths are preferred, and the relay is the guaranteed fallback.
The owner is behind CGNAT. They are a DevOps engineer and review the AWS side for design quality.

## Current state (branch `testing`)
Everything is built and committed. Read `docs/thesis/00-STATUS.md` first: it has the full status,
the decision log and the repository map.

- **Verified by running:**
  - the server (31 xUnit tests; on a PC without the .NET 8 runtime set `DOTNET_ROLL_FORWARD=Major`);
  - the NAT testbed in Docker (6 scenarios, 36/36 player pairs, 14 direct / 22 relayed);
  - Terraform (offline tests, plus a boot test of the real user data);
  - **one live AWS deployment** (health check, HELLO/PROBE over the internet, relay, logs), destroyed afterwards.
  - **the game in Unity on Windows (2026-12-13)**: up to 5 copies on one PC, LAN and a local lobby server, joins, passwords, scores and host migration.
- **The game over the real internet (2026-12-15)**: 4 players on 4 networks, all relayed, and migration after the host left.
- **NOT verified:** a direct connection over the internet, and a killed host online. See `docs/thesis/00-STATUS.md`.

## What this session (Windows PC) is for
Work in this order. Report results to the user before moving on.
1. ~~Compile in Unity 6000.3.21f1.~~ Done.
2. ~~LAN regression.~~ Done, including both host migrations. See `NETWORKING-WALKTHROUGH.md` §15 for multi-instance runs, flags and how to force a migration.
3. **Online test** against a freshly applied stack (see "AWS" below). Point the game at the server: set `NetworkConfig.rendezvousHost`, or launch a build with `-rendezvous <nlb-dns-name>`. The same address can be set in Options. The scoreboard (hold Tab) shows the public endpoint, the NAT type and, per peer, Direct/Relayed. Test in this order:
   1. two instances on one PC;
   2. PC + a laptop on a phone hotspot (expect relayed);
   3. a friend at home.
4. **Host migration online.** It has never been tested over the internet. Kill the host with at least 3 players, at least one of them relayed. Survivors must re-elect and reconnect: direct, or the relay after ≤ 2 s.
5. **Measurements for the thesis evaluation.** Collect:
   - direct vs. relayed per pair;
   - NAT types;
   - time to join;
   - latency on direct vs. relayed paths;
   - migration time.

   Clients send `REPORT` lines, which end up in CloudWatch Logs `/rendezvous/server` (query them with Logs Insights).

**Windows firewall:** allow the Unity editor and the built game when prompted (needed for LAN discovery).

## How it works (one paragraph)
1. `OnlineLobby` sends HELLO every 5 s to the server (UDP 7000), from the game's own socket. The server sees the player's public ip:port.
2. A PROBE to port 7001 compares the observed ports, which tells cone (punchable) from symmetric NAT.
3. The host advertises its lobby (HOST). A joiner sends JOIN. The server sends PUNCH to the host and JOINING to the joiner, and both start sending to each other.
4. `RelayLayer`, a LiteNetLib `PacketLayerBase`, tracks the path per peer: Pending, Direct or Relayed. After more than 4 sends and 2 s with no reply, or immediately for symmetric NAT, it wraps packets as `[0xFE][ip][port][payload]` and sends them to the server. The server rewrites the header to the sender's address and forwards it.

The game code keeps one address per player and never notices which path is used. Details: `docs/thesis/02-ARCHITECTURE.md`.

## Repository map (new parts)
```
Assets/Scripts/Networking/Online/   OnlineProtocol.cs, RelayLayer.cs (shared with server/tests), OnlineLobby.cs (Unity)
Server/Rendezvous/                  .NET 8 rendezvous/relay server (Program.cs)
Server/Rendezvous.Tests/            xUnit tests:  dotnet test Server/Rendezvous.Tests
Tools/NatTestbed/                   Docker NAT testbed:  Tools/NatTestbed/run-scenarios.sh  (bash + Docker; ~10 min)
infra/                              Terraform (terraform-aws-modules), tests in infra/tests/
scripts/deploy-server.sh            build linux-arm64, upload release, scale 0→1 or instance-refresh; rollback with <sha>
.github/workflows/rendezvous.yml    CI (has never run yet)
docs/thesis/                        thesis notes 00–05 + architecture diagram (tools/gen_arch_diagram.py)
Assets/Scripts/Networking/GameSession.cs   the only networking API the UI uses
Assets/Scripts/UI/, Assets/UI/      menus, HUD, scoreboard (UI Toolkit; entry point UIRoot.cs)
Assets/Scripts/Visuals/, Assets/Art/  pixel art and effects; Aseprite sources in ArtSource/
NETWORKING-WALKTHROUGH.md           original networking call order + demo/run instructions
```

## AWS (rules: follow them)
- Account: the user's personal account, through **`aws-vault` profile `personal`**. **Ask the user before any apply or deploy.**
- **The stack may stay up for several days** (user's decision, 2026-12-14; about $1.65/day). The user says when to destroy it: do not destroy it unasked, and remind them while it is up. After a destroy, confirm that it is gone (state empty; no NLB, instance or VPC left). A new stack gets a new address.
- `terraform apply` and `terraform destroy` need **`aws-vault exec personal --no-session -- ...`**, because IAM rejects aws-vault's MFA-less session token. Other AWS CLI calls work with plain `aws-vault exec personal -- ...`.
- **Terraform state is local** (`infra/terraform.tfstate`). Destroy from the same machine that applied.
- aws-vault exports `AWS_REGION=us-east-1`. The deploy script ignores it and uses the stack's region (`eu-central-1`).
- `scripts/deploy-server.sh` is bash and needs Docker or the .NET 8 SDK. On Windows, use Git Bash or WSL.
- Session flow:
  1. `terraform -chdir=infra init`
  2. apply (with `--no-session`)
  3. `scripts/deploy-server.sh` (the first deploy scales the ASG 0 → 1; healthy after ~1 min)
  4. `terraform -chdir=infra output -raw rendezvous_host`
  5. test
  6. destroy

## User preferences and decisions
- **Keep it simple.** "The simpler it can be while functional, the better." No over-engineering.
- **Terraform:** use terraform-aws-modules instead of raw resources wherever a module fits. No Lightsail. Everything explicitly provisioned in IaC. Region `eu-central-1`.
- Cost is not a constraint: the stack only lives for a few days at most. Best practices are fine.
- **No IP allowlist on the NLB.** The point is that anyone can join.
- **Forged UDP senders (decided 2026-12-14): stateless cookie.** The server acts on a control message only if it echoes the cookie issued for that ip:port (`docs/thesis/02-ARCHITECTURE.md` §2.10). No limit on lobbies per player: the user decided to leave that.
- **Encryption: future work only** (2026-12-14). Instead there is a baked-in `OnlineProtocol.GameKey` (server and game must be built from the same commit) and `NetworkManager.MaySend`, which makes a host ignore anyone who has not joined.
- Lobby takeover is already fixed (a lobby belongs to the endpoint that opened it).
- Thesis docs are in English. The final thesis text is in Macedonian.
- **Git:**
  - work on `testing` (or a branch from it); never push to `main` without asking;
  - commit in logical commits;
  - end commit messages with the user's configured co-author line.
