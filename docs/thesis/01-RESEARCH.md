# 1. Research: connecting P2P players across NATs and CGNATs

## 1.1 The problem

The game is peer-to-peer. One player hosts, the others connect directly, and during a host
election every peer temporarily connects to every other peer. On a LAN this is trivial. On the
internet almost nobody has a public address: home routers do NAT, and many ISPs (including the
author's) add a second layer, **carrier-grade NAT (CGNAT)**. Neither the player nor UPnP/NAT-PMP
can open a port on the carrier's NAT. So *some* outside help is needed. The question is how
little help, and of which kind.

## 1.2 How NATs behave (RFC 4787 terminology)

A NAT has two independent properties:

| Property | Variants | What it decides |
|---|---|---|
| **Mapping** | Endpoint-independent (EIM) · address-dependent · address-and-port-dependent | Whether one internal `ip:port` keeps the *same* public `ip:port` towards every destination |
| **Filtering** | Endpoint-independent · address-dependent · address-and-port-dependent | Which outside senders may send *into* that public port |

Industry shorthand (used by Tailscale and others):
- **"Easy" / cone NAT:** EIM with any filtering.
- **"Hard" / symmetric NAT:** endpoint-dependent mapping.

**UDP hole punching** works like this:
1. Each peer sends a packet from its game socket to a rendezvous server. The server sees each peer's public `ip:port`.
2. The server tells each peer the other's public `ip:port`.
3. Both peers send to each other. Each outbound packet creates a mapping and filter entry in the sender's own NAT, which lets the other side's packets in.

- **Filtering barely matters**, because simultaneous sending opens even the strictest filters.
- **Mapping is decisive.** Under endpoint-dependent mapping, the port the server observed is not the port the peer would use towards the other player. The introduced address is wrong, and punching fails (short of port guessing, §1.5).

## 1.3 What CGNATs actually do

- **RFC 6888** (CGN requirements) requires CGNs to follow RFC 4787, which makes EIM a *MUST*. A compliant CGN is punchable, and two stacked EIM NATs still behave as EIM.
- **Real deployments don't always comply.** Richter et al. ("A Multi-perspective Analysis of Carrier-Grade NAT Deployment", IMC 2016) measured:
  - **about 11% of non-cellular CGNs** use endpoint-dependent (symmetric) mapping, against under 2% of home CPE routers;
  - **about 40% of cellular CGNs** are symmetric;
  - **idle UDP mappings expire after a median of about 35 s, and as low as 10 s**, so any keepalive must be faster than that. Our clients send one every 5 s.
- **Hairpinning** (two subscribers of the same CGN reaching each other via their public addresses) is also required by the RFC and also often missing.

### Why "torrents and P2P games work on my CGNAT" is not proof
A BitTorrent client mostly opens *outbound* connections to the minority of peers that have open
ports (seedboxes, public IPs, UPnP users). With hundreds of candidate peers, the unreachable ones
go unnoticed. uTP hole punching (BEP 55) only adds opportunistic extra connections. Most "P2P"
games quietly fall back to the platform's relays (Steam Datagram Relay, Xbox Live, PSN). The
evidence shows outbound UDP works. It says nothing about the mapping behaviour of *your* CGN or
of the *other* player's.

## 1.4 How often does hole punching succeed?

| Source | Result |
|---|---|
| Ford, Srisuresh, Kegel (USENIX ATC 2005) | ≈ 82% of tested NATs support UDP hole punching |
| Halkes & Pouwelse (IFIP Networking 2011) | ≈ 64% of peers punchable; > 80% success between punchable peers |
| libp2p DCUtR measurement (2025, 4.4 M attempts, 85k networks, 167 countries) | **70% ± 7%** success; 97.6% of successes on the first attempt |
| Tailscale (production, many extra tricks) | "well north of 90%" direct, the rest over their DERP relays |

**Conclusion:** direct punching alone reaches roughly 70–90% of player pairs. "Works 100%" needs a
**relay fallback**. That is exactly what Steam, Epic, Unity, Tailscale and WebRTC (TURN) all do.

## 1.5 Techniques considered and not used

| Technique | Why not |
|---|---|
| UPnP / NAT-PMP / PCP | Only reaches the home router, never the carrier's CGN |
| Port prediction / "birthday" punching (Tailscale) | One hard + one easy NAT: 256 probes ≈ 64%, 1,024 ≈ 98%. Two hard NATs: ≈ 54k probes for 50%. It also burns the subscriber's CGN port quota. Research-interesting, but a relay is simpler and certain |
| IPv6 | No NAT, and stateful firewalls punch trivially. But both players need IPv6, and global adoption is about 45–50% per user, so lower per pair. **Good future work** as a first rung on the ladder; LiteNetLib already supports dual-stack |
| TCP hole punching | Needs simultaneous-open support; the game is UDP |

## 1.6 Existing solutions and why we build our own

| Option | Keeps LiteNetLib? | Notes |
|---|---|---|
| Steam Networking Sockets + Steam Datagram Relay | No | Needs Steam (and a $100 app for release); Valve's infrastructure |
| Epic Online Services P2P | No (own socket API) | Free, NAT punch + relay, but a black box and Epic login |
| Unity Relay | No (Unity Transport) | Relay only, no direct path |
| Photon | No | Relayed cloud, CCU-priced |
| Valve GameNetworkingSockets (open source) | No | ICE with your own STUN/TURN |
| coturn (STUN/TURN) | Only with a TURN client in the game | No mature C# TURN client outside WebRTC stacks |
| Nakama | Lobby only | No NAT traversal for custom transports |
| **LiteNetLib `NatPunchModule`** | Yes | Single punch burst, no retries, no relay. The maintainer's advice (issue #574): "use a simple UDP tunnel that relays packets" |

None of these keeps the existing transport *and* lets the thesis show the mechanism. Building the
rendezvous and relay ourselves is the thesis contribution, and it turns out to be small (§2).

## 1.7 What AWS offers

| Service | Fit |
|---|---|
| **Amazon GameLift** (Servers, FlexMatch, Realtime, Anywhere) | Built for dedicated servers. No P2P, NAT traversal or relay for player-hosted games; AWS markets GameLift as the way to *migrate away from* P2P. FlexMatch could do matchmaking only |
| **Kinesis Video Streams WebRTC** (managed STUN/TURN) | TURN credentials are tied to KVS signalling channels and need a WebRTC/TURN client |
| **Lambda / API Gateway** | Only HTTP/WebSocket over TCP. Cannot receive the UDP packet whose source address *is* the information we need |
| **Network Load Balancer (UDP)** | Always preserves the client's ip:port for UDP; adds health checks on the real service, static IPs per AZ and safe deploys. Used in front of EC2 (next row) |
| **Global Accelerator** | ≈ $18/month + transfer; anycast entry is nice but overkill |
| **EC2 behind a Network Load Balancer** | Raw UDP with the client's source ip:port preserved, static IPs per AZ, health checks on the real service. **Chosen** (see 03) |

Conclusion: **AWS has no managed P2P/NAT-traversal product**, so the right shape is one small,
well-run EC2-based service built around AWS's operational services (Auto Scaling, SSM,
CloudWatch, S3, IAM/OIDC, Budgets). See [03-AWS-INFRASTRUCTURE.md](03-AWS-INFRASTRUCTURE.md).

