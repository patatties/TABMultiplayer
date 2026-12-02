/* TABMP: minimal replacement for musl's internal "libm.h", enough for the float functions in
 * this folder (cosf, sinf, powf and their helpers). Written for this project; the helpers mirror
 * musl's definitions. All public and internal names get a tabmp_ prefix so they never clash with
 * the C runtime's own math functions.
 *
 * Origin of the other files here: musl libc (MIT, see COPYRIGHT) as bundled with Zig 0.17.1
 * (lib/libc/musl/src/math), unchanged; cosf.c and sinf.c follow musl's cosf.c/sinf.c. */
#ifndef TABMP_LIBM_H
#define TABMP_LIBM_H

#include <float.h>
#include <math.h>
#include <stdint.h>
#include "features.h"

/* Rename the public function (powf.c defines "powf"); the internal names are renamed in features.h. */
#define powf              tabmp_powf

/* x86-64 SSE2: float and double expressions are evaluated in their own type. */
#undef double_t
#undef float_t
#define double_t double
#define float_t float

#define TOINT_INTRINSICS 0
#define issignalingf_inline(x) 0

#define predict_true(x) __builtin_expect(!!(x), 1)
#define predict_false(x) __builtin_expect(x, 0)

static inline float eval_as_float(float x) { float y = x; return y; }
static inline double eval_as_double(double x) { double y = x; return y; }
static inline float fp_barrierf(float x) { volatile float y = x; return y; }

#define FORCE_EVAL(x) do { volatile float __x = (x); (void)__x; } while(0)

static inline uint32_t asuint(float f) { union { float f; uint32_t i; } u = {f}; return u.i; }
static inline float asfloat(uint32_t i) { union { uint32_t i; float f; } u = {i}; return u.f; }
static inline uint64_t asuint64(double f) { union { double f; uint64_t i; } u = {f}; return u.i; }
static inline double asdouble(uint64_t i) { union { uint64_t i; double f; } u = {i}; return u.f; }

#define GET_FLOAT_WORD(w, d) do { (w) = asuint(d); } while(0)

float __cosdf(double);
float __sindf(double);
int __rem_pio2f(float, double *);
int __rem_pio2_large(double *, double *, int, int, int);
float __math_oflowf(uint32_t);
float __math_uflowf(uint32_t);
float __math_xflowf(uint32_t, float);
float __math_invalidf(float);
float __math_divzerof(uint32_t);

float tabmp_cosf(float);
float tabmp_sinf(float);
float tabmp_powf(float, float);

#endif
