# Porting to `main`

The source is the **final code on `testing`** compared with `main` (`d0f8e8c`), not the history of
`testing`. That history has fixes on top of fixes, so each part below goes straight to the final
version.

Order: **looks first, then networking, then the new menus**. The old test UI on `main` (NetworkTestUI,
ServerBrowserUI, SimpleGameStarter) keeps working until part 6, so the game can be played after every part.

| # | Part | Who | Test |
|---|------|-----|------|
| 1 | Project cleanup | Claude prepares, you commit | Unity opens, compiles, plays as before |
| 2 | Game look and sound | Claude prepares, you commit | LAN game with the old UI, new look |
| 3 | LAN networking upgrades | you | 2–4 copies on one PC, kill the host |
| 4 | Rendezvous server and relay (no Unity) | you | `dotnet test`, NAT testbed |
| 5 | Online in the game | you | compiles; played in part 6 |
| 6 | New menus, HUD, scoreboard | Claude prepares, you commit | full LAN + online test |
| 7 | AWS, deploy, CI, docs | you (DevOps) | `terraform validate` / `test`, a deploy |

Parts 4 and 7 do not touch Unity and can be done at any time after the part they depend on (4 needs
nothing; 7 needs 4).

General rules for every part:
- Copy the `.meta` file with every new asset or script. The GUID is in it, and scenes and prefabs
  find scripts by GUID.
- A Unity build rewrites `Assets/UI/Fonts/Inter-Regular SDF.asset`. Do not commit that change
  (`git checkout -- "Assets/UI/Fonts/Inter-Regular SDF.asset"`).
- The wire format between game copies changes in part 3. All copies in a test must be built from
  the same commit.

---

## Part 1: Project cleanup (Claude)

- Remove the `com.ivanmurzak.unity.mcp` package and its scoped registry (`Packages/manifest.json`,
  `packages-lock.json`, `ProjectSettings/PackageManagerSettings.asset`).
- Remove the MCP scripting defines from `ProjectSettings/ProjectSettings.asset`.
- Delete `Assets/Plugins/NuGet/` (86 files; only that package used them).
- Add `com.unity.pipeline` (lets Claude compile, build and take screenshots from the command line;
  optional, can be removed at the end).
- `.gitattributes` (line endings and binary files).

**Test:** Unity opens without errors and the game runs as on `main`.

## Part 2: Game look and sound (Claude)

Nothing here changes networking. The menus are still the old test UI.

- New assets: `Assets/Art/`, `Assets/Audio/` (with `CREDITS.md`), Aseprite sources in `ArtSource/`.
- New scripts in `Assets/Scripts/Visuals/`: `MapVisuals`, `PlayerSkin`, `ZombieHealthBar`,
  `ZombieShamble`, `ShotEffect`, `Footsteps`, `GameSounds`.
- Prefabs: `Shot` replaces `Tracer`; `Player` and `Zombie` get the new sprites and components.
- `PlayerMovement`: draws the shot with `ShotEffect`; walls stop shots
  (`WalkableMap.DistanceToWall`, new).
- `ZombieHealth`: the TextMeshPro health text is replaced by the health bar.
- `NetworkShootReceiver`: skip our own shots (3 lines), because we already drew them when we fired.
- Delete `AutoDestroy` (only Tracer used it) and `LockRotation` (only the old Zombie used it).
- Scene: add the `MapVisuals` and `GameSounds` objects.
- One temporary line: `GameSounds` picks the music with `GameSession.InGame`, which does not exist
  yet. Until part 6 it always plays the game music.

**Test:** host and join on LAN with the old UI; map, players, zombies, shots and sound look and
sound like `testing`.

## Part 3: LAN networking upgrades (you)

Everything that makes the LAN game better, without the internet parts.

Files:
- `Messages/LobbyMessages.cs`: password in the join request.
- `Messages/SessionRosterMessage.cs`: lobby name, password and running time travel with the roster,
  so a new host keeps the same lobby.
