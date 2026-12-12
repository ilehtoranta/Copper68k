/* Copper68k CoreMark guest port. SPDX-License-Identifier: MIT */
#include "coremark.h"

/* The harness calls guest_main directly. Upstream's optional command-line
 * entry point is retained in the object, so it needs these port symbols. */
volatile ee_s32 seed1_volatile = 0;
volatile ee_s32 seed2_volatile = 0;
volatile ee_s32 seed3_volatile = 0x66;
volatile ee_s32 seed4_volatile = 5;
volatile ee_s32 seed5_volatile = 0;
ee_u32 default_num_contexts = 1;

void portable_init(core_portable *p, int *argc, char *argv[])
{
    (void)argc;
    (void)argv;
    p->portable_id = 1;
}
void portable_fini(core_portable *p) { p->portable_id = 0; }
void *portable_malloc(ee_size_t size) { (void)size; return NULL; }
void portable_free(void *p) { (void)p; }
void start_time(void) { }
void stop_time(void) { }
CORE_TICKS get_time(void) { return 0; }
secs_ret time_in_secs(CORE_TICKS ticks) { (void)ticks; return 0; }
int ee_printf(const char *fmt, ...) { (void)fmt; return 0; }
