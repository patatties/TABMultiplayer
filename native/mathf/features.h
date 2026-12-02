/* TABMP: stand-in for musl's internal <features.h>. Every file in this folder includes it (directly
 * or through libm.h), so it also holds the renames: all public and internal names get a tabmp_
 * prefix and never clash with the C runtime's own math functions. */
#ifndef TABMP_FEATURES_H
#define TABMP_FEATURES_H

#define hidden

#define __cosdf           tabmp___cosdf
#define __sindf           tabmp___sindf
#define __rem_pio2f       tabmp___rem_pio2f
#define __rem_pio2_large  tabmp___rem_pio2_large
#define __math_oflowf     tabmp___math_oflowf
#define __math_uflowf     tabmp___math_uflowf
#define __math_xflowf     tabmp___math_xflowf
#define __math_invalidf   tabmp___math_invalidf
#define __math_divzerof   tabmp___math_divzerof
#define __exp2f_data      tabmp___exp2f_data
#define __powf_log2_data  tabmp___powf_log2_data

#endif
