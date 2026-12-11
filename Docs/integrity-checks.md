# Integrity checks: intended behaviour

PCM Hammer uses three different checks on PCM images. Each one answers a different question, and
each one belongs to specific operations. Mixing them up produces reads that are wrongly rejected,
corrupt reads that are accepted, or writes that touch the wrong sectors.

This document is the specification. When you change read, write, verify or file-validation code,
check the change against it. If a change alters any behaviour described here on purpose, update
this document in the same change.

- **Intended behaviour** is set by the maintainer. Do not change it to match the code.
- **Current state** records what the code actually does, as of the commit named there. When a
  deviation is fixed, move it out of that list.
- **Open decisions** are not yet specified. Do not settle them in code without the maintainer.

## The three checks

### 1. GM checksums: is the file intact?

The checksums GM stores inside the image. Their form depends on the PCM:

| PCM | Scheme |
|---|---|
| P01, P59 | segment table at 0x50C, 8 segments |
| P10 | segment table at 0x546, 5 segments |
| P12, P12b | P12 segment records, including the boot block |
| BlackBox | segment table at 0x2000C, 7 segments |
| P04, P04_Early, P05, P05b, P05c | parameter-block checksums plus range word sums |
| P08 | whole-file byte sum |
| P11 | whole-file word sum |
| E54 | per-segment word sums |
| E38, E39, E39a, E92, E98 | a Sum per segment (with a CVN, see below) |

All of them are calculated by `FileValidator.IdentifyAndValidate`.

- **Question answered:** is this file on the PC internally intact?
- **When:** when a file is loaded to be written, before any bus work. A failure stops the write:
  writing an image with bad checksums can leave the PCM unable to start.
- **Not for:** judging a read. A PCM can hold an image whose checksums are wrong, and a read of
  that PCM must still be a faithful copy of it. Whether a read is good is decided only by the
  CRC32 comparison below.

### 2. CRC32 per flash sector: does the file equal the flash?

A CRC-32 (polynomial 0x04C11DB7, initial value 0, MSB first, no reflection, no final XOR) over
each memory range of the identified flash chip. Each range is one hardware erase sector. The
kernel running in the PCM calculates the PCM side. The app calculates the file side with the
same algorithm: `Crc.GetCrc` on VPW, `Gmlan.ComputeCrc32` on CAN.

- **Question answered:** is each sector of the file identical to the same sector in the PCM?
- **When:**
  1. **Before a write**, to decide which sectors to erase and write. Only sectors that differ are
     written, unless the user chose *Force write all sectors*.
  2. **After a write**, to confirm every sector the write covered now matches the file
     (see Open decisions for boot-loader writes).
  3. **After a read**, to confirm the file read matches the PCM. Every range must be "Same", and
     the user is told "The contents of the file match the contents of the PCM." A mismatch makes
     it a bad read: it is saved as `*_badread`, never under the name the user chose, and the user
     is told not to use it. A PCM that stops answering during the comparison also makes the read
     unverified.
  4. **Verify PCM** (the Compare write type, CLI `--verify`): reports which sectors differ.
     Parameter sectors are expected to differ, because the PCM updates them in use.
- **Applies equally to VPW and CAN.** Every supported PCM type sets `FlashCRCSupport`.

### 3. CVN: calibration verification number

A CVN per segment, stored in the image alongside the Sum, on the E38, E39, E39a, E92 and E98.
Calculated by `FileValidator` together with the GM checksums.

- **Question answered:** does each segment's content match the CVN recorded for it?
- **When, and what a mismatch means:** open (see Open decisions). Today it is reported with the GM
  checksums, and a bad CVN is a warning that does not block anything (`SumCvnVerdict.CvnWarning`).

## Intended behaviour by operation

| Operation | GM checksums | CRC32 per sector | CVN |
|---|---|---|---|
| Load a file to write | must pass, or the write stops | — | open |
| Write (kernel) | gate before the write | picks the sectors to write, then confirms them all | open |
| Write (boot loader) | gate before the write | picks what to program; confirming afterwards is open | open |
| Test write | gate before the write | compares, then runs the rehearsal | open |
| Verify PCM | — | reports every sector as Same or Different | — |
| Read | must not decide whether the read is good; showing them is open | must match, or the read is saved as `*_badread` | must not decide whether the read is good |

A boot-loader write is used only for a full write of a package that carries slave modules, on a
PCM with `IsSupportedBootLoaderWrite` (E38, E39, E39a, E92), when the slave needs writing. Every
other write goes through the kernel.

## Current state (develop 3153c067, 2026-12-11)

Known deviations from the intended behaviour, most serious first.

1. **CAN reads use the GM checksums and CVNs in place of the CRC32 comparison.**
   `CanKernelSession.Verify` only runs `FileValidator.IdentifyAndValidate`, and never asks the PCM
   for a CRC. As a result:
   - Parts of the image that no checksum covers are never checked. On the E38 that is
     `000000`–`00FFFF`: the boot block and the parameter sectors.
   - A correct read of a PCM whose own checksums are bad is saved as `*_badread`.
   - Nothing confirms that the file equals the PCM.

   The fix needs no kernel change. `CanKernelSession.CompareRanges` already does the comparison,
   the boot-loader write plan runs it on the read kernel (`WriteManager.BuildBootLoaderWritePlan`),
   and `Gmlan.ComputeCrc32` was written for this purpose. On 2026-12-11 a CLI `--verify` of an E38
   read (OSID 12617631, over SLCAN) matched the PCM on every range in 11 seconds.
