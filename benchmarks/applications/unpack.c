// SPDX-License-Identifier: MIT
#include "guest.h"
#include "lz4.h"

static unsigned char decoded[262144];
static void prepare(void) {}
static void execute(void) {
    for (int i=0;i<8;i++)
        if (LZ4_decompress_safe((const char *)INPUT,(char *)decoded,LENGTH,sizeof(decoded))
            != sizeof(decoded)) fail(1);
    output(decoded,sizeof(decoded));
}
