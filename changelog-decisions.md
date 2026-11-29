# Changelog and decisions

Decisions and bigger changes, newest first. Small fixes stay in the git history only.

- **Who:** *user* (Patatties) or *Claude* (decided on the user's behalf; the user can still overrule it).
- **Kind:** **Decision** (a choice about what or how) or **Change** (a bigger piece of work that landed).
- Each entry says why, and links the commit or doc where useful.

---

## 2026-11-29

| Who | Kind | What | Why |
|---|---|---|---|
| Claude | Change | **Camera desync fixed** ([RenderPosition.cs](src/TABMultiplayer/Determinism/RenderPosition.cs)). In multiplayer the render no longer sets `Position` for on-screen units; the clock already sets it for all units each tick. Camera-follow test: 4 runs, 6 of 6 pairs identical for 3600 ticks. | Root cause, found with the new `AngleWatch`: the render's Position update moves an on-screen unit to a new grid cell a frame earlier, so the order inside that cell's list differs between players. A Titan then picked a different zombie as its target (tie in the target search), which gave it a different angle. |
| user | Change | Found while playing: a gold pile picked up in one window **stayed on the ground in the other**, whose camera was elsewhere. Also: after one window was closed the other kept running. That is by design ("the other player left, you continue on your own"), but it wasn't obvious. | |
| Claude | Change | **Fixed a notification desync**. `SysEventManager` (minimap markers and "under attack" messages) and the `ZXMapEvent` constructor now run in the presentation scope, like the sound system. Replaying the user's session with a following camera: before the fix, desync every run (IDs from tick 1999); after it, 4 runs and 6 of 6 pairs identical, with ID counters equal. | Root cause: the game only creates a map event when the spot is *not* on the local screen (`ShouldNotifyOnMiniMap` checks the camera), and its constructor drew an ID from the simulation generator. After that, every new entity got a different ID on one machine. The gold pile was the visible symptom; a harpy attack notification was the cause. |
| Claude | Change | Desyncs show up sooner. `ticks.csv` records the seeded draw counters (ids, random, scene, behaviour), `compare-runs` reports the first tick where they differ, and the lockstep hash includes them. | This desync stayed invisible for 277 ticks, because pickable items and IDs are outside the CLife checksum. |
| user | Change | Found while playing (game-breaking): after **Chase**, **Target priority** or **Train**, a target panel opened and the units could only get new orders after pressing Cancel. Delay and jitter were fine. | |
| Claude | Change | Fix in `InputCapture`. A deferred command button now does the game's own UI cleanup right away (`_WasCurrentCommandActivated`, then `CancelSelectingTarget` and `UpdateCommands`, with the same Shift and multiple-use rules). A right click while a command waits is UI only, so it runs locally instead of going through lockstep. Cancel updates the UI at once. After the other player's command is applied, the local command panel is rebuilt. | Deferring `OnSelectedTargetForCurrentCommand` also skipped its UI part, so the local player stayed in "select a target" mode. |
| Claude | Change | `UiTest` hook (`run-tests -Actions "..:N:UiTest"`): presses Chase and SetTargetPriorityNearest the way a button does, cancels a waiting Attack with a right click, and checks again after lockstep. Old code: 4 FAILs per window, matching the bug. Fixed code: all PASS, and the windows stay identical for 3600 ticks. | So Claude can check UI behaviour without the user. |
| user | Change | Hand tests with `play-two.ps1` after the render fixes. Session 1: 3000 ticks, 38 right-clicks. Session 2: 5400 ticks, 75 orders (49 right-clicks, 23 button commands across about 10 command types, 3 repair orders). Both stayed **identical on every tick**, with no errors. Smoothness peaked at 18% (limit 30%). The user found it played fine. Not covered yet: pause vote, minimap orders, a player leaving. | Confirms the camera-desync fix with real play. |
| user | Decision | Claude should be able to validate visual behaviour itself, so it can work more autonomously. Suggested recording the window and analysing the video. | |
| Claude | Change | `RenderSmoothness`: measures for every on-screen moving unit whether the drawn position reverses direction from frame to frame. It logs every 10 s and raises an ERROR above 30%, which `run-tests` reports like a desync. Calibrated against the old bug with `TestRenderNoDisplayPosition`: jitter scored 56%, normal drawing 0.7–15.7% depending on the scene. | Gives a hard number instead of a judgement by eye. |
| Claude | Decision | Jitter is checked with an in-game measurement, not with video. Screenshots (or frame sequences) are only used for things that show in a single image, such as menus, messages and graphical glitches. | The in-game measurement knows the exact drawn position of every unit in every frame, with no noise from compression, UI or camera, and it needs no ffmpeg. |
| user | Change | Found while watching a test: after the first fix, every moving unit **jittered** back and forth along its path. | |
| Claude | Change | The render's position write is now **display only**. It writes the `_Position` field without a grid or cell update, and the simulation value is restored before `UpdateGameLogic` and at frame start. Units are drawn smoothly again, and the camera test is still 6 of 6 identical. | The clock's per-tick position and the physics step (12 per second) don't line up, so the raw simulation position jumps. The render's smoothing must stay, but the simulation must never see it. |
| Claude | Change | `AngleWatch` diagnostics (`WatchEntities = id,id`): logs every Angle/TargetAngle change of chosen entities, with tick, thread, callers and target. | Light enough not to disturb the timing. The heavier probes made the desync disappear. |
| user | Decision | Joining over Steam only in the lobby **before** the game starts, never during a match. | The game is set up for the players in the lobby. |
| Claude | Change | The host closes the Steam lobby when the game starts (`SetLobbyJoinable(false)`, "Join game" removed from the friends list). | Implements the decision above. |
| user | Decision | Desync correction: the host holds the truth, and on a desync everyone continues from the host's state. | |
| Claude | Decision | Build that correction only **after** the current camera desync is fixed, as a safety net that still logs every desync. | This desync happens all the time (the camera is always on your own troops), so correcting it would mean a hitch every few seconds. A correction would also hide new bugs. |
| Claude | Change | `tools/play-two.ps1` runs two windows on one PC over TCP for hand testing, with AutoRun play mode (loads the save, then leaves it to the player). It records a checksum per tick, entity dumps and orders, and compares the two runs afterwards. | The user wanted to test by hand. |
| Claude | Change | Found by hand testing: a **desync when a player's camera follows their own troops**. Reproduced automatically with the test switches `TestKeepLocalSelection` and `TestCameraFollowSelection`. Only unit **angles** diverge (Titan at tick 1597, soldiers around 3081); positions stay identical. Same result in every run. The cause is still open. | The first real desync since milestone 5. |
| Claude | Change | Before applying network orders, all dynamic entities are put on the same interpolated position, on screen or not. | The render moves on-screen units between ticks and orders read `Position`. It didn't fix the angle desync, but it removes a camera dependency. |
| user | Decision | Keep a backup of TABModLoader in case the author unpublishes it. | Without the loader, the mod can't be installed. |
| Claude | Change | Private repo [patatties/TABModLoader-backup](https://github.com/patatties/TABModLoader-backup) holds a full mirror of codeberg.org/JKstring/TABModLoader (all tags, v1.1.0–v1.1.9) and release `v1.1.9-backup` with `ModLoaderUpdate.zip` (SHA256 `3b4a0860…c12b`, checked after uploading). | Backup of the exact loader version we test against. |
| Claude | Decision | The loader backup goes in a **separate private repo**, not in the mod repo, and the exe is a release file rather than part of git history. | The source is MIT, but the release exe contains Numantian's engine code. Keeping it apart means the mod repo can go public later, and the backup can be deleted cleanly. |
| user | Decision | Keep this file up to date with every decision and bigger change. | One place to see what was decided and why. |
| user | Decision | The project goes on GitHub. | User asked. |
| Claude | Decision | The GitHub repo is **private** ([patatties/TABMultiplayer](https://github.com/patatties/TABMultiplayer)). Pushing is fine; making it public is the user's call. | The user wanted privacy earlier, and private is the reversible choice. |
| Claude | Change | Install guide for players with only the Steam game ([docs/install.md](docs/install.md)). `tools/package.ps1` makes a zip with only the DLL and ModInfos.json (`c43a68c`). | A friend needs the loader and the mod without the repo. |
| Claude | Decision | Friends get the mod as a zip from the host, not from the repo. | The repo is private, and both players need exactly the same build. |
| Claude | Change | Pause vote ([Net/PauseVote.cs](src/TABMultiplayer/Net/PauseVote.cs)) and disconnect handling in Lockstep: PING every 2 s, and a player counts as gone after a closed or lost connection, leaving the lobby, or 30 s of silence. Lockstep protocol version 2. Tested with two instances over TCP (`f3f255b`). | Phase A: the clock never stops, and a player leaving must not freeze the game. |
| user | Decision | **Pause vote** instead of no pause at all. Any player can ask, everyone must agree, and either player can resume. | |
| Claude | Decision | The details of the vote: 3 requests per player per game, the other player has 20 s to agree, and Space or the pause button is the vote key. Menus and windows no longer pause in a session. | They fill in the user's choice. Reusing the game's own key means no new UI. |
| user | Decision | A player who disconnects keeps their **colony on the map without orders**. It is not removed and not handed to an ally. | |
| user | Decision | Co-op economy is **per player**, plus sending resources to allies (gifting). | |
| Claude | Decision | Versus: players **can attack each other**, and the last colony standing wins. | Simplest rule that makes versus a real versus. |
| Claude | Decision | **Shared vision** in co-op, and at first in versus too. Separate fog of war comes later. | Fog of war per player is a lot of engine work. |
| Claude | Decision | Maps come from the game's **map generator with fixed start positions**. Maps made in the editor come later. | No dependency on hand-made maps. The seed comes from the host. |
| Claude | Change | Steam smoke test on the user's PC (approved by the user): the lobby is created and the invite dialog opens. | First real run of the milestone 6 code. |
| Claude | Change | Multiplayer design and roadmap, phases A–E ([docs/multiplayer-design.md](docs/multiplayer-design.md), `0fa037e`). | A plan for everything after shared-colony co-op. |
| Claude | Change | Milestone 6: Steam lobby co-op with a friends-only lobby, invite, save transfer, and lockstep over Steam P2P (`349b6bd`). | Play over the internet without port forwarding. |
| Claude | Change | Milestone 5: lockstep over TCP between two instances, in sync for 3600 ticks (`ffb8a8b`, `dc5e38d`). | Proves the network model before Steam. |
| Claude | Decision | **Lockstep**: only player commands are exchanged, with an input delay of 4 ticks and a hash check every 30 ticks. | The game state is far too big to stream, and lockstep needs only input. |

## 2026-11-28

| Who | Kind | What | Why |
|---|---|---|---|
| Claude | Change | Milestone 4: player input is recorded where the UI hands it to the simulation, and replays bit-identically for 3600 ticks, with the camera still or moving (`ae51e6c`). | The base for sending input over the network. |
| Claude | Decision | The simulation no longer depends on the camera: all cells are visible and every object counts as on screen. | Otherwise two players looking at different places drift apart. |
| Claude | Change | Milestone 3: the simulation is deterministic, and runs stay bit-identical for 1800 ticks. This took a seeded random, an own clock, sorted entity lists, sequential physics, and DXPool off ([docs/milestone-2-determinism.md](docs/milestone-2-determinism.md)). | Lockstep is impossible without it. |
| Claude | Decision | We drive the game clock ourselves: one fixed tick per frame, with physics after logic. | The vanilla clock depends on wall time and threads. |
| Claude | Change | Test infrastructure: AutoRun, run-tests.ps1 (parallel instances, watchdog, stall detection), and run comparison. | Unattended determinism tests. |
| user | Decision | TABModLoader 1.1.9 is installed in place of `TheyAreBillions.exe`. The original is backed up in `C:\Mods\_backup`. | The mod needs a loader. |
| user | Decision | The project stays private: local commits only (changed on 2026-11-29, see above). | |
| Claude | Decision | The repo contains **only our own code**. Decompiled game code, game DLLs and saves stay in `C:\Mods\...`, outside the repo and OneDrive. | Copyright, and to keep game files out of OneDrive sync. |
| Claude | Change | Milestone 1: an empty mod that loads through TABModLoader and writes a log (`7e136b5`). | Starting point. |
