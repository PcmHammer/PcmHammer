// SPDX-License-Identifier: GPL-3.0-only
using System.Linq;

namespace PcmHacking
{
    public partial class VPW
    {
        /// <summary>
        /// VPW messages start with priority, destination and source; the service byte follows. A
        /// negative reply repeats the request after 7F and puts its code last:
        /// 7F 34 00 08 A7 FF 80 33 refuses 34 00 08 A7 FF 80 with code 33.
        /// </summary>
        public static readonly Framing FramingRules = new Framing("VPW", serviceIndex: 3, codeIsLastByte: true, stillWorkingBeforeReply: false);

        /// <summary>
        /// Every VPW command PCM Hammer sends, and what it gets back. Requests are written from the
        /// service byte on.
        /// </summary>
        public static readonly CommandTable Commands = new CommandTable(
            CommandDefinition.NoReply("VPW tool present", new byte[] { Mode.TestDevicePresent }),

            CommandDefinition.Standard("VPW disable normal communication", new byte[] { Mode.SilenceBus, Submode.Null },
                ReplyKind.AllUntilQuiet, echoed: 1, from: ReplyFrom.Any),
            CommandDefinition.Standard("VPW clear trouble codes", new byte[] { Mode.ClearDiagnosticTroubleCodes },
                ReplyKind.AllUntilQuiet, from: ReplyFrom.Any),
            CommandDefinition.Standard("VPW clear diagnostic information", new byte[] { Mode.ClearDiagnosticInformation },
                ReplyKind.AllUntilQuiet, from: ReplyFrom.Any),

            // Seed: 67 01 with the seed, or 67 01 37 when already unlocked or the delay is running.
            CommandDefinition.Standard("VPW seed request", new byte[] { Mode.Seed, Submode.GetSeed },
                echoed: 1, decoderDecides: true),

            // Key: 67 02 and a status byte; 34 is unlocked, 35/36/37 say why not.
            CommandDefinition.Standard("VPW key", new byte[] { Mode.Seed, Submode.SendKey },
                echoed: 1, resendSafe: false, decoderDecides: true),

            CommandDefinition.Standard("VPW read block", new byte[] { Mode.ReadBlock }, echoed: 1),

            CommandDefinition.Standard("VPW upload request", new byte[] { Mode.PCMUploadRequest }, resendSafe: false),

            // Upload blocks: 36 00 (copy) or 36 80 (execute), answered 76 00 at either priority.
            CommandDefinition.Custom("VPW upload block", new byte[] { Mode.PCMUpload }, ReplyKind.One,
                new[] { new ReplyStep(0, Mode.PCMUpload + Mode.Response) }, resendSafe: false),

            // Kernel memory reads answer with a 36 data block, not 75.
            CommandDefinition.Custom("VPW kernel read", new byte[] { 0x35 }, ReplyKind.One,
                new[] { new ReplyStep(1, Mode.PCMUpload) }),
            CommandDefinition.Custom("VPW kernel read, 32-bit address", new byte[] { 0x37 }, ReplyKind.One,
                new[] { new ReplyStep(1, Mode.PCMUpload) }),

            // Kernel queries: 3D xx answered 7D xx. Erase reports its status in the positive reply.
            CommandDefinition.Standard("VPW kernel query", new byte[] { 0x3D }, echoed: 1),
            CommandDefinition.Standard("VPW kernel erase", new byte[] { 0x3D, 0x05 }, echoed: 1,
                resendSafe: false, decoderDecides: true),

            CommandDefinition.Standard("VPW exit kernel", new byte[] { Mode.ExitKernel }),

            // 4x: everyone on the bus is asked; each module that can answers E0, or refuses. A refusal
            // is 7F, or mode 75 (Mode.Rejected), which the parser has always taken as one; the
            // decoder tells E0 and 75 apart.
            CommandDefinition.Custom("VPW 4x permission", new byte[] { Mode.HighSpeedPrepare }, ReplyKind.AllUntilQuiet,
                new[] { new ReplyStep(0, (byte)(Mode.HighSpeedPrepare + Mode.Response), Mode.Rejected) }, from: ReplyFrom.Any),

            // Begin 4x has no positive reply: only refusals come back, 7F or 75.
            CommandDefinition.Custom("VPW begin 4x", new byte[] { Mode.HighSpeed }, ReplyKind.AllUntilQuiet,
                new[] { new ReplyStep(0, Mode.Rejected) }, from: ReplyFrom.Any, resendSafe: false),

            // Data logging.
            CommandDefinition.Standard("VPW configure dynamic data", new byte[] { Mode.ConfigureDynamicData }, echoed: 1),
            CommandDefinition.NoReply("VPW halt data stream", new byte[] { Mode.SendDynamicData, Submode.HaltStream },
                from: ReplyFrom.Addressed),
            // A single-row request is answered by one message for each DPID it names; the rest of
            // the four DPID bytes are FF padding. A streaming rate is refused (code 23 on the P08)
            // and streams anyway, a row for each DPID (00 padding) until halted. Its count, the
            // refusal and one row of each DPID, lets the ScanTool take one row of a stream: how the
            // slow logger logs a PCM with no one-row request (the P08).
            CommandDefinition.Stream("VPW data stream", new byte[] { Mode.SendDynamicData },
                request => request.Length > 1 && request[1] == Submode.SingleRow
                    ? request.Skip(2).Count(dpid => dpid != 0xFF)
                    : 1 + request.Skip(2).Count(dpid => dpid != 0x00)),
            CommandDefinition.Standard("VPW read PID", new byte[] { Mode.GetPid }, echoed: 2),
            CommandDefinition.Standard("VPW read RAM", new byte[] { Mode.GetRam }),
            CommandDefinition.Standard("VPW special function", new byte[] { Mode.SpecialFunctions }, echoed: 1,
                resendSafe: false),

            // Trouble codes and supported PIDs: functional requests that any emissions module answers.
            CommandDefinition.Standard("VPW trouble codes by status", new byte[] { Mode.GetTroubleCodesByStatus },
                ReplyKind.AllUntilQuiet),
            CommandDefinition.Standard("VPW stored trouble codes", new byte[] { Mode.GetStoredTroubleCodes },
                ReplyKind.AllUntilQuiet, from: ReplyFrom.Any),
            CommandDefinition.Standard("VPW pending trouble codes", new byte[] { Mode.GetPendingTroubleCodes },
                ReplyKind.AllUntilQuiet, from: ReplyFrom.Any),
            CommandDefinition.Standard("VPW permanent trouble codes", new byte[] { Mode.GetPermanentTroubleCodes },
                ReplyKind.AllUntilQuiet, from: ReplyFrom.Any),
            CommandDefinition.Standard("VPW current data", new byte[] { Mode.GetCurrentData },
                ReplyKind.AllUntilQuiet, echoed: 1, from: ReplyFrom.Any));
    }
}
