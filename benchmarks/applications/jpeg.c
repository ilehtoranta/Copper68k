// SPDX-License-Identifier: MIT
#include "guest.h"
#include "tjpgd.h"

static unsigned char rgb[250*250*3];
static u32 pool[2048], pos;
static JDEC decoder;

static size_t read_image(JDEC *jd, uint8_t *dst, size_t count) {
    if (count > LENGTH-pos) count=LENGTH-pos;
    if (dst) memcpy(dst,INPUT+pos,count);
    pos += count;
    return count;
}
static int write_rgb(JDEC *jd, void *pixels, JRECT *rect) {
    unsigned char *p=pixels;
    unsigned stride=3*(rect->right-rect->left+1);
    if (rect->right>=250 || rect->bottom>=250) return 0;
    for (unsigned y=rect->top;y<=rect->bottom;y++) {
        memcpy(rgb+3*(250*y+rect->left),p,stride);
        p+=stride;
    }
    return 1;
}
static void prepare(void) {}
static void execute(void) {
    pos=0;
    int status=jd_prepare(&decoder,read_image,pool,sizeof(pool),0);
    if (status || decoder.width!=250 || decoder.height!=250) fail(10+status);
    status=jd_decomp(&decoder,write_rgb,0);
    if (status) fail(20+status);
    output(rgb,sizeof(rgb));
}
