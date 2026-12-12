/* Windows x64 timing adapter. Memory is one MiB of flat, big-endian RAM. */
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <windows.h>
#include "m68k.h"

static unsigned char ram[1 << 20];
unsigned m68k_read_memory_8(unsigned a) { return ram[a & 0xfffff]; }
unsigned m68k_read_memory_16(unsigned a) {
    return (m68k_read_memory_8(a) << 8) | m68k_read_memory_8(a + 1);
}
unsigned m68k_read_memory_32(unsigned a) {
    return (m68k_read_memory_16(a) << 16) | m68k_read_memory_16(a + 2);
}
void m68k_write_memory_8(unsigned a, unsigned v) { ram[a & 0xfffff] = (unsigned char)v; }
void m68k_write_memory_16(unsigned a, unsigned v) {
    m68k_write_memory_8(a, v >> 8);
    m68k_write_memory_8(a + 1, v);
}
void m68k_write_memory_32(unsigned a, unsigned v) {
    m68k_write_memory_16(a, v >> 16);
    m68k_write_memory_16(a + 2, v);
#ifndef COPPER68K_PORTABLE
    if (a == 0x90000) m68k_end_timeslice();
#endif
}

#ifdef COPPER68K_PORTABLE
/* The portable guest returns to the instruction after the entry JSR.
   Monitor large PC changes, including RTS, without an instruction hook. */
static void check_return(unsigned pc) {
    if (pc == 0x100c) m68k_end_timeslice();
}

int main(int argc, char **argv) {
    static unsigned char snapshot[sizeof ram];
    if (argc != 3) return 1;
    FILE *f = fopen(argv[1], "rb");
    if (!f || !fread(ram + 0x1000, 1, 0x80000 - 0x1000, f)) return 1;
    fclose(f);
    m68k_write_memory_32(0, 0xf0000);
    m68k_write_memory_32(4, 0x1000);
    m68k_write_memory_32(0x81000, strtoul(argv[2], NULL, 10));
    m68k_init();
    m68k_set_cpu_type(M68K_CPU_TYPE_68040);
    m68k_set_pc_changed_callback(check_return);
    m68k_pulse_reset();
    void *context = malloc(m68k_context_size());
    if (!context) return 1;
    m68k_get_context(context);
    memcpy(snapshot, ram, sizeof ram);

    LARGE_INTEGER hz, begin, end;
    QueryPerformanceFrequency(&hz);
    char command[16];
    for (int pass = 0; pass < 2 || fgets(command, sizeof command, stdin); pass++) {
        memcpy(ram, snapshot, sizeof ram);
        m68k_set_context(context);
        QueryPerformanceCounter(&begin);
        m68k_execute(1000000000);
        QueryPerformanceCounter(&end);
        if (m68k_get_reg(NULL, M68K_REG_PC) != 0x100c ||
            m68k_get_reg(NULL, M68K_REG_A7) != 0xf0000) return 2;
        if (pass == 0) continue;
        if (pass == 1) {
            puts("ready");
        } else {
            printf("%.12f", (double)(end.QuadPart - begin.QuadPart) / hz.QuadPart);
            for (int i = 0; i < 32; ++i) printf(" %u", m68k_read_memory_32(0x80000 + 4*i));
            putchar('\n');
        }
        fflush(stdout);
    }
    free(context);
    return 0;
}
#else
int main(int argc, char **argv) {
    if (argc != 2) return 1;
    FILE *f = fopen(argv[1], "rb");
    if (!f || !fread(ram + 0x1000, 1, sizeof ram - 0x1000, f)) return 1;
    fclose(f);
    m68k_write_memory_32(0, 0xf0000);
    m68k_write_memory_32(4, 0x1000);
    m68k_init();
    m68k_set_cpu_type(M68K_CPU_TYPE_68040);
    LARGE_INTEGER hz, begin, end;
    QueryPerformanceFrequency(&hz);
    for (int pass = 0; pass < 2; ++pass) {
        m68k_pulse_reset();
        QueryPerformanceCounter(&begin);
        m68k_execute(1000000000);
        QueryPerformanceCounter(&end);
    }
    printf("%.12f %u %u %u %u\n", (double)(end.QuadPart - begin.QuadPart) / hz.QuadPart,
        m68k_get_reg(NULL, M68K_REG_PC), m68k_get_reg(NULL, M68K_REG_D0),
        m68k_get_reg(NULL, M68K_REG_D1), m68k_read_memory_32(0x80000));
    return 0;
}
#endif