- `Messages/ScoreTableMessage.cs` (new), `MessageSerializer.cs`, `NetworkMessage.cs` (new message type).
- `ScoreBoard.cs` (new): kills and deaths per player, kept by the host.
- `PlayerHealth.cs` (count a death), `ZombieHealth.cs` (`TakeDamage(amount, attackerId)` credits a
  kill), `PlayerMovement.cs` (passes the shooter's id).
- `ZombieSpawner.cs`: `ResetWorld()`, so the next game starts at wave 1.
- `PeerInfo.cs`: `listenPort` removed.
- `NetworkConfig.cs` and `Assets/NetworkConfig.asset`: `heartbeatInterval` 200 ms, new
  `hostTimeout` 5000 ms. (The two `rendezvous*` fields belong to part 5.)
- `HostQualityMonitor.cs`: RTT probes carry the game key; `EstimatedRttTo()` for the ping column.
- `LanDiscovery.cs`: lobby name, host name, password flag and running time in the LAN answer; a
  timestamp echo for the ping column; several hosts on one PC share the port (`ReuseAddress`);
  `DiscoveredHost` gets the fields the online list uses later (`lobbyId`, `hostNat`; unused until part 5).
- `Online/OnlineProtocol.cs`: copy it whole now. It is small and has no dependencies. Part 3 uses
  only `GameKey` and `ClipName`; you study the rest in part 4.
- `NetworkManager.cs`: the big one (about 700 changed lines). Suggested study order:
  1. names and passwords: `SetUsername`, `HostLobby(port, lobbyName, password)`,
     `JoinLobby(address, port, password)`, the password check on join;
  2. who may talk to us: the `GameKey` connect key and `MaySend` (a host ignores anyone who has not joined);
  3. scores and the roster (`Scores`, roster with lobby settings);
  4. host migration fixes: `votesForUs`, `migrationBeganAt` / `ResumeWithCurrentHost`, the host's
     own yes in a proactive election, `CloseIfUnused`, `AcceptNewHost`;
  5. leaving and rejoining: `LeaveLobby`, `ResetWorld`.

Leave these out of `NetworkManager` until part 5 (the classes do not exist yet):
- `RelayLayer` (the field, `Relay`, and `new NetManager(this, relayLayer)`; use `new NetManager(this)`);
- adding the `OnlineLobby` and `Metrics` components in `Awake`, and the `RendezvousPort` property;
- `Metrics.*` calls (`HostLost`, `HostReplaced`, `HostBack`, `Joined`);
- `GameSession.RaiseJoinFailed(...)`: use `Debug.LogWarning(...)` for now;
- `OnlineLobby.Instance.OnSocketStopping()` and `OnlineLobby.Instance.HandleUnconnected(...)`.

The old UI still calls the removed overloads. Adjust `NetworkTestUI` and `ServerBrowserUI`:
`HostLobby()` / `HostLobby(port)` become `HostLobby(port, "", "")`, `JoinLobby(a, p)` becomes
`JoinLobby(a, p, "")`, and drop the `OnPeerJoined` / `OnPeerLeft` subscriptions. Part 6 deletes
these files anyway.

**Test:** 3–4 copies on one PC (`NETWORKING-WALKTHROUGH.md` §15: `-autohost`, `-autojoin`,
`-username`, `-password`). Join with and without a password, check scores, kill the host
(migration within a few seconds, everyone agrees on the new host and the password is kept), freeze
the host for about 2 s (`is back - cancelling`).

## Part 4: Rendezvous server and relay (you, no Unity)

- `Assets/Scripts/Networking/Online/RelayLayer.cs`: the LiteNetLib packet layer that picks direct
  or relayed per peer. It goes under `Assets/` because the game uses it too, but nothing in Unity
  calls it yet.
- `Server/Rendezvous/` (server), `Server/Rendezvous.Tests/` (xUnit tests).
- `Tools/NatTestbed/` (Docker: routers with different NAT types and headless players).

The server and the testbed compile `OnlineProtocol.cs` and `RelayLayer.cs` straight from `Assets/`
(see the `.csproj` files). This is the best place to learn the protocol: HELLO/COOKIE, PROBE (NAT
type), HOST/LIST/JOIN, PUNCH/JOINING and the `[0xFE][ip][port][payload]` relay frame.

**Test:**
- `cd Server && DOTNET_ROLL_FORWARD=Major dotnet test Rendezvous.Tests` (32 tests);
- `MSYS_NO_PATHCONV=1 sh Tools/NatTestbed/run-scenarios.sh` (6 scenarios, 36/36 pairs, about 10 min).

## Part 5: Online in the game (you)

- `Online/OnlineLobby.cs` (new): HELLO every 5 s, NAT probe, advertising the lobby, joining with
  punching; it runs on the game's own socket.
- `Metrics.cs` (new): the timings for the thesis (join time, migration time, path per peer) and
  Options > Send logs.
- `GameSession.cs` (new): the only networking API the menus use (lobby list LAN + online, host,
  join, leave, password errors).
- `NetworkConfig`: the `rendezvousHost` / `rendezvousPort` fields. The asset value is the AWS
  address and changes with every new stack.
- `NetworkManager.cs`: put back the lines left out in part 3.

**Test:** compiles; a LAN game still works. Online play is tested after part 6, because only the
new menus call `GameSession`. If you want to try it earlier, start the local server
(`dotnet run --project Server/Rendezvous`) and launch with `-rendezvous 127.0.0.1`; the console
shows HELLO/COOKIE and the NAT type.

## Part 6: New menus, HUD and scoreboard (Claude)

- `Assets/Scripts/UI/` (UI Toolkit screens, `UIRoot`, `GameSettings`, `GameAudio`) and `Assets/UI/`
  (UXML, USS, icons, fonts).
- Delete the old UI: `NetworkTestUI`, `ServerBrowserUI`, `SimpleGameStarter`, `LocalPlayerHealthUI`.
- `InputSampler` (no shooting through menus), `DebugConsole` (overlay toggle in Options),
  `GameSounds` (menu music again).
- `SampleScene.unity`: copied from `testing` whole, now that every script it uses exists.

**Test:** the full test from `CLAUDE.md`: LAN, online against the local server, then against AWS;
the scoreboard (Tab) shows the NAT type and Direct/Relayed per peer.

## Part 7: AWS, deploy, CI and docs (you)

- `infra/` (Terraform with terraform-aws-modules, offline tests in `infra/tests/`).
- `scripts/deploy-server.sh`, `scripts/save-logs.sh`, `.github/workflows/rendezvous.yml`
  (deploys only by hand, from `main`).
- Docs: `NETWORKING-WALKTHROUGH.md`, `docs/thesis/`. `CLAUDE.md` is only for Claude sessions;
  your choice. Do not commit `claude/`, `server-logs/` or `docs/thesis/exampels/`.

**Test:** `terraform fmt -check`, `terraform validate`, `terraform test` (offline, 7 tests). A real
deploy only when you decide to; the stack in `infra/terraform.tfstate` is the `testing` one.

---

## Things to look at while porting

Questions worth asking yourself (or Claude) part by part:
- Part 3: what happens if a vote arrives twice, or a host comes back during an election?
- Part 3: which messages does a host accept from someone who has not joined (`MaySend`)?
- Part 4: what does the server do with a control message that has a wrong cookie?
- Part 4: when does `RelayLayer` switch a peer to Relayed, and can it switch back?
- Part 5: what happens to `OnlineLobby` when the socket is restarted (leave and host again)?
