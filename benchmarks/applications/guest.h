// SPDX-License-Identifier: MIT
// Shared mailbox. Input, heap and stack live in disjoint regions of flat RAM.
typedef unsigned int u32;
#define BOX ((volatile u32 *)0x800)
#define INPUT ((unsigned char *)0xb00000)
#define LENGTH BOX[0]
static void fail(unsigned code) {
    BOX[1] = 0xf0000000 | code;
    for (;;) {}
}
static void prepare(void);
static void execute(void);

void guest_main(void) {
    prepare();
    BOX[1] = 1;
    while (!BOX[2]) {}
    execute();
    BOX[1] = 2;
    for (;;) {}
}
static void output(void *data, u32 bytes) {
    BOX[3] = (u32)data;
    BOX[4] = bytes;
}
