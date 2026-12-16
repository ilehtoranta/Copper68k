// SPDX-License-Identifier: MIT
#include "guest.h"
#include "hxcmod.h"

static modcontext ctx;
static msample pcm[44100*2];
static void prepare(void) {
    if (!hxcmod_init(&ctx) || !hxcmod_setcfg(&ctx,44100,1,1) ||
        !hxcmod_load(&ctx,INPUT,LENGTH)) fail(1);
}
static void execute(void) {
    hxcmod_fillbuffer(&ctx,pcm,44100,0);
    output(pcm,sizeof(pcm));
}
