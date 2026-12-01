# To-do

Everything that is still to be done or fixed, most urgent first. Done items move to
[changelog-decisions.md](changelog-decisions.md) and are removed from this list. The full plan is in
[docs/multiplayer-design.md](docs/multiplayer-design.md).

Last updated: 2026-12-01 (phase C decisions).

## Now

- [ ] **Flaky: idle zombies' angle differed for 10 ticks** (found 2026-12-01, co-op new map `newmap:3,0,5`, 2 windows, bots). Ticks 6-15: 12 idle zombies (WeakA/B/C, Harpy) had the same position but another angle (0/18/342) in window 2; from tick 16 identical again; lockstep's hash (every 30 ticks) saw nothing. Not seen in 2 repeats nor in any other run that day. Suspect: the idle look-around angle at level start (parallel zombies, or a target angle set from a frame-time path). Runs kept in `runs\_spread-coop`.

- [ ] **Release candidate ready, not released** (2026-12-01, 19:03): commit 7e2e7f2 (build B9D97D56F0B4 when tested). Since the last release: game modes (one settlement / co-op / versus), mayors per settlement, swarm spreading, equal starts, energy grids per settlement, start layout (versus corners, co-op around the middle), zombies on all cores, drawing next to the logic, smooth drawing above 30 FPS, alerts and building limits per settlement, versus area damage, the energy-preview desync guard. Release tests on this build, all identical: new map with settings variation (camera follow), restore 3 batches (15 of 15 pairs), versus on 512 with bots and 40 ms latency, co-op 3 players (settlements 1,1,2) with bots and a mayor vote; `RenderSmoothness` 1-5%, stalls under 1%. The user decides: run `.\tools\release.ps1`.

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

- [ ] **Waves: path searches are slow in multiplayer** (found 2026-12-01). Multiplayer mode searches every zombie's path at once (synchronous A*, needed for lockstep), ~28 ms each on a 256 map; a big wave asks ~20 per tick: ~580 ms of work per tick spread over the cores, the logic took ~140 ms per tick in the final swarm (two windows on one PC). Was there before (one by one it was worse). Idea: a flow field per Command Center (one distance map, every zombie walks downhill), or deterministic delayed path results.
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
