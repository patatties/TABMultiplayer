# Performance (technical notes)

Moved out of the README on 2026-12-03. Numbers are history: see changelog-decisions.md for the latest measurements (2026-12-03: 30 ticks/s on the benchmark map with Far zombies on, laptop).


The game simulates every zombie on the map, also the ones you do not see, and in multiplayer every PC computes the
same simulation. So the number of zombies (map size and infected level) sets the speed, more than your graphics card.
A tick is one simulation step; the game runs at full speed at 30 ticks per second. The top line in a game shows
"N fps, M ticks/s". The slowest PC in a game sets the ticks for everyone.

**Benchmark map** (used for every measurement below unless noted): a new map, theme **Dark Moorland**, size **Giant
(512 x 512 cells)**, infected **nightmare** (150% of the game's base zombie count; "high" is 100%), duration 150 days,
map seed 0. One player in a multiplayer lobby, one Command Center, measured on day 1 (the first ~900 ticks): about
130,000 entities, of which 48,000-56,000 zombies. Later in a game, with more buildings and units, it gets slower.

| PC | Map | Far zombies | Ticks/s |
|---|---|---|---|
| Intel i5-13600K (desktop) | Giant 512, nightmare (the user's own game) | every tick | ~22 |
| AMD Ryzen 9 8945H (laptop) | benchmark map | every tick | ~11-12 |
| AMD Ryzen 9 8945H (laptop) | benchmark map | every 2nd tick | ~13.4 |
| AMD Ryzen 9 8945H (laptop) | Giant 512, infected medium, 2 players (both windows on this laptop) | every tick | ~22 |

**Where a tick's time goes** (laptop, benchmark map, milliseconds per tick, profiler on; 30 ticks/s needs 33 ms):

| Part | Before the speed work (2026-12-01) | 2026-12-02, far zombies every tick | 2026-12-02, far zombies every 2nd tick |
|---|---|---|---|
| Ticks per second | ~6 | 12.1 | 13.4 |
| Time per tick (1000 / ticks per second) | ~165 | 83 | 75 |
| Physics, native step (Chipmunk, one core) | | 20 | 6 |
| Physics, before the step (speeds and masses, one by one) | | 6 | 12 |
| Physics, after the step (positions back) | | 2 | 2 |
| Zombie AI (all cores) | | 16 | 14 |
| Clock steps (positions, sprites) | | 5 | 5 |
| Frame start, camera, other systems | | 8 | 8 |
| Drawing (runs next to the logic, partly on the critical path) | | ~36 | ~36 |

Not all parts add up: drawing and the logic run at the same time. Before the speed work there was no breakdown; most of a tick
was then the zombies one by one on one core and the physics bookkeeping. Proposed next: our own build of the physics library
(open-source Chipmunk 7) with bulk calls instead of one call per body ([to-do.md](to-do.md)).

"Far zombies: every 2nd tick" (Options > Multiplayer, host) lets far-away idle zombies think every other tick and leave
the physics until they move, which gives more ticks per second on the biggest maps. Work on more speed is ongoing ([to-do.md](to-do.md)).

