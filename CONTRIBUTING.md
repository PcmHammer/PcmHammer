# Contributing

Contributions are welcome. By opening a pull request you agree to the terms below for
everything you contribute.

## Applications and tools

Everything outside the `Kernels` directory is licensed under the [GNU GPL v3](LICENSE), and
your contribution is licensed the same way (`SPDX-License-Identifier: GPL-3.0-only`).

## Kernels

The kernels (the software that runs on the PCM: the kernel source and binaries in the `Kernels`
directory, and the binaries built from it) are not under an open-source license, even where
their source is published. They are licensed under [Kernels/LICENSE](Kernels/LICENSE), which
lets anyone use, change and share them with PCM Hammer free of charge, and offer changes as a
pull request. Use without PCM Hammer, or in or by a commercial product or service, requires a
paid commercial license.

The exception is a kernel released under another license, which `Kernels/LICENSE` lists
(currently the E98 kernel in `Kernels/PPC-CAN-Asm-E98`, GPL-3.0-only). Changes to such a kernel
are contributed under that kernel's license, and the terms below do not apply to them.

For any other contribution to the kernels you:

1. keep the copyright in your contribution;
2. grant the PCM Hammer kernel maintainers (Antus / PCMHacking.net and NSFW) a perpetual,
   worldwide, irrevocable, royalty-free license to use, copy, modify, distribute, sublicense
   and relicense your contribution, including under paid commercial licenses and under any
   future kernel license terms;
3. confirm you wrote the contribution yourself, or otherwise have the right to grant this
   license, and that it does not include code from other sources unless you say so in the pull
   request.

New kernel source files start with the header used by the existing ones:

```
SPDX-License-Identifier: LicenseRef-PcmHammer-Kernels
Copyright (c) 2018-2026 Antus / PCMHacking.net, NSFW, Gampy and the PCM Hammer kernel contributors.
Not an open-source license. Use other than through PCM Hammer, or in or by a commercial
product or service, requires a paid commercial license. See Kernels/LICENSE.
```
