# Deterministic parallel zombies (research, 2026-12-01)

Goal (user's choice): update zombies on all cores while every PC computes exactly the same result. Big maps
(512, 100% zombies, ~22,000 zombies) run at ~11 ticks/s today because lockstep updates every entity one by one.

Names and line numbers refer to the loader's decompile (`C:\Mods\TAB-decompiled`, not in this repo).

## Per zombie per tick

- `DXEntity.Update` runs `OnUpdate` and then the `EventOnUpdate` handlers. The handlers come from these components:
  - `CLife`
  - `CMovable`: every tick, the main work every 2nd tick
  - `CBehaviour`: every 2nd tick, root behaviour `ZXBehaviour.RootZombie`
  - `CInvisibleWhenNotWatched`, `CActivitySound`, `CMiniMapInfo`
- `Zombie.OnUpdate` does its own work every 30th tick.
- `ZXEntity.OnUpdate` updates the minimap every 3rd tick.
- Cost: 35 ms for 22k zombies is about 1.6 µs per zombie, so most zombies are close to idle cost.
  - A large share of that is fixed overhead per entity: the event invoke, try/catch, our Harmony prefix and finalizer on `UpdateEntityIsolated`, and the LINQ in `DXBehaviour.Run`.
  - Measure before building.

## Shared state a zombie touches

| What | Where | Plan |
|---|---|---|
| Behaviour random: one shared stream (idle choice, roaming position up to 80 draws) | `DXBehaviour._GlobalRandom`, `GetRandomRoamingPosition`, `RandomWithWeights` | Random per (tick, entity ID): redirect `genrand_uint32` on a worker thread to a `[ThreadStatic]` per-entity generator |
| `DXRandom.Global` (activity scan every 120 ticks; bleed and death effects) | `ZXEntity.DetectCellWithActivity`, `VisualEffects.Show*` | Same per-entity random; effects deferred |
| IDs (effects, venom projectile) | `VisualEffects.ShowOnUnit` (forces an ID), `DXPool.New` | Defer to phase B |
| Hit on a target: damage, attacked flags, events, bleed, push force, building infection | `ZXCommand.PerformAttackEffectOnTarget` | Phase A decides; phase B runs the original method in ID order |
| Future damage (overkill bookkeeping, clamped at 0) | `BData.Reserve/Settle/ConsumeFutureDamage`, `CLife._FutureDamage` | Defer, or per zombie and apply in ID order |
| Area attacks (giants) use a list on the singleton command | `ZXCommand._EntitiesInEffectArea` | Per thread, or defer |
| Death: gold, dead count, sounds, effects, grid cell, bonus entities | `CLife` death part | Defer completely |
| Activity layer: written on attacks, read by other zombies | `ZXLevelState.AddActivity`, `DetectCellWithActivity`, `UpdateActivityCell` | Buffer the adds, apply in phase B |
| Neighbours' `AttackCommandCenter` read, own flag set | `CheckNearZombiesToAttackCommandCenter` (every 119 ticks) | Buffer the own write, or snapshot |
| Pathfinder: one shared instance | `DXWorldGrid.FindPath` uses `PathFinders[size][0]` | One pathfinder per worker thread |
| Post-method queues (`InvokeOnStartFrame/FinishFrame`): order = append order | `DXGame` | Per-zombie buffers, appended in ID order |
| Sounds | `SysSoundSystem.PlaySound*` | Queue in phase B, or drop in phase A |
| Minimap dots | `SysMiniMapUpdater.UpdateEntityMinimap` | Presentation only, harmless |
| Our mod: SimRandom expects the logic lock; `_currentEntity` and the counters are plain statics | `Determinism/SimRandom.cs` and others | A `[ThreadStatic]` "parallel phase" state |

### Stable during the zombie phase

These are safe, provided humans and buildings update in their own (sequential) phase and phase A never moves anything:

- the world grid lists;
- enemies' positions and life;
- building `Infected`;
- the fog layers.

### Locks

None decides an outcome. The exceptions are the queues and the future-damage clamp, which are covered above.

## Design

1. Non-zombies update sequentially as now, in their own phase.
2. **Phase A:** all zombies in parallel. A zombie only changes itself. Everything outside itself goes into its own buffer.
   Random comes from its own (tick, ID) generator.
3. **Phase B:** the buffers in ID order, on one thread: hits, deaths, effects, IDs, activity, queued frame work.

The result is the same on every PC, but not the same as the old sequential order: old replays no longer match.

## Hardest parts

- Splitting hits and deaths into "decide" and "apply". The easiest way: phase B runs the game's own method for the rare events.
- Making the mod's SimRandom thread-aware.
- Zombies that are disabled until watched already do little. Overhead per entity may be as big a lever as parallelism.

## Measurement (2026-12-01, map 512, 100% zombies, ~17,000 zombies, ~95,000 entities)

Profile=true with timing per zombie update method. The timing itself costs about 0.25 µs per call; the numbers below
are after subtracting that, so they are estimates.

| Part | ms per tick |
|---|---|
| Zombies in total (without fine timing) | ~35 |
| - behaviour (`CBehaviour.OnUpdate`) | ~16 |
| - movement (`CMovable.OnUpdate`) | ~7 |
| - `CInvisibleWhenNotWatched` | ~3 |
| - `CLife`, `CInflamable` | ~1.5 |
| - rest: update loop, events, patches around each entity | ~8 |
| Our clock step (positions, sprites of every entity) | ~14 |
| Physics | ~7 |
| Drawing (waits for the logic, does not overlap it) | ~32-50 |
| Recorder (tests only, off in real games) | ~14 |

- The game process uses only ~1.15 of 16 cores. The machine is not full: everything runs one after the other.
- Parallel zombies alone bring the tick from ~95 ms to ~65 ms (about 15 ticks/s).
- For full speed (33 ms per tick), the clock step must get cheaper (or parallel) and drawing must overlap the logic again.
## Built (2026-12-01, evening)

- `Determinism/ParallelZombies.cs`:
  - The logic pass collects the zombies.
  - **Phase A** (all cores): quiet zombies update. Active ones (an enemy or a target, dying, burning, jumping) wait.
    A zombie's own random and IDs come from (seed, tick, zombie ID). Reaching outside the zombie is deferred into its
    buffer: queued frame work, physics invokes, attack hits, damage, future damage, activity, the swarm flag,
    Position/Cell, effects, sounds and physics-body methods. Each worker has its own pathfinder.
  - **Phase B** (one by one, list order): active zombies with the game's own code; the buffers of the quiet ones.
- The clock step (positions, sprites), the recorder's checksum and the physics step's position pass use all cores
  too. Only the writes where order matters (grid cells, pulled checks) stay one by one in list order.
- Tests (all identical):
  - window 2 with 2 to 4 workers, window 1 with 15;
  - fuzz with combat, latency and a slow window;
  - restore 6 of 6 pairs;
  - 512 map at 100% zombies, including a swarm of all ~17,000 zombies.
- Speed, 512 at 100% (two windows on one PC):

  | | Before | After |
  |---|---|---|
  | Ticks/s | ~11 | ~14 |
  | Zombies per tick | 35 ms | ~6 ms |
  | Clock step per tick | 14-19 ms | ~11 ms |
  | Recorder per tick | 15 ms | ~5 ms |
  | Physics per tick | 16 ms | ~12 ms |

- Left: drawing (~26 ms) still waits for the logic. The next lever is letting drawing overlap the logic again.
## Drawing next to the logic (2026-12-01, evening)

- **OverlapDrawing** (default on): the logic tick runs while the rest of the frame is drawn. Physics waits until the
  drawing is done.
  - The economy is not switched for the UI while a tick runs.
  - The test bot and the save test act before the tick starts.
  - The minimap's energy image reads the local grid directly.
- **Catch-up** (frames without drawing) only starts when a PC is 3 or more ticks behind (ini CatchUpBehindTicks).
- One window, map 512:

  | Zombies | Ticks/s | Frames/s |
  |---|---|---|
  | 100%, ~16,500 | 28 | ~10 |
  | Default density | 30 | ~58 |

- Two windows on one PC, 512 at 100%: ~16.6 ticks/s. The two windows share the CPU.
- Tests (all identical):
  - fuzz with combat, latency, a slow window and 2 vs 15 workers;
  - co-op with 3 players and a mayor vote;
  - HUD per settlement correct (screenshots).