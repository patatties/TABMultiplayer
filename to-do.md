# To-do

Everything that is still to be done or fixed, most urgent first. Done items move to
[changelog-decisions.md](changelog-decisions.md) and are removed from this list. The full plan is in
[docs/multiplayer-design.md](docs/multiplayer-design.md).

Last updated: 2026-12-01 (phase C decisions).

## Now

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

Settlements are switched on with the ini `Settlements = true` (host) until phase C is playable; friends still play one shared colony.

User's wishes (2026-12-01, afternoon), most urgent first:

- [ ] **Big maps at full zombie density** still run at ~11 ticks/s (two windows, one PC): ~22,000 zombies updated one by one (~35 ms), physics ~7 ms, our clock step ~14 ms and recorder ~14 ms (test setting DumpEvery 30), and drawing waits for the logic (~32 ms). Next levers: let drawing overlap the logic tick again (the game's own design), cheaper recorder in real games, measure on one window per PC.
- [ ] **Game mode in the host screen:** One settlement (today's shared colony), Co-op (several settlements together) or Versus (several settlements against each other). The game logic follows the mode; it replaces the ini switch `Settlements`.
- [ ] **Mayor bonuses never count for all settlements:** a mayor's unit and building stat bonuses (`ZXDefaultParams.ApplyMods`) only for the own settlement (a params copy per settlement, entities point at their own copy).
- [ ] **Bigger map from 2 settlements on.**
- [ ] **Swarms spread evenly over all settlements** (deterministic).
- [ ] **An equal economic start for every settlement:** resources (stone, iron, oil, gold, trees, grass) must be within reach of every settlement, not only the first.
- [ ] Versus: settlements can attack each other (hostility by settlement, not only zombie vs. human); the last settlement standing wins.
- [ ] Alerts ("Our units are being attacked!") come for every settlement's units; make them per settlement (also in phase E).
- [ ] A fallen settlement's players can only watch; a real spectator mode (free camera over the whole map, see everyone) comes with phase E.
- [ ] Settlement colours in a real game: is the tint on units and buildings strong enough (or too strong)? Is the veteran chevron the right size? Chat and pings still use the player's own colour? (user's eyes)
- [ ] Mayor window in a real game: the vote messages ("X voted for Y (1/2)") and the 60 s limit. Sound of the game's own mayor window is not played.
- [ ] Sending resources to allies (gifting). User's decision.
- [ ] Energy grids of two settlements that touch probably power each other's buildings (coverage is one map layer). Check, and filter by owner if needed.
- [ ] Colonists walking between buildings (SysColonists) walk to any settlement's buildings (looks only).
- [ ] Wonders (`MaxInstances`) count over all settlements.
- [ ] Inspect allied units and buildings (click to see their info without commanding them). C2 blocks selecting them completely for now.
- [ ] Lobby: the settlement button cycles 1–4 even with 2 players ("No. 3"); it is renumbered at the start. Maybe cycle only to the number of players.
- [ ] Input handled at frame start sees the own settlement, but the network orders of that frame run just before it; check in a real game that build buttons and "not enough resources" messages always match the own stock.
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
