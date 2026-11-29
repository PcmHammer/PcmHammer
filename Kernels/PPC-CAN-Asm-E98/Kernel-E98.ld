ENTRY(_start)

MEMORY
{
    sram (rwx) : ORIGIN = 0x40000404, LENGTH = 0x00003BFC
}

SECTIONS
{
    .text 0x40000404 :
    {
        *(.text.startup)
        *(.text*)
        *(.rodata*)
		. = ALIGN(8) + 2;
    } > sram

    /DISCARD/ :
    {
        *(.comment)
        *(.note*)
        *(.eh_frame*)
    }
}
