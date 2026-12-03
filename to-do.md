# To-do

Everything that is still to be done or fixed, most urgent first. Done items move to
[changelog-decisions.md](changelog-decisions.md) and are removed from this list. The full plan is in
[docs/multiplayer-design.md](docs/multiplayer-design.md).

Last updated: 2026-12-01 (phase C decisions).

## Now

- [ ] **TOP PRIORITY: always 30 ticks/s, also on 512 nightmare** (user, 2026-12-02: "main focus moet zijn om ALTIJD 30 tics per second te halen, ook op 512 nightmare. FPS kunnen we daarna fixen"). Budget 33 ms per tick. Now (laptop, solo, 512 nightmare) ~105 ms per tick: physics 22-31 ms (native Chipmunk step, one thread), zombie phase ~13-16 ms (only ~4 of 16 cores used well), the rest of the logic still to be split out. Profile done (changelog 2026-12-02: physics 29, drawing ~36 tied to the tick, zombie AI 16, clock 5, other logic ~2 ms). Physics sleep failed (static/kinematic crash the native DLL, a collision mask saves nothing). Physics every 2nd tick also failed (1.8 ticks/s). Physics sleep without bodies works (native step 22 -> 6.4 ms, 13.4 ticks/s on the laptop with far zombies). Zombie AI scales well already (phase A 132 ms on 1 worker, 38 on 4, 17 on 15: ~8x on this 8-core laptop), so little left there. Forces pass for zombies on all cores (2026-12-02 night: forces 11 -> 5 ms), entity pass on all cores and half the garbage (2026-12-03 night): laptop, no profiler, 512 nightmare, far zombies **~25 ticks/s** (was 23.5). 2026-12-03 morning: **~27 ticks/s** default (state hash without garbage, CLife no-op updates skipped, typed body setters; garbage per tick 1.5 MB -> ~0.5 MB). Critical path per tick now: SetCamera before the logic ~7.5 ms (mod clock steps 4.5 + game scene pass 2.5), logic task ~22 ms (zombie phase A ~11-13, entity pass ~5.5, other ~4), physics ~12 ms (native ~5, forces ~5, positions ~2); ~5% of the time in GC (1.7 MB per tick; server GC would need the game's exe.config: ask the user). Left: (b) zombie AI: less work per zombie, (c2) sleep churn: on 512 nightmare ~50 zombies fall asleep and ~50 wake per tick (wandering gives them a movement target), each a native body delete + create ("queued body work" ~2.4 ms); idea: let far zombies wander without a body (the game's MoveToDestinyWithoutPhysics, used for PhysicalType None) — a gameplay change far from the players, ask the user first, (d) the clock steps (~5 ms). Not (explored and closed 2026-12-02): drawing apart from the tick; below 30 ticks/s extra frames only show the same game state again and cost ticks.
- [ ] **In progress: our own build of the physics library** (2026-12-02, user: go; Zig 0.17.1 installed for this user). Found so far: Chipmunk 7 built with cpFloat = float (CP_USE_DOUBLES 0); Chipmunk 7.0.3 builds with Zig into a DLL in 20 s (source in C:Modsipmunk-src, outside the repo); the game's physics library is not loaded yet when the mod starts, so the mod can load its own first. Spec of the 44 wrapper functions written (local, C:Mods	oolspedumpwrapper-spec.md): Chipmunk 7.0.0 (source in C:Modsipmunk-srcChipmunk2D-Chipmunk-7.0.0) with a modified shape filter; the anti-tamper trap is not armed in our setup. Wrapper built and proven bit-identical to the original (ucrt math mode; harness local in C:Mods	oolsphyscompare). Loaded and redirected by the mod (OwnPhysics, ini OwnPhysics=true, off by default), lobby check in place. Crash solved (a patcher NOPs DXPhysicsNative.dll+0x13b3 by name; ours is TABMP-Physics.dll now); runs and stays in sync with OwnPhysics on. Next: bulk calls (positions and velocities after the step in one call; buffered velocity/force/mass setters flushed before the step), then measure; then maybe Chipmunk's spatial hash for the step. DXPhysicsNative.dll is open-source Chipmunk 7 (MIT) with a thin wrapper of ~40 functions (Body_*, Space_*; signatures in the engine's DXPhysicsNative imports). Build it ourselves from Chipmunk's source plus that wrapper (its constants read from the original for compatibility, nothing of theirs in the repo), load it from the mod folder before the game does, so the game folder stays as it is. Wins: bulk calls instead of one call per body (the "before the step" part, 12 ms, and the positions back), a spatial hash and Chipmunk's own sleeping, no crash on static bodies, Space_Dispose. Every PC runs the same DLL (shipped with the mod), so determinism holds; check against the original tick by tick.
- [ ] **The user's 46-minute game zip does not replay** (2026-12-02, build-1810): REPLAY DESYNC AT TICK 30. That game started without a fresh physics space (fixed since: every level load starts one), so games from before that fix cannot be replayed exactly; new ones can.
- [ ] **"Exit to desktop" hangs on the user's other PC** (user, 2026-12-02: the process stays "waiting" and must be ended in Task Manager). Again on 2026-12-02 evening (exit of a game). Now: every exit step is logged with its time (ExitWatchdog), and the process is ended 15 s after an exit began if it still runs; the game zip no longer blocks (background). Next: the "Exit:" lines of the next hang. Not reproduced here on the main menu without a game played first (test command `exitdesktop`, same path as the button: the process ended in 0.1 s). Known earlier hang (2026-11-29): Steam's native teardown calling back into .NET; `SteamNet.ShutdownAtExit` ends the process with TerminateProcess, but only after a P2P session. Next: try to reproduce here (main menu > Exit to desktop, with and without a game played first); need the last lines of that PC's TABMultiplayer.log after the click, and ideally a dump (Task Manager > right-click > Create dump file).
- [ ] **Zombie phase uses only ~4 of 16 cores** (found 2026-12-02 with performance mode: halving the updated zombies saved only ~20% of the phase). Something in the game's zombie update contends (locks, shared caches) or the per-zombie fixed costs dominate. Profile per worker (time per zombie, waiting) before changing anything.
- [ ] **Desync when the first zombie was engaged** (user, friend game 2026-12-02 09:25, build C3D76E955881, co-op 2 players, new map Frozen Highlands Giant 512, seed 564145604, infected medium). Lockstep DESYNC from tick 3540 on, every check after it. Client file: `runs\desync-20261202-092537-tick3540-p2.txt` (on the laptop, player 2); the host's p1 file is on the host PC. Debug logs were off. Possibly one of the two desync sources fixed on 2026-12-03 (a player with a window open skipped the level update; Shift orders read each PC's keyboard): check again in the next friend game. 2026-12-03 afternoon: a third, likelier cause fixed: the engine pathfinder remembered older searches, and with ParallelZombies that history differed per PC (4 windows of one replay drifted apart after 3,300-5,100 ticks, small zombie path differences; PathFinderReset).
- [ ] **Build menu: the category buttons disappear on mouse over, only for the host** (user, 2026-12-02). Player 2 does not have it. Likely cause, fixed 2026-12-02 but not reproduced: the second ProcessInputEvents of a frame (end of FinishFrame, where hover events fire) ran with the simulation's last settlement loaded, not our own. The new HoverTest (run-tests `Hover-x-y`) showed 0 wrong-settlement passes in tests, also with the fix off (`TestOldInputContext=true`) and bots. Check in the next friend game; a screenshot would help.
- [ ] **Low FPS on map 512** (user, 2026-12-02: ~30 fps solo on an i5 13600K, at max zombies and map size; the CPU had plenty of room left). Zombie AI on the GPU would not help: zombies cost ~6.6 ms per tick on 15 threads. Profile on this laptop, 2 windows, the friend game's map: ~20 ticks/s, 7 frames/s, only ~3.5 of 16 cores busy. Per tick: logic ~36 ms on one thread (physics ~13, mod clock step positions ~6 + sprites ~4.5, zombies ~6.6, recorder ~5 (debug only), state hash ~1.4), drawing ~16 ms. Done 2026-12-02: sprites 4.4 -> 1.5 ms (pulled check only where it acts). User's 13600K log, solo 512: medium (18,867 zombies) 30 ticks/s at ~30 fps (each drawn frame waits for its tick); nightmare (52,445 zombies, zombies 15 ms) ~14 ticks/s, ~8 with debug logs. Done 2026-12-02 (see changelog): frame budget for catch-up, same-cell positions on all cores, plain deferring prefixes. Solo nightmare now ~11 ticks/s; per tick still: physics native step ~26 ms, zombies phase A ~16 ms, physics before the step ~7 ms, drawing. Also done: lockstep hash 1.6 -> 0.2 ms (2 windows), angle diagnostics only when used. Looked at and left: (5) the zombie update (idle zombies already do little per tick; skipping more needs proof per component), physics before the step on all cores (native body calls from many threads, the DLL is closed: ~7 ms, risky). Researched and dropped (2026-12-02): (A) freezing idle bodies in the native step: on solo nightmare ~70% of the bodies are at rest, but only ~14% touch nothing (and almost none have nothing within 2 cells): zombies stand in crowds. Freezing only the loose ones would save a few ms of ~24 at high risk (closed DLL: mass and contact cache on a type switch); freezing touching ones changes the pushing (gameplay). Profiler census "A: ..." kept. Open: (1b) a tick spread over several frames, (7) GC and drawing. Not: solo-only shortcuts (user: everything must keep working in multiplayer).

