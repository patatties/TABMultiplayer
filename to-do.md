# To-do

Everything that is still to be done or fixed, most urgent first. Done items move to
[changelog-decisions.md](changelog-decisions.md) and are removed from this list. The full plan is in
[docs/multiplayer-design.md](docs/multiplayer-design.md).

Last updated: 2026-12-01 (phase C decisions).

## Now

- [ ] **Smooth drawing above 30 FPS** (user, 2026-12-01: the game looks like 30 FPS even at a higher frame rate). Cause (from the code): our deterministic clock moves `GameTime` in whole ticks (33.3 ms), and the game draws moving things from `GameTime`, so they move only 30 times a second; vanilla moves `GameTime` in 4 ms steps. Fix: a client-side draw time between two ticks (looks only, never read by the simulation). Also helps when ticks are slow: smooth, though the game itself still runs slower.

- [ ] **Release candidate ready, not released** (2026-12-01, 13:25): commit 6d04186 (build 09C0E485C0FE when tested) with game modes, co-op/versus, mayor bonuses per settlement, swarm spreading, equal starts, the big-map speed-up and the new unit colours. Tests all identical: new map with camera follow, settings variation, restore 3 batches (15 of 15 pairs), co-op 3 players (settlements 1,1,2) with bots and a mayor vote, versus with bots and 40 ms latency; `RenderSmoothness` totals 0–9%. Claude's release command was blocked by the permission system: the user decides (run `.\tools\release.ps1`). Since then: energy grid per settlement (tested: co-op 512 with bots, co-op restore, one settlement; all identical, `RenderSmoothness` 3–5%).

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

- [ ] **Desync safety net (resync):** the host sends its state and everyone continues from it. It must stay loud (a message and the log), because the user does not want correction as the solution.
- [ ] **Reconnect** after a disconnect: the host sends a snapshot plus input. Needs phase C, so the colony is theirs again.

## Lobby (phase B, remaining)

- [ ] A map preview in the lobby.

## Every player their own colony (phase C)

User's decisions (2026-12-01): a player has an own settlement or shares one with others; own settlement = own Command Center, economy, army and research; shared settlement = everything shared.

Research and plan: [docs/phase-c-settlements.md](docs/phase-c-settlements.md) (steps C1–C9).

The host chooses the game mode in the lobby: One settlement (the shared colony, the default), Co-op or Versus.

User's wishes (2026-12-01, afternoon), most urgent first:

- [ ] **Big maps at full zombie density** still run at ~11 ticks/s (two windows, one PC): ~22,000 zombies updated one by one (~35 ms), physics ~7 ms, our clock step ~14 ms and recorder ~14 ms (test setting DumpEvery 30), and drawing waits for the logic (~32 ms). A game 3x slower is not workable (user, 2026-12-01). **User's choice: zombies in parallel, deterministic** (use the PCs' cores): phase A every zombie updates in parallel, writes outside the zombie deferred, random per (tick, ID); phase B the deferred writes in ID order. Research of the shared state in a zombie's update first. Other levers: cheaper clock step and recorder off in real games, drawing overlapping the logic, measure on one window per PC.
- [ ] Equal start in a real game: do the topped-up resource patches (3x3 blocks of stone, iron, gold, trees) look acceptable? Gold near the first Command Center is often scarce on its own (the game keeps minerals away from it).
- [ ] Versus in a real game: own fog of war per settlement (now everyone sees everything), area damage (explosions) does not hurt the other settlement yet, and whether the corner starts feel right.
- [ ] Alerts ("Our units are being attacked!") come for every settlement's units; make them per settlement (also in phase E).
- [ ] A fallen settlement's players can only watch; a real spectator mode (free camera over the whole map, see everyone) comes with phase E.
- [ ] **Unit colours, later (user, 2026-12-01):** blue and green troops are still hard to tell apart. The game's shader only changes the hue and keeps brightness, so blue comes out dark; a brightness boost made blue look pale/ghostly. Ideas: other hues, a coloured ring or banner, boost only the replaced pixels. Screenshot helper: `TestGatherAtTick=150;TestStartDistance=30`.
- [ ] Energy grids per settlement in a real game: the overlay while placing a building shows only the own grid; check it looks right. The game's placement preview (`_LayerEnergyPreview`) is per PC and also counts in the build check of others' orders, a possible desync source to look at.
- [ ] Settlement colours (user's eyes): units now change their own accent colour (Rangers' hoods, Soldiers' vests) to the settlement colour, like the game's veteran look; blue comes out pale on Rangers. Buildings: the red banners did not visibly change yet (source colour guessed); find the right accent colour per building, or another way to mark buildings. Is the veteran chevron the right size?
- [ ] Mayor window in a real game: the vote messages ("X voted for Y (1/2)") and the 60 s limit. Sound of the game's own mayor window is not played.
- [ ] Sending resources to allies (gifting). User's decision.
- [ ] Colonists walking between buildings (SysColonists) walk to any settlement's buildings (looks only).
- [ ] Wonders (`MaxInstances`) count over all settlements.
- [ ] Inspect allied units and buildings (click to see their info without commanding them). C2 blocks selecting them completely for now.
- [ ] Input handled at frame start sees the own settlement, but the network orders of that frame run just before it; check in a real game that build buttons and "not enough resources" messages always match the own stock.
- [ ] No friendly fire, and no targeting of allies.
- [ ] Player overview (Tab): name, colour, ping, status, population, army.
- [ ] A disconnected player's colony stays without orders. User's decision.

## Maps and modes (phase D)

- [ ] Co-op: spawns at the edges, waves scale with the number of players.
- [ ] Versus: spawns in the middle? Doom villages and giants are placed by the game relative to its own centre start only: check they are not too close to a corner base.
- [ ] Shared vision (co-op and, for now, versus). Separate fog of war comes later.
- [ ] Win conditions and an end screen with statistics per player.
- [ ] Maps from the game's editor (later).

## Extras (phase E)

- [ ] Chat: team channel (now one channel for all players; teams only matter in versus).

- [ ] "Under attack" alerts per player (needs phase C: own colonies).
- [ ] Replays: save the recorded input as a replay file.
- [ ] Spectator mode, also for eliminated players.
- [ ] Host migration when the host leaves (complex, later).

## Housekeeping

- [ ] Keep this list current: add every new problem or wish, and remove what is done (it then goes to the changelog).

## Before a public release (beyond friends)

- [ ] **Sign the mod DLL** so Windows Smart App Control does not block it. For now we assume players have Smart App Control off (user, 2026-11-30). This PC has it on: it blocks unknown unsigned DLLs, also our releases (seen 2026-11-30). `tools/deploy.ps1` rebuilds until a build is accepted, and the test scripts and `release.ps1` refuse a blocked DLL.
  - Advice: Certum "Open Source Code Signing" (about €30–70/year, for individuals, identity check once, cloud signing via SimplySign); signing then goes into `release.ps1`. Alternatives: SignPath Foundation (free for open source, builds via GitHub Actions), a normal OV certificate (€200–400/year). Check prices and conditions first.
  - Signing does not cover TABModLoader (someone else's exe).
  - Never load the DLL in a way that bypasses the check (e.g. from memory): that is evading a security feature.
