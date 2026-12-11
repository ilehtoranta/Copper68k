/* Windows x64 timing adapter. Memory is one MiB of flat, big-endian RAM. */
#include <stdio.h>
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
    if (a == 0x90000) m68k_end_timeslice();
}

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