## Sources
- RFC 4787 (NAT behavioral requirements for UDP): https://datatracker.ietf.org/doc/html/rfc4787
- RFC 6888 (CGN requirements): https://datatracker.ietf.org/doc/html/rfc6888
- RFC 5780 (NAT behaviour discovery): https://datatracker.ietf.org/doc/html/rfc5780
- Richter et al., IMC 2016: https://arxiv.org/abs/1605.05606
- Ford, Srisuresh, Kegel, "Peer-to-Peer Communication Across NATs": https://bford.info/pub/net/p2pnat/
- Halkes & Pouwelse 2011: https://dl.ifip.org/IFIP-LNCS/hal-01597969v1
- libp2p DCUtR measurement: https://arxiv.org/html/2510.27500v1 · https://probelab.io/blog/can-libp2p-punch-through-nats/
- Tailscale, "How NAT traversal works": https://tailscale.com/blog/how-nat-traversal-works
- BEP 55 (uTP hole punching): https://www.bittorrent.org/beps/bep_0055.html
- LiteNetLib NatPunchModule: https://github.com/RevenantX/LiteNetLib/blob/master/LiteNetLib/NatPunchModule.cs · issue #574: https://github.com/RevenantX/LiteNetLib/issues/574
- GameLift DDoS/player gateway: https://docs.aws.amazon.com/gameliftservers/latest/developerguide/ddos-protection-intro.html
- AWS blog, "For Honor / Friday the 13th move from P2P to the cloud": https://aws.amazon.com/blogs/gametech/for-honor-friday-the-13th-the-game-move-from-p2p-to-the-cloud-to-improve-player-experience
- Kinesis Video Streams pricing (TURN): https://aws.amazon.com/kinesis/video-streams/pricing/
