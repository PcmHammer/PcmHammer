# ACDelco E98 Support — Additions and Modifications vs. Upstream `PcmHammer-develop`

## 1. Overview

This fork adds **ACDelco E98** CAN Diesel ECM (**Freescale/NXP MPC5674F**, 4 MiB on-chip `C90FL` flash, PowerPC `e200z7` VLE) support to PCM Hammer, including an **open-source GPL-v3 PowerPC VLE native read/write kernel** ([`Kernel-E98.S`](Kernels/PPC-CAN-Asm-E98/Kernel-E98.S) → [`Kernel-E98.bin`](Kernels/PPC-CAN-Asm-E98/Kernel-E98.bin)) and full `PcmLibrary` integration.

- **Kernel binary:** [`Kernel-E98.bin`](Kernels/build/Kernel-E98.bin) — `4974` bytes (`length % 8 == 6`, within the `0x3BFC` SRAM limit)
- **SHA-256:** `7986F363E54B443A301DB647DFEA2FB9A793439AC07B91433FEADBA0E5FE8572`
- **Supported operations:** Detect, Read Full Flash (`0x35`), Compare / Verify (`0x3D 02`), Test Write (`0x36 44`), Calibration Write, Parameters Write, Operating System + Calibration (`0x020000`–`0x3FFFFF`), and Clone / Full Flash (`0x010000`–`0x3FFFFF`, with `0x000000`–`0x00FFFF` Boot strictly protected).

---

## 2. Added Files

| Path (relative to `PcmHammer-develop`) | Purpose |
| :--- | :--- |
| `Kernels/PPC-CAN-Asm-E98/Kernel-E98.S` | Open-source PowerPC VLE CAN read/write kernel source (FlexCAN A, ISO-TP, Book-E `TSR` + external DSPI_A `0xFFF90000` SBC watchdog servicing, temporary TLB1 write-enable, L1D/L1I cache flush/invalidate, and dual-controller `C90FL_A`/`C90FL_B` erase & program with `L0..L3` boot protection) |
| `Kernels/PPC-CAN-Asm-E98/Kernel-E98.ld` | Linker script targeting `0x40000404` (`LENGTH = 0x3BFC`, `. = ALIGN(8) + 2`) |
| `Kernels/PPC-CAN-Asm-E98/BuildKernel.cmd` | `devkitPPC` (`powerpc-eabi-as -mvle`, `ld`, `objcopy`) build script |
| `Kernels/PPC-CAN-Asm-E98/Kernel-E98.bin` | Compiled native E98 read/write kernel (`4974` bytes) |
| `Kernels/build/Kernel-E98.bin` | Synchronized copy embedded by `PCMHammer.csproj` |
| `Docs/E98-Changes-Summary.md` | This changelog summarizing all additions and modifications vs. upstream GitHub |

---

## 3. Modified Files

