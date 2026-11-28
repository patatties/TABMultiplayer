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
