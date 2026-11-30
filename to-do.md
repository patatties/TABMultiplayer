# To-do

Everything that is still to be done or fixed, most urgent first. Done items move to
[changelog-decisions.md](changelog-decisions.md) and are removed from this list. The full plan is in
[docs/multiplayer-design.md](docs/multiplayer-design.md).

Last updated: 2026-11-30 (restore test, Smart App Control).

## Now: finish new-map games and saving (not released yet)

- [ ] **Smart App Control blocks most new builds** (Windows 11, this PC). The game then starts without the mod (ZXLog: "An Application Control policy has blocked this file"). At first about one build in three was blocked; from 15:00 on every build was, also after retries. `tools/deploy.ps1` rebuilds with another `BuildNonce` until a build loads, and the test scripts and `release.ps1` refuse a blocked DLL.
  - Find out what Smart App Control judges on (cloud reputation per hash, throttling, file content?) and whether friends with it on are blocked by our releases too.
  - Options: sign the DLL with a real code-signing certificate (costs money); ask players to turn Smart App Control off (it cannot be turned back on without reinstalling Windows, so not a good ask); or find what triggers it.
  - Smart App Control is a system setting: never change it without the user.
- [ ] **Find the cause of the restore desync** (reproducible: 2 of 6 restore tests on 2026-11-30). A session that loads a "Co-op …" save differs from tick 1:
  - the state is equal at tick 1, but a few zombies (12 in one run) have different IDs, templates and positions, and the seeded draw counts differ slightly (global random 28377 vs 28374);
  - the logs show which code draws unseeded IDs or global random in a deterministic game ("Unseeded ID/global random"), and which entities join the game outside the simulation ("Entity added OUTSIDE the simulation");
  - suspects: `DXScene.Init` runs after `LoadLevel` on the main thread, outside the seeded scope (`CInfected` / `CInfectionNest` create smoke entities there); something spawns zombies between the load and tick 1;
  - test: `run-tests.ps1 -Runs 2 -Parallel 2 -Save restoretest -Extra "AutoSession=auto;AutoSessionPlayers=2;AutoSessionSave=<Co-op save in Saves.tests>;NetMode=off;ReplayInputs=;RecordTicks=300;RestoreSaveOnStart=;TestKeepLocalSelection=true;TestCameraFollowSelection=true"`. Make a fresh save first with `AutoSessionSave=newmap:1,0,2`.
- [ ] **Release** with `tools/release.ps1`, once restore tests are identical every time.
- [ ] **Lobby texts: check the fix on screen.** Theme names no longer start with "The ", the four map buttons are sized to their text, and the description is shorter ("Peaceful Lowlands, 100 days, infected high"). Not yet checked with a screenshot (ui-check), because Smart App Control blocked the builds.
- [ ] **Host "Save and Exit" ends the game for everyone.** Show a message: "the host saved the game as '…'; continue it via Host game → that save". Today the clients just continue alone.
- [ ] **Saving without exiting** (host), at a tick boundary so the save is consistent.
- [ ] **Old PC: Steam Cloud conflict.** Steam waited on a "cloudconflict" dialog there (test saves). Tests now save into `Saves.tests` (not synced), so it should not come back. On the old PC, keep the local files if Steam asks.
- [ ] **README / docs/install.md:** describe new-map games, saving and continuing.

## Next friend game (things to try for real)

- [ ] Start on a **new map** from the lobby (theme, duration, infected).
- [ ] **Save and Exit**, then continue the game later from the lobby.
- [ ] Deliberately **cancel a training** through the queue icon (fixed; check over Steam).
- [ ] **Minimap orders** (right click on the minimap). Never tested with a real other player.
- [ ] **Shift building** (several buildings in a row) after the UI fix.
- [ ] Esc menu during a session (the game keeps running).
- [ ] Look at the **ping line** over the internet (ms, orange/red, "waiting for").
- [ ] **Build check:** one player on an older mod version must see "Different mod version" (step 7 of [docs/steam-test.md](docs/steam-test.md)).

## Playability over the internet (phase A)

- [ ] **Adaptive input delay** based on ping (now fixed at 4 ticks ≈ 130 ms).
- [ ] **Catch-up:** a player who falls behind runs extra ticks per frame (now at most one tick per frame).
- [ ] **Drop a player who can't keep up** for longer than N seconds. Today the game waits until Steam drops them; on a sleeping laptop that took about 15 s.
- [ ] **Desync safety net (resync):** the host sends its state and everyone continues from it. It must stay loud (a message and the log), because the user does not want correction as the solution.
- [ ] **Earlier desync detection:** check whether the state hash also covers resources and production queues. The training-cancel desync showed up about 30 ticks late (`DESYNC` at 3690 for a change at 3663).
- [ ] **Reconnect** after a disconnect: the host sends a snapshot plus input. Needs phase C, so the colony is theirs again.
- [ ] Clearer message when the other player has left and you continue alone.

## Lobby (phase B, remaining)

- [ ] A **kicked player's LAN list** is stale until Refresh.
- [ ] Rich presence ("In lobby 2/4"), a start countdown, and a map preview.
- [ ] Lobby settings: difficulty, map size, game speed (now only theme, duration and infected).
- [ ] Locked map themes: the host only sees its unlocked themes. Decide whether that is right for clients.

## Every player their own colony (phase C)

- [ ] Ownership layer: an owner per entity (our own table by entity ID).
- [ ] An economy per player, plus sending resources to allies (gifting). User's decision.
- [ ] Select and command only your own units; allied units can be inspected.
- [ ] Colours per player: units, buildings, minimap, selection circles.
- [ ] No friendly fire, and no targeting of allies.
- [ ] Player overview (Tab): name, colour, ping, status, population, army.
- [ ] A disconnected player's colony stays without orders. User's decision.

## Maps and modes (phase D)

- [ ] Co-op: start positions near the centre, spawns at the edges, waves scale with the number of players.
- [ ] Versus: start positions in the corners, spawns in the middle; players can attack each other; the last colony standing wins.
- [ ] Shared vision (co-op and, for now, versus). Separate fog of war comes later.
- [ ] Win conditions and an end screen with statistics per player.
- [ ] Maps from the game's editor (later).

## Extras (phase E)

- [ ] Map ping (Alt+click), plus "Blue's colony is under attack" alerts.
- [ ] Chat in the game, with team and "all" channels.
- [ ] Replays: save the recorded input as a replay file.
- [ ] Spectator mode, also for eliminated players.
- [ ] Bots for testing: random input from 4 instances, as a determinism fuzz test.
- [ ] Host migration when the host leaves (complex, later).

## Housekeeping

- [ ] Keep this list current: add every new problem or wish, and remove what is done (it then goes to the changelog).