- [ ] **Rare desync: a dead unit's command** (found 2026-12-01 23:41, fuzz on alphabeta12 with bots, latency and a slow window 2). Lockstep DESYNC at ticks 1620-1740: one dead SoldierRegular (life 0) had command Chase on the host and Travel on the client; everything else equal (the recorder saw no difference); gone once the body was removed. Both PCs had the same orders. Not seen again in the repeat. Files: `runs\desync-20261201-234150-tick1620-p1/p2.txt`, logs in `runs\_logs\20261201-234014-batch1`. Suspect: an order to a unit that dies in the same tick, or its AI's last chase. 2026-12-03 night: not seen in 3 fuzz runs of 2400 ticks (bots every 300 ms with Shift orders, latency, slow window 2): all identical. Two desync causes fixed that night (a modal window skipped the level update; Shift orders read each PC's keyboard) may have been it. Or the pathfinder history (fixed 2026-12-03 afternoon, PathFinderReset).

- [ ] **Flaky: entity list order differed from tick 1098** (fuzz alphabeta12 with bots, latency, slow window 2; 2026-12-02 12:02, run `runs_fuzz-final`). The state checksum, entity count and draws stayed identical for all 2400 ticks; only the order of the entity list (recorder's "ordered hash") differed. Not in the repeat (`_fuzz-final2`) nor in the morning's fuzz run. The order is the update order, so it could become a desync later: compare the two recordings' order around tick 1098. 2026-12-03 night: order identical in 3 fuzz runs of 2400 ticks.

- [ ] (Low, user: fine unless it causes a desync; the lockstep hash compares angles every 30 ticks and would show it.) **Flaky: idle zombies' angle differed for 10 ticks** (found 2026-12-01, co-op new map `newmap:3,0,5`, 2 windows, bots). Ticks 6-15: 12 idle zombies (WeakA/B/C, Harpy) had the same position but another angle (0/18/342) in window 2; from tick 16 identical again; lockstep's hash (every 30 ticks) saw nothing. Not seen in 2 repeats nor in any other run that day. Suspect: the idle look-around angle at level start (parallel zombies, or a target angle set from a frame-time path). Runs kept in `runs\_spread-coop`.


- [ ] **Idea: teammates' ghosts** (2026-12-03): a building another player placed shows only once its order is applied (after the input delay, or after a pause). Their placement order reaches us earlier through lockstep: show it then as a ghost in their colour.
- [ ] **Desync after a building upgrade** (user, 2026-12-03): Chase was found (control groups, fixed); the upgrade report is still open. Check the evening's other desync segments (replays in W:De MODS map man!) for upgrades.
- [ ] **Check: no "player left" after GAME LOST** (found 2026-12-03 in a 4-player test). 30 s after the colony fell, the host reported "player N left the game" and the others "the host left". Likely fixed 2026-12-03 evening: the stuck check now skips a paused game, and the end screens pause it. Verified for GAME WON; verify with a lost game.
- [ ] **In progress: reload leftovers. A part of a game after an in-process reload does not replay in a fresh process** (2026-12-03).
  - Static state of the game survives an in-process reload, so a PC that reloaded computes differently from a fresh one. In the user's evening, desyncs came back after reloads.
  - Fixed so far: the energy signature and the shot-effect ID draws (LoadLeftovers, SimRandom).
  - Still REPLAY DESYNC AT TICK 30, for example replay `20261203-221709-alphabeta12` (the part after a resync at tick 600). Towers turn from tick 2 in the fresh run, and one zombie angle differs at tick 1.
  - Method: run a session with TestResyncAtTick and DumpEvery=30. Replay the part after the reload with DumpEvery=30, diff the dumps at ticks 1 and 30, and use AngleWatch (WatchEntities) to find who sets the angles.
- [ ] **Old PC: Steam Cloud conflict.** Steam waited on a "cloudconflict" dialog there (test saves). Tests now save into `Saves.tests` (not synced), so it should not come back. On the old PC, keep the local files if Steam asks.

## Next friend game (things to try for real)

- [ ] Start on a **new map** from the lobby (theme, duration, infected).
- [ ] **Save and Exit**, then continue the game later from the lobby.
- [ ] Deliberately **cancel a training** through the queue icon (fixed; check over Steam).
- [ ] **Minimap orders** (right click on the minimap). Never tested with a real other player.
- [ ] **Shift building** (several buildings in a row) after the UI fix.
- [ ] Esc menu during a session (the game keeps running).
- [ ] Look at the **ping line** over the internet (ms, orange/red, "waiting for").
- [ ] **Save (keep playing)** in the host's Esc menu, then continue that save later.
- [ ] **Adaptive input delay** over the internet: the status line shows "delay … ms" when the ping needs more than 133 ms. Does the game stay at full speed, and do orders feel OK?
- [ ] **Catch-up** with a slower PC: the log line "DeterministicClock: N catch-up ticks" shows it working. Does the game stay at full speed for everyone?
- [ ] **Chat in the game:** Enter opens a line, Enter sends. Readable? (Enter no longer jumps to the Command Center in multiplayer.)
- [ ] **Steam friends list** (rich presence): friends see "In a co-op lobby (2/4)" or "Playing co-op (2 players)", grouped as one party. Not tested yet: needs a real Steam lobby.
- [ ] **Map ping:** Alt+click on the map and on the minimap. Do the others see the pulse and the line "X pinged the map"?
- [ ] **Build check:** one player on an older mod version must see "Different mod version" (step 7 of [docs/steam-test.md](docs/steam-test.md)).

## Playability over the internet (phase A)

- [ ] **/resync in a real game** (built 2026-12-01): after an OUT OF SYNC message the host types /resync; everyone reloads the host's save. Check over Steam (bigger saves, slower links).
- [ ] **Reconnect in a real game** (built 2026-12-01): a player who lost the connection joins again (Steam: Join game in the friends list; the host re-opens the Steam lobby for it); 3 s later everyone reloads the host's save with them in it. Check over Steam: does "Join game" show up while the host is in a game?

## Lobby (phase B, remaining)

- [ ] Lobby map preview (built 2026-12-01): a schematic of the map with a coloured dot per settlement start. A picture of the real terrain would need the map generated in the menu (seconds, and the generator's seeded state); later, if wanted.

## Every player their own colony (phase C)

User's decisions (2026-12-01): a player has an own settlement or shares one with others; own settlement = own Command Center, economy, army and research; shared settlement = everything shared.

Research and plan: [docs/phase-c-settlements.md](docs/phase-c-settlements.md) (steps C1–C9).

The host chooses the game mode in the lobby: One settlement (the shared colony, the default), Co-op or Versus.

User's wishes (2026-12-01, afternoon), most urgent first:

- [ ] **Big maps at full zombie density: check in a real game** (one window per PC). Built 2026-12-01: zombies on all cores (deterministic), parallel clock step, recorder checksum and physics positions, drawing next to the logic. Measured with one window, map 512: 100% zombies 28 ticks/s at ~10 frames/s, default density 30 ticks/s at ~58 frames/s. Left at 100%: a drawn frame costs ~50 ms (clock step ~8, logic ~14, physics ~9, drawing ~12). Research and numbers: [docs/parallel-zombies.md](docs/parallel-zombies.md).
- [ ] Equal start in a real game: do the topped-up resource patches (3x3 blocks of stone, iron, gold, trees) look acceptable? Gold near the first Command Center is often scarce on its own (the game keeps minerals away from it).
- [ ] Versus in a real game: the own fog of war (built 2026-12-01: minimap, world overlay, enemy units hidden outside the own vision); check that area damage (Thanatos, Lucifer, grenades) hurts the other settlement and never the own one (built 2026-12-01, not seen yet); do the corner starts feel right?
- [ ] **Unit colours, later (user, 2026-12-01):** blue and green troops are still hard to tell apart. The game's shader only changes the hue and keeps brightness, so blue comes out dark; a brightness boost made blue look pale/ghostly. Ideas: other hues, a coloured ring or banner, boost only the replaced pixels. Screenshot helper: `TestGatherAtTick=150;TestStartDistance=30`.
- [ ] Energy grids per settlement in a real game: the overlay while placing a building shows only the own grid; check it looks right.
- [ ] Settlement colours (user's eyes): units change their accent colour (Rangers' hoods, Soldiers' vests); buildings change their green parts (hue ~90-150 degrees, e.g. the warehouse roof) to the settlement colour, other colours stay (built 2026-12-01; screenshot helper `TestColorAllSettlement=1` on alphabeta12). Is the veteran chevron the right size?
- [ ] Mayor window in a real game: the vote messages ("X voted for Y (1/2)") and the 60 s limit. Sound of the game's own mayor window is not played.
- [ ] Sending resources in a real game: with the own market selected, a panel above the command bar shows buttons per resource and ally (100, Shift 500; 10% is lost). Built and tested through lockstep (2026-12-01); the panel itself was not seen yet (test maps have no market): position, size, readability.
- [ ] Input handled at frame start sees the own settlement, but the network orders of that frame run just before it; check in a real game that build buttons and "not enough resources" messages always match the own stock.
- [ ] A disconnected player's colony stays without orders until they reconnect. User's decision.

## Maps and modes (phase D)

- [ ] End screen in a real game (built 2026-12-01): the table of players replaces the game's four numbers. Readable? "Killed" counts a zombie for the settlement whose start is nearest where it fell (the game does not record who killed it).
- [ ] Maps from the game's editor (later).

## Extras (phase E)


- [ ] Replays: a button in the multiplayer menu to pick and watch a replay (built 2026-12-01 with the ini key `PlayReplay`); faster playback.
- [ ] Host migration when the host leaves (complex, later).

## Housekeeping

- [ ] Keep this list current: add every new problem or wish, and remove what is done (it then goes to the changelog).

## Before a public release (beyond friends)

- [ ] **Sign the mod DLL** so Windows Smart App Control does not block it. For now we assume players have Smart App Control off (user, 2026-11-30). This PC has it on: it blocks unknown unsigned DLLs, also our releases (seen 2026-11-30). `tools/deploy.ps1` rebuilds until a build is accepted, and the test scripts and `release.ps1` refuse a blocked DLL.
  - Advice: Certum "Open Source Code Signing" (about €30–70/year, for individuals, identity check once, cloud signing via SimplySign); signing then goes into `release.ps1`. Alternatives: SignPath Foundation (free for open source, builds via GitHub Actions), a normal OV certificate (€200–400/year). Check prices and conditions first.
  - Signing does not cover TABModLoader (someone else's exe).
  - Never load the DLL in a way that bypasses the check (e.g. from memory): that is evading a security feature.
