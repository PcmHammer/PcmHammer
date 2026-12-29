// SPDX-License-Identifier: GPL-3.0-only
namespace PcmHacking
{
    public partial class GMLAN
    {
        /// <summary>
        /// On CAN the addressing is in the CAN id, so a message starts with its service byte. A
        /// negative reply is 7F, the service, then the code.
        /// </summary>
        public static readonly Framing FramingRules = new Framing("CAN", serviceIndex: 0, codeIsLastByte: false, stillWorkingBeforeReply: true);

        /// <summary>
        /// Every GMLAN command PCM Hammer sends, and what it gets back. Requests are written from the
        /// service byte on.
        /// </summary>
        public static readonly CommandTable Commands = new CommandTable(
            CommandDefinition.NoReply("CAN tester present", new byte[] { 0x3E }),

            // Sent to all nodes on 101; only the PCM's response id is received.
            CommandDefinition.Standard("CAN programming session", new byte[] { 0x10, 0x02 }),
            CommandDefinition.Standard("CAN extended session", new byte[] { 0x10, 0x03 }),
            CommandDefinition.Standard("CAN disable normal communication", new byte[] { 0x28 }),
            CommandDefinition.Standard("CAN programming mode", new byte[] { 0xA5, 0x01 }),
            CommandDefinition.NoReply("CAN programming mode, enable", new byte[] { 0xA5, 0x03 }),

            CommandDefinition.Standard("CAN ECU reset", new byte[] { 0x11, 0x01 }, resendSafe: false),

            // 60 is the answer; an unsolicited 98 ("leaving the boot loader") is not.
            CommandDefinition.Standard("CAN return to normal", new byte[] { ReturnToNormalMode }),

            // Sent functionally on 7DF; the replies are not read.
            CommandDefinition.NoReply("CAN clear trouble codes", new byte[] { 0x04 }),

            CommandDefinition.Standard("CAN seed request", new byte[] { 0x27, 0x01 }, echoed: 1, decoderDecides: true),
            CommandDefinition.Standard("CAN key", new byte[] { 0x27, 0x02 }, echoed: 1, resendSafe: false, decoderDecides: true),

            CommandDefinition.Standard("CAN request download", new byte[] { RequestDownload }, resendSafe: false),

            // Transfer: a copy block is acked 76; the executing block 99 (kernel running), or 76 on
            // boot loaders that ack every block alike. Kernel flash writes (36 00, 36 44) are acked 76.
            CommandDefinition.Custom("CAN transfer, execute", new byte[] { TransferData, 0x80 }, ReplyKind.One,
                new[] { new ReplyStep(0, ExecChunkAck, NonExecChunkAck) }, resendSafe: false),
            CommandDefinition.Custom("CAN transfer", new byte[] { TransferData }, ReplyKind.One,
                new[] { new ReplyStep(0, NonExecChunkAck) }, resendSafe: false),

            CommandDefinition.Standard("CAN boot loader finalize", new byte[] { DeviceControl, 0x28, 0x80 }, resendSafe: false),

            // Kernel memory read: a 75 acknowledgement, then the 36 data block.
            CommandDefinition.Custom("CAN kernel read", new byte[] { 0x35 }, ReplyKind.Sequence,
                new[] { new ReplyStep(0, MemoryReadAck), new ReplyStep(0, MemoryBlockResponse) }),

            // Kernel queries: 3D xx answered 7D xx. Erase reports its status in the positive reply.
            CommandDefinition.Standard("CAN kernel query", new byte[] { 0x3D }, echoed: 1),
            CommandDefinition.Standard("CAN kernel erase", new byte[] { 0x3D, 0x05 }, echoed: 1,
                resendSafe: false, decoderDecides: true),

            // A refused identifier is shown to the user, so the decoder takes refusals as data.
            CommandDefinition.Standard("CAN read by identifier", new byte[] { ReadDataByIdentifier }, echoed: 1,
                decoderDecides: true),
            CommandDefinition.Standard("CAN write by identifier", new byte[] { WriteDataByIdentifier }, echoed: 1,
                resendSafe: false),
            CommandDefinition.Standard("CAN read parameter", new byte[] { ReadDataByParameterIdentifier }, echoed: 2),

            CommandDefinition.Standard("CAN stored trouble codes", new byte[] { 0x03 }),
            CommandDefinition.Standard("CAN pending trouble codes", new byte[] { 0x07 }),
            CommandDefinition.Standard("CAN permanent trouble codes", new byte[] { 0x0A }));
    }
}
