# To-do

Everything that is still to be done or fixed, most urgent first. Done items move to
[changelog-decisions.md](changelog-decisions.md) and are removed from this list. The full plan is in
[docs/multiplayer-design.md](docs/multiplayer-design.md).

Last updated: 2026-11-30 (restore desync fixed, release, Smart App Control).

## Now: finish new-map games and saving

- [ ] **Lobby: the new-map description is still cut off** for long combinations ("New map: Peaceful Lowlands, 150 days, infected medi"). The buttons are fine now (text over two lines). Clients only see the description, so it matters for them: shorten it or give it two lines.
- [ ] **Check the "host saved" message on a client.** When the host saves, it now sends the save name (seen in the host log); when the host then leaves, the client should show "The host saved as ... and left". Not yet seen on a client: in tests both windows close at the same time. Try it in the next friend game, or add a test trigger.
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

## Before a public release (beyond friends)

- [ ] **Sign the mod DLL** so Windows Smart App Control does not block it. For now we assume players have Smart App Control off (user, 2026-11-30). This PC has it on: it blocks unknown unsigned DLLs, also our releases (seen 2026-11-30). `tools/deploy.ps1` rebuilds until a build is accepted, and the test scripts and `release.ps1` refuse a blocked DLL.
  - Advice: Certum "Open Source Code Signing" (about €30–70/year, for individuals, identity check once, cloud signing via SimplySign); signing then goes into `release.ps1`. Alternatives: SignPath Foundation (free for open source, builds via GitHub Actions), a normal OV certificate (€200–400/year). Check prices and conditions first.
  - Signing does not cover TABModLoader (someone else's exe).
  - Never load the DLL in a way that bypasses the check (e.g. from memory): that is evading a security feature.
