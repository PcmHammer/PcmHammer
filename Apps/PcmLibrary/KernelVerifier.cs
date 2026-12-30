// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace PcmHacking
{
    public enum CrcVerificationResult
    {
        Verified,
        Mismatch,
        Timeout,
        Cancelled,
    }

    public class KernelVerifier
    {
        private readonly byte[] image;
        private readonly IEnumerable<MemoryRange> ranges;
        private readonly Vehicle vehicle;
        private readonly VPW vpw;
        private readonly OSIDInfo pcmInfo;
        private readonly UInt32 effectiveImageSize;
        private readonly ILogger logger;

        public int PollingDelayMs { get; set; } = 50;

        /// <summary>
        /// Receive windows one CRC poll waits for its reply before the next poll goes out: the first,
        /// and five more for a reply that is late.
        /// </summary>
        private const int CrcPollWindows = 6;

        /// <param name="effectiveImageSize">
        /// How much of the flash chip is actually in use and should be verified. This is normally
        /// the detected flash chip size, not the PCM-type default size (which can be smaller, e.g.
        /// a P04_Early carrying a 512KiB chip but defaulting to 256KiB). The P10/P11 are the
        /// intentional exception, where the chip is larger than the usable image and the caller
        /// passes the smaller PCM-type size. The callers compute this; see KernelReader/KernelWriter.
        /// </param>
        public KernelVerifier(
            byte[] image,
            IEnumerable<MemoryRange> ranges,
            Vehicle vehicle,
            VPW vpw,
            OSIDInfo pcmInfo,
            UInt32 effectiveImageSize,
            ILogger logger)
        {
            this.image = image;
            this.ranges = ranges;
            this.vehicle = vehicle;
            this.vpw = vpw;
            this.pcmInfo = pcmInfo;
            this.effectiveImageSize = effectiveImageSize;
            this.logger = logger;
        }

        /// <summary>
        /// Get the CRC for each address range in the file that the user wants to flash.
        /// </summary>
        private void GetCrcFromImage()
        {
            Crc crc = new Crc();
            foreach (MemoryRange range in this.ranges)
            {
                if (range.Address < this.effectiveImageSize) // P10/P11 do not use the whole chip
                {
                    range.DesiredCrc = crc.GetCrc(this.image, range.Address, range.Size);
                }
            }
        }

        /// <summary>
        /// Compare CRCs from the file to CRCs from the PCM.
        /// </summary>
        public async Task<CrcVerificationResult> CompareRanges(byte[] image, BlockType blockTypes, CancellationToken cancellationToken)
        {
            // This only takes a fraction of a second.
            logger.AddUserMessage("Calculating CRCs from file.");
            this.GetCrcFromImage();

            bool anyTimeout = false;
            bool anyMismatch = false;

            await this.vehicle.SetDeviceTimeout(TimeoutScenario.ReadCrc);

            logger.AddUserMessage("Requesting CRCs from PCM.");
            logger.AddUserMessage(string.Format("{0,-13}  {1,-10}  {2,-10}  {3,-9}  {4}", "Range", "File CRC", "PCM CRC", "Verdict", "Purpose"));

            foreach (MemoryRange range in this.ranges)
            {
                // Fixed-width, space-padded columns (no tabs) so the table aligns identically in the
                // log view and when copied into a text file.
                string formatString = "{0:X6}-{1:X6}  {2,-10:X8}  {3,-10:X8}  {4,-9}  {5}";
                string range_type = range.Type.ToString();

                if (((range.Type & blockTypes) == 0) || (range.Address >= this.effectiveImageSize))
                {
                    logger.AddUserMessage(string.Format(formatString, range.Address, range.Address + (range.Size - 1), "not needed", "not needed", "n/a", range_type));
                    continue;
                }

                this.vehicle.ClearDeviceMessageQueue();
                logger.StatusUpdateActivity($"Processing CRC for range {range.Address:X6}-{range.Address + (range.Size - 1):X6}");

                // For C Kernels each poll of the PCM causes it to CRC 16kb of segment data.
                // When the segment sum is available it is returned. Logged highs of 38 polls on a 1m P12.
                int retryDelay = this.PollingDelayMs;
                bool success = false;
                int consecutiveTimeouts = 0;
                UInt32 crc = 0;

                Message query = this.vpw.CreateCrcQuery(range.Address, range.Size);
                while (true)
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        return CrcVerificationResult.Cancelled;
                    }

                    logger.StatusUpdateActivity($"Processing CRC for range {range.Address:X6}-{range.Address + (range.Size - 1):X6}");

                    // One poll, sent once, with six receive windows for its reply. As the loop before
                    // d201a9a7 did (and Windows 2.00 Preview still does), keep listening after a timeout
                    // before sending the query again. The reply is often just late: a P59 64 KiB CRC
                    // takes about 1.02 s against a 1 s receive timeout, and re-sending while the kernel
                    // is busy can hang it. So this loop sends the next poll, after a pause, and there are
                    // no tool presents between the windows; the protocol core sends one before the poll
                    // when one is due. The exchange check reads past anything that is not this range's
                    // reply or a refusal, such as a late reply for the range before.
                    Response<UInt32> crcResponse = await this.vehicle.Request(
                        query,
                        message => this.vpw.ParseCrc(message, range.Address, range.Size),
                        cancellationToken,
                        maxTimeouts: CrcPollWindows,
                        sends: 1,
                        clearInterface: false,
                        keepAlive: false);

                    if (crcResponse.Status == ResponseStatus.Cancelled)
                    {
                        return CrcVerificationResult.Cancelled;
                    }

                    if (crcResponse.Status == ResponseStatus.Success)
                    {
                        success = true;
                        crc = crcResponse.Value;
                        break;
                    }

                    // A poll that could not be sent counts as one with no answer, so a link that has
                    // gone stops the check instead of looping.
                    bool unanswered = crcResponse.Status == ResponseStatus.Timeout || crcResponse.Status == ResponseStatus.Error;
                    if (crcResponse.Status == ResponseStatus.Error)
                    {
                        logger.AddUserMessage($"CRC query failed reading range {range.Address.ToString("X8")} / {range.Size.ToString("X8")}");
                    }

                    if (unanswered)
                    {
                        consecutiveTimeouts++;
                        if (consecutiveTimeouts >= 6)
                        {
                            string detail = anyTimeout ? "" : " Kernel may have crashed.";
                            logger.AddUserMessage($"PCM stopped responding during CRC check at {range.Address:X8} / {range.Size:X8}.{detail}");
                            anyTimeout = true;
                            break;
                        }
                        logger.AddDebugMessage($"CRC no response, re-querying {range.Address.ToString("X8")} / {range.Size.ToString("X8")}");
                        await Task.Delay(retryDelay);
                        continue;
                    }

                    // Refused: the kernel is not ready to answer for this range yet. Poll again.
                    consecutiveTimeouts = 0;
                    await Task.Delay(retryDelay);
                }

                logger.StatusUpdateProgressBar(0, false);

                if (!success)
                {
                    if (!anyTimeout)
                    {
                        logger.AddUserMessage("Unable to get CRC for memory range " + range.Address.ToString("X8") + " / " + range.Size.ToString("X8"));
                    }
                    anyMismatch = true;
                    continue;
                }

                this.vehicle.ClearDeviceMessageQueue();

                range.ActualCrc = crc;

                bool match = range.DesiredCrc == range.ActualCrc;
                if (!match) anyMismatch = true;

                logger.AddUserMessage(string.Format(formatString, range.Address, range.Address + (range.Size - 1), range.DesiredCrc, range.ActualCrc, match ? "Same" : "Different", range_type));
            }

            this.vehicle.ClearDeviceMessageQueue();

            if (anyTimeout) return CrcVerificationResult.Timeout;
            if (anyMismatch) return CrcVerificationResult.Mismatch;
            return CrcVerificationResult.Verified;
        }
    }
}
