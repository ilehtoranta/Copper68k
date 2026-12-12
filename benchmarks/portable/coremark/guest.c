/* Copper68k CoreMark guest wrapper. SPDX-License-Identifier: MIT */
#include "coremark.h"

#ifndef CM_OUTPUT
#define CM_OUTPUT ((volatile ee_u32 *)0x80000)
#endif
#ifndef CM_ITERATIONS
#define CM_ITERATIONS (*(volatile ee_u32 *)0x81000)
#endif

static ee_u8 workspace[TOTAL_DATA_SIZE];

/* Official 2K expected CRCs from upstream core_main.c at the pinned revision. */
static const ee_u16 expected_crc[2][3] = {
    {0xe714, 0x1fd7, 0x8e3a}, /* performance seeds 0, 0, 0x66 */
    {0xe3c1, 0x0747, 0x8d84}  /* validation seeds 0x3415, 0x3415, 0x66 */
};

static void run_seed_set(unsigned int set, ee_u32 iterations)
{
    core_results result = {0};
    ee_u32 size = TOTAL_DATA_SIZE / NUM_ALGORITHMS;
    result.seed1 = set ? 0x3415 : 0;
    result.seed2 = result.seed1;
    result.seed3 = 0x66;
    result.size = size;
    result.iterations = iterations;
    result.execs = ALL_ALGORITHMS_MASK;
    result.memblock[0] = workspace;
    result.memblock[1] = workspace;
    result.memblock[2] = workspace + size;
    result.memblock[3] = workspace + size * 2;

    result.list = core_list_init(size, result.memblock[1], result.seed1);
    core_init_matrix(size, result.memblock[2],
                     (ee_s32)result.seed1 | ((ee_s32)result.seed2 << 16),
                     &result.mat);
    core_init_state(size, result.seed1, result.memblock[3]);
    iterate(&result);

    ee_u32 offset = 2 + set * 5;
    CM_OUTPUT[offset + 0] = result.crclist;
    CM_OUTPUT[offset + 1] = result.crcmatrix;
    CM_OUTPUT[offset + 2] = result.crcstate;
    CM_OUTPUT[offset + 3] = result.crc;
    CM_OUTPUT[offset + 4] =
        (result.crclist == expected_crc[set][0]) &&
        (result.crcmatrix == expected_crc[set][1]) &&
        (result.crcstate == expected_crc[set][2]);
}

void guest_main(void)
{
    ee_u32 iterations = CM_ITERATIONS;
    if (iterations == 0)
        iterations = 5;
    CM_OUTPUT[0] = 0;
    CM_OUTPUT[1] = iterations;
    run_seed_set(0, iterations);
    run_seed_set(1, iterations);
    CM_OUTPUT[0] = (CM_OUTPUT[6] && CM_OUTPUT[11]) ? 0x434d4f4b : 0x434d4641;
}
