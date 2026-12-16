ENTRY(guest_main)
SECTIONS {
  . = 0x1000;
  .text : { SHORT(0x4eb9) LONG(guest_main) SHORT(0x60fe)
            *(.text .text.*) *(.rodata .rodata.*) }
  . = ALIGN(0x1000);
  .data : { *(.data .data.*) }
  .bss (NOLOAD) : { *(.bss .bss.* COMMON) }
  ASSERT(. < 0x200000, "image overlaps guest heap")
  /DISCARD/ : { *(.comment .note* .eh_frame*) }
}
