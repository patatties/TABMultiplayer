// Time per phase of cpSpaceStep (native\chipmunk\src\cpSpaceStep.c, marked TABMP:), for speed work. Only measures:
// nothing here changes a result.
#include <windows.h>

extern double tabmp_step_ticks[12];
extern long long tabmp_step_count;

long long tabmp_qpc(void)
{
	LARGE_INTEGER t;
	QueryPerformanceCounter(&t);
	return t.QuadPart;
}

// Copies milliseconds per phase since the last call into out[0..10] and the number of steps into out[11], then
// starts counting anew. Phases: 0 reset arbiters, 1 integrate positions, 2 update shape boxes, 3 find colliding
// pairs (spatial index + narrow phase), 4 contact graph, 5 drop old cached arbiters (separate callbacks), 6 prestep,
// 7 integrate velocities, 8 cached impulses, 9 impulse solver, 10 post-solve callbacks.
__declspec(dllexport) void TABMP_StepProfile(double *out)
{
	LARGE_INTEGER f;
	QueryPerformanceFrequency(&f);
	for(int i = 0; i < 11; i++){
		out[i] = tabmp_step_ticks[i] * 1000.0 / (double)f.QuadPart;
		tabmp_step_ticks[i] = 0;
	}
	out[11] = (double)tabmp_step_count;
	tabmp_step_count = 0;
}
