/* Copper68k CoreMark guest port. SPDX-License-Identifier: MIT */
#ifndef COPPER68K_COREMARK_PORTME_H
#define COPPER68K_COREMARK_PORTME_H

typedef signed short ee_s16;
typedef unsigned short ee_u16;
typedef signed int ee_s32;
typedef unsigned int ee_u32;
typedef unsigned char ee_u8;
typedef unsigned long ee_size_t;
#if defined(COREMARK_HOST_TEST)
typedef unsigned long long ee_ptr_int;
#else
typedef ee_u32 ee_ptr_int;
#endif
typedef ee_u32 CORE_TICKS;
typedef struct { ee_u8 portable_id; } core_portable;

#define HAS_FLOAT 0
#define HAS_TIME_H 0
#define USE_CLOCK 0
#define HAS_STDIO 0
#define HAS_PRINTF 0
#define MULTITHREAD 1
#define MEM_STACK 2
#define MEM_METHOD MEM_STACK
#define SEED_ARG 0
#define SEED_FUNC 1
#define SEED_VOLATILE 2
#define SEED_METHOD SEED_VOLATILE
#define MAIN_HAS_NOARGC 1
#define MAIN_HAS_NORETURN 0
#define COMPILER_VERSION "Copper68k guest"
#define COMPILER_FLAGS "See guest image manifest"
#define MEM_LOCATION "Guest RAM"
#define NULL ((void *)0)
#define align_mem(x) (void *)(4 + (((ee_ptr_int)(x)-1) & ~3))

extern ee_u32 default_num_contexts;
void portable_init(core_portable *p, int *argc, char *argv[]);
void portable_fini(core_portable *p);
void *portable_malloc(ee_size_t size);
void portable_free(void *p);
int ee_printf(const char *fmt, ...);

#endif
