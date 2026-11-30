# To-do

Everything that is still to be done or fixed, most urgent first. Done items move to
[changelog-decisions.md](changelog-decisions.md) and are removed from this list. The full plan is in
[docs/multiplayer-design.md](docs/multiplayer-design.md).

Last updated: 2026-11-30 (new development PC set up).

## Now: finish new-map games and saving (not released yet, commit `46a03fb`)

- [ ] **The Steam Cloud conflict needs the user** (blocks every test). Steam waits on a "cloudconflict" dialog for They Are Billions (see `Steam\logs\console_log.txt`). The cause is test saves. Advice: keep the local files. (Seen on the old PC; the new PC had no conflict on 2026-11-30.)
- [ ] **The generated default ini pauses solo games.** A fresh install writes `RecordTicks = 1800`, `DumpEvery = 30`, `PauseWhenDone = true` (`DefaultFile` in `Config.cs`), so every non-session game records a minute of dumps and then pauses. Friends get this too, because neither `install.ps1` nor the updater writes an ini. Make the default `RecordTicks = 0`; sessions still record (`ForSession` raises it). Existing inis with 1800 need a migration or a note.
- [ ] **Test the full restore scenario:**
  - two windows play a new map and both save on exit;
  - a second session loads that "Co-op …" save;
  - the two windows must be identical.
- [ ] **Find the cause of the early restore desync.** In one test, a loaded new-map save desynced from tick 1:
  - about 150 zombies made a different `RandomWithWeights` choice;
  - three later restore tests were identical, and it was not reproducible;
  - if it comes back, compare `random-calls.csv` of both runs.
- [ ] **Check why the host's and the client's save differ slightly in size** (408 993 vs 408 968 bytes, same game). Saved at a different moment, or different content?
- [ ] **Release** with `tools/release.ps1`, after the restore test.
- [ ] **Host "Save and Exit" ends the game for everyone.** Show a message: "the host saved the game as '…'; continue it via Host game → that save". Today the clients just continue alone.
- [ ] **Saving without exiting** (host), at a tick boundary so the save is consistent.
- [ ] **Lobby: the new-map texts are cut off.** The theme button shows "THE PEACEFUL LO" and the description ends in "infected …". Shorten the names (drop "The ") or use two lines.
- [ ] **Clean up the test saves, with the user's OK.** The "Co-op 2026-11-29 22xx" saves are in:
  - `Documents\My Games\They Are Billions\Saves`
  - `Saves.i2\TABMultiplayer-session`
  - `Mods\TABMultiplayer\pinned-saves` (the 2223 and 2228 copies)
- [ ] **Tests must not touch Steam Cloud.** Test saves end up in the synced Saves folder and cause cloud conflicts. Use a separate save folder for tests, or clean up after every test.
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
