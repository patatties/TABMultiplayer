# Multiplayer design and to-do list

Status: decisions made on 2026-11-29. Items marked **(user)** were chosen by the user; items marked **(default)** were chosen on the user's behalf and can still be changed.

## Starting point (what exists)

- Deterministic simulation: identical for 3600 ticks across runs, cameras and machines.
- Lockstep over TCP (tests) and Steam P2P (lobby, invite, save transfer); hash check every 30 ticks.
- One shared colony: all players control the same units (the "shared colony" mode below).

Engine facts that shape the plan:

- The game has **one** player side. `TypeOfTeam` is Player / Neutral / Independent; there is no owner per entity.
- Resources, workers, energy, food, research and fog of war are **global** (one colony per level).
- Separate players therefore need our own ownership layer:
  - an owner per entity, kept in our own table keyed by entity ID;
  - one economy per owner;
  - command checks and colouring that use that owner.
- Every new rule must stay deterministic, so each feature gets an automated multi-instance test.

## Game modes

1. **Shared colony (co-op, 2–4):** everyone commands the same colony. This works today.
2. **Co-op (2–4):** each player has their own colony.
   - Players start close together near the centre; the zombies come from the edges, as usual.
   - No friendly fire and no targeting of allies.
   - Waves scale with the number of players.
3. **Versus (2–4):** players start in the corners and the zombies spawn in the middle.
   - **(default)** Players can attack each other; the last colony standing wins.

## The clock never stops

- No free pause in multiplayer: no tactical pause, and opening menus doesn't pause either.
- **(user)** Pause vote: any player can request a pause; it starts only when every connected player agrees. Each player gets a limited number of pause requests per game (default 3), and any player can resume.
- **Lockstep still waits for the slowest player.** To keep that from becoming a stop:
  - adaptive input delay, based on ping;
  - a lagging player catches up by running extra ticks per frame;
  - a player who can't keep up for more than N seconds is dropped, and the game goes on.
- A player who disconnects drops out and the game continues.
- **(user)** Their colony stays on the map without orders: units keep defending themselves, but nobody can command them. If the player reconnects, they get control back.
- Reconnect, or join a game in progress: the host sends a snapshot (savegame plus tick) and the input from that tick on.
- On a desync the game resyncs instead of only logging it: the host's state is sent and everyone continues from it.

## Lobby

- **One lobby browser** with LAN games (UDP broadcast) and Steam games (friends and public lobbies) in a single list.
- Host, join, invite (Steam overlay) and rich presence ("In lobby 2/4").
- Lobby screen:
  - slots for up to 4 players: name, colour, team, ready;
  - map/mode choice with a preview;
  - settings: difficulty, map size, zombie population, days, game speed;
  - chat;
  - start countdown.
- Checks: same game version, same mod version, same map files.
- The map is sent to anyone who doesn't have it (as with the save transfer now).

## Players in the game

- **(user)** Every player has an own colour, never red (red is the zombies): Blue, Green, Yellow, Purple. A settlement shared by several players uses the colour of its lowest slot. The colour is used for:
  - a tint on units and buildings;
  - minimap dots;
  - selection circles;
  - the name above a player's own units (optional).
- **Player overview** (a panel, maybe on Tab):
  - name, colour, ping, status (OK / lagging / gone);
  - population, army, colony status.
- **(user)** Settlements: a player has an own settlement (own Command Center, economy, army, research) or shares one with other players (everything shared; the mayor is chosen by vote). Several settlements need much bigger maps.
- **(user)** Veteran units keep their colour and get a chevron floating above them, as in C&C Generals.
- Each settlement starts with its own Command Center. Losing it means elimination; the player then becomes a spectator.
- You can select and command only your own units. Allied units are visible and can be inspected.
- **(user)** Economy per player in co-op, plus sending resources to allies (gifting).
- **(default)** Shared vision in co-op. Versus also starts with shared vision; separate fog of war comes later because it is much more work.
- Sending resources to allies (gift / trade).

## Communication

- Chat, with a team channel and an "all" channel.
- Map ping, for example Alt+click, with a marker and a sound for allies.
- "Under attack" alerts for allies: "Blue's colony is under attack" plus a minimap flash.

## Maps

- Co-op maps: start positions near the centre, spawns on the edges.
- Versus maps: start positions in the corners, spawns in the middle.
- **(default)** Approach: the game's map generator with fixed start positions. Maps from the game's own editor can be added later.
- The seed comes from the host, so everyone generates the same map.

## End of the game

- Win conditions:
  - co-op: survive X days or the final wave, together;
  - versus: the last colony standing, or the highest score.
- End screen with statistics per player: kills, buildings, population, losses.

## Extras

- **Replays:** we already record all input, so saving it as a replay file is close to free.
- **Spectator mode**, also for eliminated players.
- **Saving and resuming a multiplayer game** (host save plus lobby restore).
- Bots for testing: random input from 4 instances, as a determinism fuzz test.
- Host migration when the host leaves (later; complex).

## Roadmap (proposed order)

| Phase | What | Why this order |
|---|---|---|
| A | Finish shared colony: real Steam test with 2 accounts, clock without pause, disconnect handling, resync on desync | Playable soon; foundation for everything else |
| B | Lobby: LAN + Steam browser, lobby screen, 4 slots, colours, ready, chat, version checks | Needed for every mode |
| C | Ownership layer: owner per entity, per-player economy, command checks, colours, player overview, no friendly fire | Largest technical risk; needed for co-op and versus |
| D | Maps and modes: co-op and versus maps, spawns, scaling, win conditions, end screen | Builds on C |
| E | Extras: pings and alerts, replays, spectators, reconnect, saving games | Polish |

Each phase ends with an automated test: N instances, determinism check, no stalls.

## Phase A progress (2026-11-29)

- [x] Steam smoke test on one PC: friends-only lobby created, invite dialog opens.
- [ ] Real Steam test with 2 accounts: step-by-step in [steam-test.md](steam-test.md).
- [x] Pause vote (`Net/PauseVote.cs`): in a session, menus and windows no longer pause the game.
  Space or the pause button asks for a pause (3 per player); the other player agrees with Space within 20 s;
  either player resumes. Tested over TCP with two instances: both stopped at about tick 805 for 14 s, resumed,
  stayed in sync, and an unanswered request expired after 20 s.
- [x] Disconnect handling: closed or lost connection, Steam lobby left, or nothing received for 30 s
  (PING every 2 s) marks the other player as gone; the game continues with local input only. Tested by killing
  instance 2: instance 1 ran on to tick 3600, identical to instance 2 up to the kill.
- [ ] Not tested yet: Esc menu keeps running in a session (needs a real player); pause vote over Steam.
- [x] Adaptive input delay and catch-up for a lagging player (2026-11-30).
- [ ] Resync on desync (host sends its state).
- [ ] Reconnect after a disconnect (with the per-player owner layer from phase C, so the colony is theirs again).
