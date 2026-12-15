# Porting to `main`

The target is the **final code on `testing`**. Its commit history is not followed, because it has
fixes on top of fixes. Each part brings a group of files straight to their final version, and
`scripts/port-check.sh` checks that they match `testing`. The ported result should be identical to
`testing`, except for bugs we find on the way.

Order: **first the whole look and the menus, then the wiring.**

| # | Part | Who | Test |
|---|------|-----|------|
| 1 | Project cleanup | Claude prepares, you commit | Unity opens, compiles, plays as before |
| 2 | Game look and sound | Claude prepares, you commit | LAN game with the old UI, new look |
| 3 | Menus, HUD, scoreboard (with a stand-in `GameSession`) | Claude prepares, you commit | LAN game through the new menus |
| 4 | LAN networking upgrades | you | 2–4 copies on one PC, kill the host |
| 5 | Rendezvous server and relay (no Unity) | you | `dotnet test`, NAT testbed |
| 6 | Online in the game (the real `GameSession`) | you | online against a local server, then AWS |
| 7 | AWS, deploy, CI, docs | you (DevOps) | `terraform validate` / `test` |

## How each part is done

1. Once: `git switch -c port origin/main` (or a name you like).
2. Do the part.
3. Compare it with `testing`:

   ```bash
   bash <(git show testing:scripts/port-check.sh) 4 -p   # part 4, with the full diff
   bash <(git show testing:scripts/port-check.sh)        # everything still left, by part
   ```

   - The first block, "must equal testing", must be **empty**.
   - The second block, "expected to still differ", lists files that a later part finishes. Their
     diff should contain only the lines named in the note.
   - "+" lines are in `testing` and missing here. "-" lines are here and not in `testing`.

   The script changes nothing: it stages into a temporary index. Your own staging area is not touched.
4. Test the part in Unity (or with `dotnet` / Docker for part 5).
5. You commit.

**If we find a bug:** fix it on `testing` first, test it there, and commit. Then port the fix. That
keeps `testing` the reference, and the check stays meaningful.

General rules:
- Copy the `.meta` file with every new asset or script. Scenes and prefabs find scripts by the GUID in it.
- A Unity build rewrites `Assets/UI/Fonts/Inter-Regular SDF.asset`. Do not commit that change
  (`git checkout -- "Assets/UI/Fonts/Inter-Regular SDF.asset"`).
- The wire format between game copies changes in part 4. All copies in a test must be built from
  the same commit.
- At the end, the check with no part number must print "Nothing left".

---

## Part 1: Project cleanup (Claude)

- Remove the `com.ivanmurzak.unity.mcp` package and its scoped registry (`Packages/manifest.json`,
  `packages-lock.json`, `ProjectSettings/PackageManagerSettings.asset`).
- Remove the MCP scripting defines from `ProjectSettings/ProjectSettings.asset`.
- Delete `Assets/Plugins/NuGet/` (86 files; only that package used them).
- Add `com.unity.pipeline` (lets Claude compile, build and take screenshots from the command line).
- `.gitattributes` (line endings, binary files) and `.gitignore`.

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

Left for later, and the check shows it:
- `GameSounds` picks the music with `GameSession.InGame`, which comes in part 3. Until then it
  always plays the game music.
- The kill-credit lines in `PlayerMovement` and `ZombieHealth` come in part 4.

**Test:** host and join on LAN with the old UI. The map, players, zombies, shots and sound look and
sound like `testing`.

## Part 3: Menus, HUD and scoreboard (Claude)

The menus talk only to `GameSession` (18 members; no other networking class). So this part brings
the whole UI plus a **stand-in `GameSession.cs`**:
- It has the same public API: `LobbyListing`, `PlayerRow` and `HostOptions` copied unchanged, the
  same events, properties and methods.
- It runs on `main`'s current NetworkManager: `Host` calls `HostLobby(port)`, `Join` calls
  `JoinLobby(ip, port)`, the lobby list comes from `LanDiscovery.Hosts`, the players from the roster.
- Online members return nothing (`ServerAddress` empty, `SendLogs` reports "not available").
- Its `.meta` is copied from `testing`, so the GUID is already the final one.

Files:
- `Assets/Scripts/UI/` (UI Toolkit screens, `UIRoot`, `GameSettings`, `GameAudio`) and `Assets/UI/`
  (UXML, USS, icons, fonts).
- Delete the old UI: `NetworkTestUI`, `ServerBrowserUI`, `SimpleGameStarter`, `LocalPlayerHealthUI`.
- `InputSampler` (no shooting through menus), `DebugConsole` (overlay toggle in Options),
  `GameSounds` (menu music).
- `SampleScene.unity`, copied from `testing` whole. Every script it uses exists after this part.

**Test:** host and join on LAN through the new menus. The scoreboard has no kills or ping yet
(part 4) and the online list is empty (part 6).

## Part 4: LAN networking upgrades (you)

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
  `hostTimeout` 5000 ms. (The two `rendezvous*` fields belong to part 6.)
- `HostQualityMonitor.cs`: RTT probes carry the game key; `EstimatedRttTo()` for the ping column.
- `LanDiscovery.cs`:
  - the LAN answer carries the lobby name, host name, password flag and running time;
  - a timestamp echo for the ping column;
  - several hosts on one PC share the port (`ReuseAddress`);
  - `DiscoveredHost` gets the fields the online list uses later (`lobbyId`, `hostNat`; unused until part 6).
