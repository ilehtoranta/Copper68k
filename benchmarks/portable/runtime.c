/* Freestanding functions shared by the integer workloads. SPDX-License-Identifier: MIT */
typedef __SIZE_TYPE__ size_type;

void *memcpy(void *dst, const void *src, size_type n)
{
    unsigned char *p = dst;
    const unsigned char *q = src;
    while (n--) *p++ = *q++;
    return dst;
}

void *memmove(void *dst, const void *src, size_type n)
{
    unsigned char *p = dst;
    const unsigned char *q = src;
    if ((__UINTPTR_TYPE__)p < (__UINTPTR_TYPE__)q)
        return memcpy(dst, src, n);
    while (n) {
        --n;
        p[n] = q[n];
    }
    return dst;
}

void *memset(void *dst, int value, size_type n)
{
    unsigned char *p = dst;
    while (n--) *p++ = (unsigned char)value;
    return dst;
}

size_type strlen(const char *p)
{
    const char *start = p;
    while (*p) ++p;
    return (size_type)(p - start);
}

int strcmp(const char *p, const char *q)
{
    while (*p && *p == *q) { ++p; ++q; }
    return (unsigned char)*p - (unsigned char)*q;
}

char *strcpy(char *dst, const char *src)
{
    char *p = dst;
    while ((*p++ = *src++) != 0) {}
    return dst;
}
