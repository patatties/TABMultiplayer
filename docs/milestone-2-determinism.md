# Milestone 2: game loop, threads, randomness

Researched on 2026-11-28 against game 1.0.14.29 and the TABModLoader v1.1.9 exe and its embedded
DXVision. These notes contain only type and member names, no game code.
Caveat: the loader ships its own DXVision build with extra fault and freeze guards
(`DXFaultGuard`, `DXFreezeWatchdog`, `DXLockDiagnostics`). Behaviour can differ from vanilla.

## Runtime

- .NET Framework 4.x (exe config: v4.0, sku 4.6). The mod targets net472.
- Engine: `DXVision.dll` (C#). Physics: native `DXPhysicsNative.dll` with a Chipmunk-style API
  (`Space_Step`, `Body_*`). It runs on the physics thread.
- The vanilla exe is partly obfuscated (Eazfuscator), and DXVision, DXPlatform_Desktop and
  Steamworks.NET are encrypted inside it. The loader exe is largely deobfuscated.

## Game loop (`DXVision.DXGame`)

| Piece | Where | Rate | Notes |
|---|---|---|---|
| Game clock | `LoadPhysics` → `_TaskGameTime` (task) | 4 ms wall-clock steps | `GameTime += GameSpeed * factor * 4`; `factor` adapts to CPU load (`PhysicsUsageFactor`, `IALogicUsageFactor`) |
| Logic | `UpdateGameLogic` → `_TaskLogic` (task, per frame) | fixed 33.33 ms of GameTime (30 Hz) | catches up in a while loop; `IAIteration` counts ticks |
| Entity update | inside logic tick | | `IsIADeterministic` true → sequential; false → `DXHelper_Task.For` across all cores |
| Physics | `_ThreadPhysic` (thread) | fixed 83.33 ms of GameTime (12 Hz) | `DXPhysicWorld.UpdateDefaultTime` → `Step(1/12)`; `StartUpdatePhysics` and `OnNewPositionComputed` run in parallel `For` loops |
| Scene/visuals | main thread, per frame | framerate | `UpdateSceneObjectParallel` (parallel, visual only) |

Logic and physics already run on fixed GameTime ticks. Only the clock itself depends on
wall-clock time and CPU load.

## A dormant multiplayer mode exists

- `ZXGame.ZXPlayerModeType { Singleplayer, Multiplayer }`, `ZXGame.set_PlayerMode` sets
  `DXGame.IsIADeterministic = IsMultiplayer`.
- When it is set:
  - entities update sequentially;
  - the main loop calls `UpdatePhysics()` synchronously after the logic;
  - `ZXSystem_GameLevel.LoadLevel` seeds `DXBehaviour<BData>.Seed = level.ID` (AI behaviour RNG);
  - `CMovable` uses a simpler, synchronous pathfinding branch.
- Open question: `LoadPhysics` still appears to start the physics thread when the flag is on
  (`_ = IsIADeterministic;` left over). It probably needs a patch so physics runs only in `UpdatePhysics`.

## Sources of nondeterminism

| Source | Count (gameplay namespaces) | Notes |
|---|---|---|
| `DXRandom.Global` | 72 hits / 27 files | `[ThreadStatic]`, seeded from `System.Random` (time). Mostly visuals and sound, **but also gameplay**, e.g. burn chance in `ZXCommand`, `ZXLevelEvent`, `CInfectionNest`, `ContractMercenary` |
| `new DXRandom()` | 3 | seeded from thread id × wall-clock ticks (`ZXGameState.Random`, level random on start screen) |
| `DXBehaviour.GlobalRandom` | | seeded from `Seed`. Deterministic in MP mode, **but shared** across entities, so the call order matters |
| `DXHelper_Task.ExecuteWithDelay` / `ExecuteOnlyAfterTime` | 29 / 14 files | delayed actions via `DXScript` timers. Many are effects only (e.g. ZombieGiant). Check the gameplay ones (`MediKit`, `PickableItem`, `FortressDoor`, `ZXBehaviour`, `ZXLevelEvent`, `CBonusItem`) |
| `DXHelper_Environment.Ticks` / `DateTime.Now` | 10 / 13 | mostly profiling and UI. Check each one |
| foreach over Dictionary/HashSet | 12 / 9 files | insertion-ordered in practice, so a risk only if insertion order differs |
| Parallel physics pre/post loops | `DXPhysicWorld` | per-body work, so probably order-independent. Verify |
| Floating point | everywhere | same exe and native DLL, x64 SSE2: same results on both machines, as long as the order of operations is the same |
| Game clock adaptive factor | `_TaskGameTime` | irrelevant under lockstep: we drive GameTime/ticks ourselves |

## Assessment

Smaller than the FAQ suggests. The engine already has fixed ticks and a deterministic switch
that the developers apparently built for multiplayer. Plan:

1. Enable `ZXGame.set_PlayerMode(Multiplayer)` (or `IsIADeterministic`) and stop the physics
   thread, so all simulation runs in the logic tick.
2. Drive the logic tick from the lockstep scheduler instead of `_TaskGameTime`.
3. Seed `DXRandom.Global` (all threads), `ZXGameState.Random` and level random from the shared seed.
   Better still, split gameplay random from visual random so effects don't consume gameplay numbers.
4. Audit the ~30 delayed-action call sites and the wall-clock reads in gameplay.
5. Milestone 3 test: two runs of the same save in deterministic mode, then compare checksums per tick.

## Milestone 3, round 1 (2026-11-28): built-in flag only

Save `alphabeta12`, restored before every run, 900 ticks (30 s), about 17,400 entities of which about 7,000 have a life value.

- After loading, tick 1 is identical in all runs for every entity with a life value (units, zombies, buildings).
- Decoration (grass, trees, mineral markers) is re-scattered randomly on every load and is not part of the save.
  The checksum now only counts entities with `CLife`.
- SP vs SP and MP vs MP **both** diverge between tick 1 and tick 30 (first rows: zombie positions and ballista
  angles). The flag alone is not enough. MP diverges a bit less (about 545 vs 790 entities at tick 30).
- Logic load (`IALogicUsageFactor`, 1.0 = budget used up): SP average 0.195, MP average 0.29, so about
  **1.5x**, not 4 to 6x, on a 20-thread CPU. Physics runs on the main thread in MP and is not counted here.

Round 2: `SimRandom` seeds `DXRandom.Global` and `DXGuid.New` on the logic tick; dense dumps for ticks 1-60.
Note: `DXGuid.New` is `AggressiveInlining`; if the JIT inlines it, the Harmony patch is skipped at those call sites (watch `seeded IDs` in the log).

## Milestone 3, round 2 (2026-11-28): + seeded random and entity IDs

- 3,516 entities with `CLife`. 22,404 seeded random calls and 127 seeded IDs in 900 ticks, so the patches work.
- First difference moves to **tick 2**, and only 5 entities (ballista/executor angles).
  Ticks 2-6: small float differences in zombie positions (5th decimal). **Tick 7: about 500 zombies at once**,
  a physics step. After 30 s, about 2,900 of 3,516 differ.
- Cause: `GameTime` at the same tick differs per run (advanced in wall-clock steps), and
  `DXPhysicBody.InterpolatedPosition` / `DXPhysicWorld.TimeBodyPosition` depend on it. In deterministic mode physics
  also runs on the main thread at the same time as the logic task.
- Logic load in MP with seeding: about 0.23.

Round 3: `DeterministicClock`. No vanilla clock task or physics thread, one fixed tick per frame on the 33.33 ms grid,
physics strictly after logic.

## Milestone 3, round 3 (2026-11-28): + own clock

- The game runs fine. GameTime is now identical in both runs on every tick. Logic load about 0.22.
- Still diverges at tick 2: turret angles differ by exactly 16 degrees (2 steps of 8).
- Causes:
  - `DXBehaviour<BData>.GlobalRandom` is seeded with `level.ID`, which is a new `DXGuid.New()` on every load.
  - `DXGame._Entities` has a different order on every load (the IDs are the same), so the update order and
    the draws from the shared RNG differ.
  - The same goes for the HashSets in `_EntitiesPerType` and `_ComponentsPerType`.

Round 4: before the first tick, sort `_Entities` by ID (and update `_Index`), re-insert the per-type sets in
ID order, and set the behaviour seed.

## Milestone 3, round 4 (2026-11-28): + sorted entity lists and behaviour seed

- **Ticks 1-11 are bit-for-bit identical**, including list order and IDs.
- Tick 12: 2 Rangers differ in angle (18 degrees = one fixed angle step). At tick 30 still 3 soldiers; at tick 60 about 38 entities,
  at tick 120 about 640 (zombies), at tick 900 about 2,840.
- Still open:
  - `DXLinq.RandomElement()` uses `DXScene.GlobalRandom` (a static field, 18 direct uses + 20 calls);
  - `DXWorldGrid._EntitiesAtCell` per-cell lists are in load order (neighbour and target queries);
  - possibly the order of bodies in the native physics space (`Space_GetBodiesInRadius` etc.).

Round 5: `SceneRandomPatcher` transpiles every read of `DXScene.GlobalRandom` and every `RandomElement()` call to
`SimRandom.SceneRandom()`; grid cell lists are sorted by ID before the first tick.

## Milestone 3, rounds 5-13 (2026-11-28): first fully deterministic runs

Automated test runs (`AutoRun` + `tools/run-tests.ps1`), save `alphabeta12`, deterministic mode.
Sources found and fixed, in order:

| Round | Cause | Fix |
|---|---|---|
| 5 | `DXScene.GlobalRandom` (static field) and `RandomElement()` | transpiler to `SimRandom.SceneRandom()` |
| 6 | physics step runs `DXHelper_Task.For` in parallel; positions move entities between grid cell lists in random order | For loops sequential in the physics step and in the logic tick |
| 6b | nested `DXHelper_Task.For` reuses the `[ThreadStatic]` work-item pool (NullReferenceException, crash) | nested For runs inline |
| 7 | native body order follows load order | re-create bodies in ID order before the first tick |
| 9 | **`DXBehaviour<BData>._GlobalRandom` is `[ThreadStatic]`**; the logic tick runs on a different pool thread each frame | one shared behaviour generator, installed before each entity update and physics step |
| 10 | `ExecuteWithDelay` / `ExecuteOnlyAfterTime` on real time | `SimScheduler` on game time (not triggered in this save) |
| 11 | `DXPool` reuse depends on frame timing | pool disabled in deterministic mode (as in the game's editor) |
| 13 | **decoration (trees, rocks) is re-scattered randomly on every load** and blocks cells, so the static obstacle bodies (`CAccesibleLayer`) differed | level load uses the seeded generators and sequential For on the loading thread |

**Result of round 13: 3 of 3 runs bit-identical for 900 ticks** (state checksum per tick, all 120 physics steps
before and after, all generator counters, 4,374 bodies). Logic load about 0.22.

Diagnostics that helped most: `rng-states.csv` (generator positions around each entity update, which JIT
inlining cannot bypass), `physics.csv` (body hash before and after each native step), `bodies-first-step.csv`.
Remaining test infrastructure issues: two instances at the same time deadlock at start-up (parked);
runs could stall without window input (repaint pump on the UI thread + watchdog nudges).

**Round 14 (60 s): 3 of 3 runs bit-identical for 1,800 ticks** (67,213 seeded calls, 34,993 IDs, 84,318 behaviour draws in every run).


## Milestone 4 (2026-11-28): player input and camera independence

**Input recording/replay** (`InputCapture`): player input reaches the simulation through five UI handlers
(`_OWorld_MouseRightDown`, `OnSelectedTargetForCurrentCommand` via the command buttons, `CancelCurrentCommand`,
`RepairAll`, minimap right click). They run on the UI thread between ticks. In deterministic mode each top-level call
is recorded to `inputs.csv` (tick, handler, selected IDs, mouse world position, entity under mouse, command, target),
runs in the simulation scope, and sees the selection in ID order (`CSelectable.AllSelected` is a hash set of objects
with per-run hash codes). `ReplayInputs` replays them at the same tick with the context restored; confirmation
questions are suppressed. First manual recording: 22 events, all replayed, but the runs diverged at tick 69, before
the first input: **the simulation depended on the camera**.

**Camera dependence** (test: `ModeSequence` entry `MPCAM` = the camera jumps along a fixed path every second):

| Cause | Fix |
|---|---|
| `DXWorldGrid.VisibleCells` gates hit effects and zombie sounds that draw seeded random numbers | inside the simulation all cells are visible (`FieldReadPatcher`) |
| `SysSoundSystem` shuffles sound variants with `DXRandom.Global` | sound code runs outside the simulation scope |
| `CMovable` scales the walk force with `CSprite._CurrentFactorFrame`, computed only in the render update of on-screen sprites | computed fresh in the simulation (same formula, game time) |
| render update sets `Position = Body.InterpolatedPosition` only for on-screen entities | all dynamic entities are interpolated before each tick (render write becomes a no-op) |
| `SceneObject.IsPixelAreaVisible` / `SkipRenderingInNextFrame` gate blood/death effects, fire, ... | always visible inside the simulation |

Result: static vs moving camera identical up to tick 879 of 900 (was 5); two moving-camera runs identical for 900 ticks.
Remaining: one behaviour decision of a zombie at tick 877 differs (not a random draw); still to find.
Also found: the round-7 body rebuild never matched a body (removed); native mass/type/mask getters crash for some bodies.

Two more camera dependences, found with `EntityProbe` (all fields of one entity per tick; `TraceEntity` in the ini):
- `CSprite.CheckIfIsBeingPulled` (a pushed unit switches to its walk animation and `MovementMode = Walk`) runs in the
  sprite's render update, i.e. only on screen. It now runs for all sprites that can be pulled before each tick; the render call is skipped.
- (Harmless differences ruled out: wheat entities created via `InvokeOnFinishFrame` get unseeded IDs, which shifts list
  indices but does not affect the simulation; the raw render field `_CurrentFactorFrame`.)

**Result (round 23): static camera and two different moving-camera paths, 3 of 3 runs bit-identical for 1,800 ticks.**

## Milestone 4, replay round (2026-11-29)

Recording 2: 3,600 ticks, 57 inputs. Replay fixes:
- **Replay timing**: `Build` adds its building via `InvokeOnStartFrame`. Replaying inside the clock step pushed it one
  tick later. The replay now runs in a prefix on `DXGame.StartFrame`, before that queue, where real input lands.
  Identical up to tick 1362 (was 467).
- Re-playing the same recording with several camera paths showed static-vs-static divergence too: **the first run of
  each series differed** (the user had dragged that window to another monitor, so a different frame rate).
  Cause: work that simulation code queues (`InvokeOnStartFrame` / `InvokeOnFinishFrame` / physics queue), e.g.
  colonists spawned when a building is enabled, ran outside the simulation scope, so it got random IDs and update
  positions. Actions queued by simulation code are now wrapped to run in the simulation scope (`QueuedSimActions`).
  Result: 3 of 3 replays bit-identical for 1,400 ticks. They differ from recording 2 (made with the old build),
  so a new recording is needed for the final check.

**Milestone 4 result (recording 3, made with the current build):** 3,600 ticks, 37 player inputs (24 commands with a
target including building, 11 right clicks, 2 repair-all), with camera movement and window dragging. Replayed three times
(static camera, two moving-camera paths): **all three replays bit-identical to the recording and to each other for all
3,600 ticks.** Note: the seeded ID counter (45,997 vs 45,998) and the queued-action counter (30,083 vs 30,085) differ
slightly between recording and replay without any state difference. Likely UI-side work during live play; watch this.

## Milestone 5: two instances over the network (net-1c, 2026-11-29)

- Two game instances on one PC, lockstep over TCP on loopback (port 27750, input delay 4 ticks).
  The host feeds recording 3 (37 player inputs) into the lockstep as its own input; the client gives no input.
- Hash exchange every 30 ticks: "in sync" for all 3600 ticks, no DESYNC.
- Host and client runs identical for 3600 ticks (state checksum, ordered hash, entity count),
  and identical to the local replay of recording 3 (`_replay-3`).
- Fixes needed for the second instance: private copy of ZXGame.dxgal, own save folder `Saves.i2`
  (the save's password depends on its file name), crash flag cleared before each instance start.
- Watchdog now also reports error dialogs, menu/loading stalls, and ERROR/DESYNC lines from the mod logs live.