- `Online/OnlineProtocol.cs`: copy it whole now. It is small and has no dependencies. This part uses
  only `GameKey` and `ClipName`; you study the rest in part 5.
- `NetworkManager.cs`: the big one (about 700 changed lines). Suggested study order:
  1. names and passwords: `SetUsername`, `HostLobby(port, lobbyName, password)`,
     `JoinLobby(address, port, password)`, the password check on join;
  2. who may talk to us: the `GameKey` connect key and `MaySend` (a host ignores anyone who has not joined);
  3. scores and the roster (`Scores`, the roster with the lobby settings);
  4. host migration fixes: `votesForUs`, `migrationBeganAt` / `ResumeWithCurrentHost`, the host's
     own yes in a proactive election, `CloseIfUnused`, `AcceptNewHost`;
  5. leaving and rejoining: `LeaveLobby`, `ResetWorld`.
- The stand-in `GameSession`: switch its two calls to `HostLobby(port, name, password)` and
  `JoinLobby(ip, port, password)`. Fill the kills, deaths and ping columns.

Leave these out of `NetworkManager` until part 6, because the classes do not exist yet:
- `RelayLayer` (the field, `Relay`, and `new NetManager(this, relayLayer)`; use `new NetManager(this)`);
- adding the `OnlineLobby` and `Metrics` components in `Awake`, and the `RendezvousPort` property;
- `Metrics.*` calls (`HostLost`, `HostReplaced`, `HostBack`, `Joined`);
- `OnlineLobby.Instance.OnSocketStopping()` and `OnlineLobby.Instance.HandleUnconnected(...)`.

**Test:** 3–4 copies on one PC (`NETWORKING-WALKTHROUGH.md` §15: `-autohost`, `-autojoin`,
`-username`, `-password`, `-lobbyname`):
- join with and without a password; check the scores;
- kill the host: a new host within a few seconds, everyone agrees on it, and the password is kept;
- freeze the host for about 2 s: the log shows `is back - cancelling`.

## Part 5: Rendezvous server and relay (you, no Unity)

- `Assets/Scripts/Networking/Online/RelayLayer.cs`: the LiteNetLib packet layer that picks direct
  or relayed per peer. It goes under `Assets/` because the game uses it too, but nothing in Unity
  calls it yet.
- `Server/Rendezvous/` (server), `Server/Rendezvous.Tests/` (xUnit tests).
- `Tools/NatTestbed/` (Docker: routers with different NAT types and headless players).

The server and the testbed compile `OnlineProtocol.cs` and `RelayLayer.cs` straight from `Assets/`
(see the `.csproj` files). This is the best place to learn the protocol:
- HELLO/COOKIE;
- PROBE (the NAT type);
- HOST/LIST/JOIN;
- PUNCH/JOINING;
- the `[0xFE][ip][port][payload]` relay frame.

**Test:**
- `cd Server && DOTNET_ROLL_FORWARD=Major dotnet test Rendezvous.Tests` (32 tests);
- `MSYS_NO_PATHCONV=1 sh Tools/NatTestbed/run-scenarios.sh` (6 scenarios, 36/36 pairs, about 10 min).

## Part 6: Online in the game (you)

- `Online/OnlineLobby.cs` (new): on the game's own socket, it sends HELLO every 5 s, runs the NAT
  probe, advertises the lobby and joins with hole punching.
- `Metrics.cs` (new): the timings for the thesis (join time, migration time, path per peer) and
  Options > Send logs.
- `GameSession.cs`: replace the stand-in with the real file. This adds the online lobby list,
  joining by lobby id, password errors and the Direct/Relayed column.
- `NetworkConfig`: the `rendezvousHost` / `rendezvousPort` fields. The asset value is the AWS
  address, and it changes with every new stack.
- `NetworkManager.cs`: put back the lines left out in part 4.

**Test:**
1. Start the local server with `dotnet run --project Server/Rendezvous`, and the game with
   `-rendezvous 127.0.0.1`. The lobby must show up in the online list, and joining must work.
2. Run the same test against the AWS address.
3. Hold Tab: the scoreboard shows the NAT type and Direct/Relayed per peer.

## Part 7: AWS, deploy, CI and docs (you)

- `infra/` (Terraform with terraform-aws-modules, offline tests in `infra/tests/`).
- `scripts/deploy-server.sh`, `scripts/save-logs.sh`, `.github/workflows/rendezvous.yml`
  (deploys only by hand, from `main`).
- Docs: `NETWORKING-WALKTHROUGH.md`, `docs/thesis/`.
- Kept on `testing` only: `CLAUDE.md`, this file, `scripts/port-check.sh`. Never commit `claude/`,
  `server-logs/` or `docs/thesis/exampels/`.

**Test:** `terraform fmt -check`, `terraform validate`, `terraform test` (offline, 7 tests). Do a
real deploy only when you decide to: the stack in `infra/terraform.tfstate` is the one deployed
from `testing`.

---

## Things to look at while porting

Questions worth asking yourself (or Claude) part by part:
- Part 4: what happens if a vote arrives twice, or a host comes back during an election?
- Part 4: which messages does a host accept from someone who has not joined (`MaySend`)?
- Part 5: what does the server do with a control message that has a wrong cookie?
- Part 5: when does `RelayLayer` switch a peer to Relayed, and can it switch back?
- Part 6: what happens to `OnlineLobby` when the socket is restarted (leave and host again)?
