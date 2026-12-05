/* SPDX-License-Identifier: LicenseRef-PcmHammer-Kernels
   Copyright (c) 2018-2026 Antus / PCMHacking.net, NSFW, Gampy and the PCM Hammer kernel contributors.
   Not an open-source license. Use other than through PCM Hammer, or in or by a commercial
   product or service, requires a paid commercial license. See Kernels/LICENSE. */

SECTIONS
{
    .text :
    {
      *(.text)
    }

    .data :
    {
      *(.data)
    }

    .bss :
    {
      *(.bss)
    }

    .kernel_data :
    {
      *(.kerneldata)
    }
}

