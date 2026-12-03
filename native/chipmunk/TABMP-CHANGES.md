# Changes to Chipmunk2D 7.0.0

This folder is Chipmunk2D **7.0.0** (MIT, see LICENSE.txt), taken from the official 7.0.0 tag: `include/` and `src/`, without `cpHastySpace.c`/`cpHastySpace.h` (multi-threaded solver, not used). It is the physics engine of our replacement for the game's `DXPhysicsNative.dll` (wrapper in `../DXPhysicsNative`). Every change is marked in the source with a `TABMP:` comment.

| File | Change | Why |
|---|---|---|
| `include/chipmunk/chipmunk_private.h`, `cpShapeFilterReject` | Groups are ignored, and two shapes collide if **either** one's categories hit the other's mask: `(a.categories & b.mask) == 0 && (b.categories & a.mask) == 0` rejects. Upstream rejects on a shared non-zero group or if either test fails. | The game's original DLL has this filter. Its queries use the filter `{0, 0, mask}`, which matches a shape iff `shape.categories & mask`. |
| `include/chipmunk/chipmunk_private.h` (`CP_ARBITER_HASH`, `cpSpaceUncacheArbiter`), `src/cpSpaceStep.c` (`cpSpaceCollideShapes`), `src/cpSpaceComponent.c` (`cpSpaceActivateBody`) | The arbiter cache is hashed by the two shapes' `hashid`s instead of their memory addresses. | The hash only decides the order in which the cache is walked, which is the order of the separate callbacks (each step and on body removal). With addresses that order differed per run and per PC, in the original DLL too. The physics results are unchanged (tested bit for bit against the original). |
| `include/chipmunk/chipmunk_types.h` (float branch) | `cpfcos`, `cpfsin` and `cpfpow` call `tabmp_cp_cosf`/`tabmp_cp_sinf`/`tabmp_cp_powf` (in `../DXPhysicsNative/tabmp_math.c`) instead of the C library's `cosf`/`sinf`/`powf`. | The build picks one implementation: musl's portable code (`../mathf`, the same on every PC) or Microsoft's ucrtbase (the same bits as the original). |
| `src/cpSpaceStep.c` (`cpSpaceStep`) | Timers between the phases of a step (`TABMP_LAP`), read by the export `TABMP_StepProfile` (`../DXPhysicsNative/tabmp_profile.c`). | Measurement only, for speed work: nothing it does changes a result. |

Build settings (not source changes): `CP_USE_DOUBLES=0` (cpFloat = float), `NDEBUG`, no FMA contraction, baseline x86-64. See `tools/build-physics.ps1`.
