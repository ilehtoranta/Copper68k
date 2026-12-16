// SPDX-License-Identifier: MIT
#include "guest.h"
#define __BIG_ENDIAN__ 1
#define DOOM_IMPLEMENTATION
#include "PureDOOM.h"

static unsigned arena_end = 0x200000;
static void *allocate(int size) {
    unsigned addr = arena_end;
    if (size < 0 || (unsigned)size > 0xb00000 - arena_end) fail(1);
    arena_end += (size + 7) & ~7;
    return (void *)addr;
}
static void release(void *p) { (void)p; } // one bounded session per reset
static void *open_wad(const char *path, const char *mode) {
    int len = doom_strlen(path);
    if (*mode != 'r' || len < 9 || doom_strcmp(path+len-9,"doom1.wad")) return 0;
    int *p = allocate(sizeof(int));
    *p = 0;
    return p;
}
static void close_wad(void *h) { (void)h; }
static int read_wad(void *h,void *dst,int count) {
    int *pos = h;
    if (count < 0 || (u32)*pos > LENGTH) fail(2);
    if (count > LENGTH - *pos) count = LENGTH - *pos;
    doom_memcpy(dst,INPUT+*pos,count);
    *pos += count;
    return count;
}
static int seek_wad(void *h,int n,doom_seek_t origin) {
    int *p = h;
    *p = (origin == DOOM_SEEK_END ? (int)LENGTH : origin == DOOM_SEEK_CUR ? *p : 0) + n;
    return 0;
}
static int tell_wad(void *h) { return *(int*)h; }
static int end_wad(void *h) { return tell_wad(h) >= LENGTH; }
static void quit(int status) { fail(100 + status); }
static void log_message(const char *text) {
    if (*text && *text!='\n') BOX[7]=(u32)text;
}
static char *environment(const char *name) { return "."; }
static void prepare(void) {
    doom_set_getenv(environment);
    static char *argv[] = {"doom", "-nosound", 0};
    doom_set_malloc(allocate,release);
    doom_set_file_io(open_wad,close_wad,read_wad,0,seek_wad,tell_wad,end_wad);
    doom_set_exit(quit);
    doom_set_print(log_message);
    doom_init(2,argv,0);
    advancedemo = false;
#ifdef COMPLETE_DEMO
    G_TimeDemo("demo3");
    BOX[5]=gametic;
}
static void execute(void) {
    // All 2,134 single-player commands, through the byte before DEMOMARKER.
    for (int i=0;i<2134;i++) {
        D_DoomLoop();
        BOX[6]=gametic;
    }
    if (!demoplayback || gametic != BOX[5]+2134 || demo_p != demobuffer+13+4*2134 ||
        *demo_p != DEMOMARKER) fail(5);
#else
    G_TimeDemo("demo1");
    D_DoomLoop();
    if (!demoplayback || gamestate != GS_LEVEL) fail(3);
    BOX[5]=gametic;
}
static void execute(void) {
    for (int i=0;i<35;i++) {
        D_DoomLoop();
        BOX[6]=gametic;
    }
    if (!demoplayback || gamestate != GS_LEVEL || gametic != BOX[5]+35) fail(4);
#endif
    output(screens[0],320*200);
}
