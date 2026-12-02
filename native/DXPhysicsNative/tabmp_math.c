// The math functions Chipmunk calls while simulating: cosf and sinf (every body's rotation, each
// step and on every angle or position change) and powf (damping and collision bias, twice per step).
// Chipmunk reaches them through tabmp_cp_cosf/sinf/powf (see chipmunk_types.h, "TABMP:").
//
// Two build modes (tools\build-physics.ps1 -Math ...):
//   ucrt  (TABMP_MATH_UCRT=1): Microsoft's C runtime functions from ucrtbase.dll. These gave the same
//         bits as the original DXPhysicsNative.dll (which has the same functions linked in) on all
//         tested inputs. Like the original, the results can depend on the CPU: the runtime picks an
//         FMA3 code path when the CPU has it, and that path rounds cosf differently for ~0.01% of inputs.
//   fixed (default): portable C implementations from musl (../mathf), linked into this DLL. They give
//         the same bits on every PC and Windows version, but differ from the original's cosf/sinf by
//         one unit in the last place for ~0.1% of angles (only rotating bodies are affected).

#if TABMP_MATH_UCRT

__declspec(dllimport) float cosf(float);
__declspec(dllimport) float sinf(float);
__declspec(dllimport) float powf(float, float);

float tabmp_cp_cosf(float x) { return cosf(x); }
float tabmp_cp_sinf(float x) { return sinf(x); }
float tabmp_cp_powf(float x, float y) { return powf(x, y); }

#else

float tabmp_cosf(float);
float tabmp_sinf(float);
float tabmp_powf(float, float);

float tabmp_cp_cosf(float x) { return tabmp_cosf(x); }
float tabmp_cp_sinf(float x) { return tabmp_sinf(x); }
float tabmp_cp_powf(float x, float y) { return tabmp_powf(x, y); }

#endif

// Which mode this build uses, for diagnostics: 1 = ucrt, 0 = fixed.
__declspec(dllexport) int TABMP_MathMode(void)
{
#if TABMP_MATH_UCRT
	return 1;
#else
	return 0;
#endif
}
