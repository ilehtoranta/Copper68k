/* SPDX-License-Identifier: MIT */
ENTRY(start)
SECTIONS
{
    . = 0x1000;
    .text : {
        start = .;
        SHORT(0x2e7c) LONG(0xf0000)   /* movea.l #stack,a7 */
        SHORT(0x4eb9) LONG(guest_main) /* jsr guest_main */
        SHORT(0x60fe)                 /* $100c: stop before this branch */
        *(.text .text.*)
        *(.rodata .rodata.*)
    }
    . = ALIGN(0x1000);
    data_start = .;
    .data : { *(.data .data.*) }
    .bss (NOLOAD) : { *(.bss .bss.* COMMON) }
    ASSERT(. <= 0x80000, "image overlaps result area")
    /DISCARD/ : { *(.comment .note* .eh_frame*) }
}
