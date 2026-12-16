/* SPDX-License-Identifier: MIT
   Independent MC68040 output oracle. Run only on the pinned benchmark inputs. */
#include <stdio.h>
#include <stdlib.h>
#include "m68k.h"
static unsigned char ram[1u<<24];
unsigned m68k_read_memory_8(unsigned a) { return ram[a&0xffffff]; }
unsigned m68k_read_memory_16(unsigned a) {
    return (m68k_read_memory_8(a)<<8) | m68k_read_memory_8(a+1);
}
unsigned m68k_read_memory_32(unsigned a) {
    return (m68k_read_memory_16(a)<<16) | m68k_read_memory_16(a+2);
}
void m68k_write_memory_8(unsigned a,unsigned v) { ram[a&0xffffff]=(unsigned char)v; }
void m68k_write_memory_16(unsigned a,unsigned v) {
    m68k_write_memory_8(a,v>>8);
    m68k_write_memory_8(a+1,v);
}
void m68k_write_memory_32(unsigned a,unsigned v) {
    m68k_write_memory_16(a,v>>16);
    m68k_write_memory_16(a+2,v);
    if (a==0x804) m68k_end_timeslice();
}
static unsigned load(const char *file,unsigned addr,unsigned limit) {
    FILE *f=fopen(file,"rb");
    if (!f) exit(2);
    size_t n=fread(ram+addr,1,limit,f);
    if (!n || fgetc(f)!=EOF || ferror(f)) exit(2);
    fclose(f);
    return (unsigned)n;
}
int main(int argc,char **argv) {
    if (argc!=4) return 1;
    load(argv[1],0x1000,0x1ff000);
    m68k_write_memory_32(0x800,load(argv[2],0xb00000,0x410000));
    m68k_write_memory_32(0,0xfff000);
    m68k_write_memory_32(4,0x1000);
    m68k_init();
    m68k_set_cpu_type(M68K_CPU_TYPE_68040);
    m68k_pulse_reset();
    for (unsigned phase=1;phase<=2;phase++) {
        for (int slice=0; slice<80 && m68k_read_memory_32(0x804)<phase; slice++)
            m68k_execute(1000000000);
        if (m68k_read_memory_32(0x804)!=phase) {
            fprintf(stderr,"Stopped at %x with mailbox %x\n",m68k_get_reg(NULL,M68K_REG_PC),m68k_read_memory_32(0x804));
            return 3;
        }
        m68k_write_memory_32(0x808,1);
    }
    unsigned a=m68k_read_memory_32(0x80c), n=m68k_read_memory_32(0x810);
    if (a>=sizeof ram || !n || n>sizeof ram-a) return 4;
    FILE *out=fopen(argv[3],"wb");
    if (!out || fwrite(ram+a,1,n,out)!=n || fclose(out)) return 5;
    return 0;
}