| Path (relative to `PcmHammer-develop`) | Summary of Changes |
| :--- | :--- |
| `Apps/PcmLibrary/Misc/PcmInfo.cs` | Added `PcmType.E98` and `case PcmType.E98:` configuration (`Kernel-E98.bin`, `0x40000400`/`0x40000404`, `4096 KiB`, `KernelReadBlockSize = 0x800`, `E98CanAlgorithm`, `IsSupportedBootLoaderWrite = false` / `RequiresBootLoaderWrite = false` — 100% open-source native kernel with no proprietary bootloader library required, `IsSupportedWriteBySegment = true`, `HasParameterBlocks` enabled via `IsSupportedWriteBySegment`, `IsSupportedWriteBootSector = false`, `FlashCRCSupport`/`FlashIDSupport`/`KernelVersionSupport = true`) |
| `Apps/PcmLibrary/Misc/FlashChip.cs` | Added optional `PcmType` parameter to `FlashChip.Create(...)` and registered the 20-sector E98 MPC5674F map (`C90FL_A` `L0..L3` Boot, `L4..L7` Parameter/NV, `L8..L9` OS Part 1, `M0..M1` Cal; `C90FL_B` `L0`/`M0` Cal; interleaved `H0` Cal & `H1..H5` OS Part 2) |
| `Apps/PcmLibrary/CanKernelSession.cs` | Updated `IdentifyFlashChip(...)` to pass `this.pcmInfo.HardwareType` into `FlashChip.Create(...)` so E98 and E92 share silicon ID `0x5674xxxx` without colliding on sector layout |
| `Apps/PcmLibrary/Misc/KeyAlgorithm.cs` | Added `KeyAlgorithm.E98CanAlgorithm` (`GmOtherAlgorithmBase + 0x2B`, GMLAN `GM_OTHER` algorithm 43) |
| `Apps/PcmLibrary/Misc/FileValidator.cs` | Added E98 image detection (`LooksLikeE98`), segment pointer-table layout (`E98Layout` / `GetE98MasterSegments`), and per-segment Sum + CVN validation (`ValidateE98SumAndCvn`) across all 6 segments (`OS`, `System`, `Fuel`, `Speedo`, `EngineDiag`, `Engine`) |
| `Apps/PcmLibrary/FlashModuleBuilder.cs` | Added `case PcmType.E98:` calling `FileValidator.GetE98MasterSegments(masterImage)` |
| `Apps/PcmLibrary/CanBootLoaderWriter.cs` | Added E98-specific reverse chunked `RequestDownload`/`TransferData` upload ordering in `BuildUploadMessages(...)` for the bootloader path |
| `Apps/PcmLibrary/CanCommands.cs` | Added `unlockBeforeSession` handling in `EnterProgrammingMode(...)` so E98 unlocks prior to entering `0x10 0x02` programming session |
| `Apps/PcmLibrary/WriteManager.cs` | Added E98 calibration gating / forced plan fallback on the bootloader path (`RunBootLoaderWrite`), while native kernel writes route through `RunKernelWrite` (`RequiresBootLoaderWrite = false`) |
| `Apps/Tests/BootLoaderWriteTests.cs` | Added `E98_UsesNativeKernelWrite` and `E98_FlashChip_CoversEntire4MiBWithBootProtection`, and updated `ParameterBlocksFollowSegmentWrite_ExceptOnTheMpcClones` for E98 parameter blocks (`0x010000`–`0x01FFFF`) |

---

## 4. E98 Flash Map & Write Protection

| Sectors | Address Range | Layout | BlockType / Policy |
| :--- | :--- | :--- | :--- |
| `C90FL_A` `L0..L3` | `0x000000`–`0x00FFFF` | 4×16 KiB | **Boot** — strictly protected (kernel address guard `< 0x00010000`, `LML`/`SLL` `0x0010000F` lock mask, `IsSupportedWriteBootSector = false`) |
| `C90FL_A` `L4..L7` | `0x010000`–`0x01FFFF` | 4×16 KiB | **Parameter / NV** (emulated EEPROM: VIN, immobilizer, DTCs, adaptives) — skipped by **Operating System + Calibration**, written only by **Parameters** or **Clone (Full Flash)** |
| `C90FL_A` `L8..L9` | `0x020000`–`0x03FFFF` | 2×64 KiB | **Operating System (Part 1)** |
| `C90FL_A` `M0..M1` | `0x040000`–`0x07FFFF` | 2×128 KiB | **Calibration** (`System`, `Fuel`, `Speedo`, `EngineDiag`, `Engine` headers) |
| `C90FL_B` `L0`, `M0` | `0x080000`–`0x0FFFFF` | 2×256 KiB | **Calibration** |
| Interleaved `H0` | `0x100000`–`0x17FFFF` | 1×512 KiB | **Calibration** (interleaved across `C90FL_A` + `C90FL_B`) |
| Interleaved `H1..H5` | `0x180000`–`0x3FFFFF` | 5×512 KiB | **Operating System (Part 2)** (interleaved across `C90FL_A` + `C90FL_B`) |

---

## 5. Hardware Verification Status (Bench E98 ECM, `SIU_MIDR` `0x56746020`)

Verified on a real bench ACDelco E98 ECM (J2534 MDI, Can500k, **0 message retries**):
- **Read Full Flash (`4096 KiB`):** Passed; all 6 checksums & CVNs valid; matched prior reference read.
- **Compare / Verify (`0x3D 02`):** Passed across all 20 sectors.
- **Test Write (`0x36 44`):** Passed.
- **Calibration Write (single-bank + interleaved High array):** Erased, programmed, and CRC-verified `040000-05FFFF` (`A-M0`), `060000-07FFFF` (`A-M1`), `0C0000-0FFFFF` (`B-M0`), and `100000-17FFFF` (`H0` interleaved `C90FL_A`+`C90FL_B`), followed by clean `0x20` reset and DTC clear.
- **Parameter / Boot Gate (`0x000000`–`0x01FFFF`):** Confirmed `0x000000`–`0x00FFFF` (`L0..L3`) stays `Same` / locked as `Boot`, while `0x010000`–`0x01FFFF` (`L4..L7`) is cleanly skipped during **Operating System + Calibration** writes.