2. **A VPW read with a CRC32 mismatch is treated as a good read.** `VpwKernelSession.Verify` logs
   "There are errors in the data that was read from the PCM. Do not use this file." but returns
   `Success`, so the file is saved under the name the user chose.
3. **A VPW read whose flash chip was not identified skips the CRC32 comparison silently.**
   `VpwKernelSession.Verify` returns `Success` with no comparison and no message.
4. **Boot-loader writes have no CRC32 check afterwards.** `WriteManager.RunBootLoaderWrite` ends
   with "Verify the result with a PCM identification."
5. **The bad-read message names the wrong cause.** `ReadManager` says "Verification timed out" for
   every unverified read, including a CAN read that failed its checksums.
6. **WinForms does not check checksums when a file is loaded.** It identifies the file type
   (`MainForm`), and the checksums are first checked when the write starts. Avalonia checks them
   on load (`MainWindowViewModel`). The write gate itself is the same in both.
7. **`PcmInfo.ChecksumSupport` is set but never read.**

Items 1 and 2 were carried over unchanged from the separate VPW and CAN readers when they were
merged behind `IKernelSession` (commit c390ec72, 2026-08-29).

## Open decisions

- **CVN:** when should it be checked, and is a mismatch a warning (as now) or a failure?
- **GM checksums after a read:** show them as information, or not at all? Either way they must not
  decide whether the read is good.
- **Boot-loader writes:** confirm by CRC32 afterwards? That means uploading the read kernel again
  after the boot loader finishes, which adds time.
- **WinForms Load File:** check checksums on load, as Avalonia does?

## Where the checks live

Function names are given rather than line numbers, which drift.

| Check | Code |
|---|---|
| GM checksums and CVNs | `FileValidator.IdentifyAndValidate`, `ValidateChecksums`, `ValidateSumAndCvn` and the E39, E92 and E98 variants, in [Apps/PcmLibrary/Misc/FileValidator.cs](../Apps/PcmLibrary/Misc/FileValidator.cs) |
| Write gate (GM checksums) | `WriteManager.Write` and `WriteManager.RunBootLoaderWrite` in [Apps/PcmLibrary/WriteManager.cs](../Apps/PcmLibrary/WriteManager.cs) |
| CRC32, VPW | `KernelVerifier.CompareRanges` in [Apps/PcmLibrary/KernelVerifier.cs](../Apps/PcmLibrary/KernelVerifier.cs); algorithm in [Apps/PcmLibrary/Misc/Crc.cs](../Apps/PcmLibrary/Misc/Crc.cs) |
| CRC32, CAN | `CanKernelSession.CompareRanges` in [Apps/PcmLibrary/CanKernelSession.cs](../Apps/PcmLibrary/CanKernelSession.cs); `CanCommands.GetRangeCrc`; algorithm `Gmlan.ComputeCrc32` in [Apps/PcmLibrary/Messages/Gmlan.cs](../Apps/PcmLibrary/Messages/Gmlan.cs) |
| Check after a read | `IKernelSession.Verify`, called from `KernelReader.ReadContents`; implemented by `VpwKernelSession.Verify` and `CanKernelSession.Verify` |
| Sector selection and the check after a write | `KernelWriter` (the compare, erase, write and compare-again loop) in [Apps/PcmLibrary/KernelWriter.cs](../Apps/PcmLibrary/KernelWriter.cs); `WriteManager.BuildBootLoaderWritePlan` for boot-loader writes |
| Bad-read handling | `ReadManager.Read` and `GetBadReadPath` in [Apps/PcmLibrary/ReadManager.cs](../Apps/PcmLibrary/ReadManager.cs) |
| Per-PCM capability flags | `FlashCRCSupport`, `FlashIDSupport`, `IsSupportedBootLoaderWrite`, `RequiresBootLoaderWrite` in [Apps/PcmLibrary/Misc/PcmInfo.cs](../Apps/PcmLibrary/Misc/PcmInfo.cs) |

## Other checks, not covered here

These protect other layers and are separate from the three checks above:

- The `.phz` package manifest records a SHA-256 of each image it contains
  (see [pcmhammer-file-format.md](pcmhammer-file-format.md)).
- The kernel's MD5 is logged when it is uploaded.
- Each bus protocol has its own transport-level checks on individual messages.

## Checking a change against this document

- Does every operation still run the checks in the table, and only those?
- Does a read still count as good only when the CRC32 comparison passes, on both buses?
- Does a write still choose its sectors by CRC32 and stop on bad GM checksums?
- Did any message the user sees about these checks change? It must still name the real cause.
- Test on hardware: a read on VPW and on CAN, a Verify PCM, and a Test Write where the PCM
  supports it. Compare the read files byte for byte with an earlier good read of the same PCM.
