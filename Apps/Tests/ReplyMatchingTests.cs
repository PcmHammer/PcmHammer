// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PcmHacking;

namespace Tests
{
    /// <summary>
    /// A VPW property query takes only the reply to its own request, and reads past anything else
    /// the PCM sends to the tool.
    /// </summary>
    /// <remarks>
    /// Found on the bench (P08 through an OBDX Pro GT): every read ends by broadcasting clear-codes,
    /// and the PCM answers the last one after the read has stopped listening. The next operation
    /// received that answer first, took it as a failed OSID reply, and reported "No PCM detected",
    /// although the right reply followed 11 ms later.
    /// </remarks>
    [TestClass]
    public class ReplyMatchingTests
    {
        // The PCM's answer to the clear-codes broadcast (8C FE F0 14).
        private static readonly byte[] LateClearCodesReply = { 0x8C, 0xF0, 0x10, 0x54 };

        // The P08's answer to the OSID request (6C 10 F0 3C 0A): OSID 12206029.
        private static readonly byte[] OsidReply = { 0x6C, 0xF0, 0x10, 0x7C, 0x0A, 0x00, 0xBA, 0x3F, 0xCD };
        private const uint Osid = 12206029;

        [TestMethod]
        public void BlockReplyParses()
        {
            Response<UInt32> response = new VPW().ParseUInt32FromBlockReadResponse(
                new Message(OsidReply), BlockId.OperatingSystemID);

            Assert.AreEqual(ResponseStatus.Success, response.Status);
            Assert.AreEqual(Osid, response.Value);
        }

        [TestMethod]
        public void LateReplyIsReadPast()
        {
            Response<UInt32> response = new VPW().ParseUInt32FromBlockReadResponse(
                new Message(LateClearCodesReply), BlockId.OperatingSystemID);

            AssertReadPast(response.Status);
        }

        [TestMethod]
        public void ReplyForAnotherBlockIsNotTaken()
        {
            // A late hardware ID reply (block 04) must not be taken as the OSID, nor as the next block
            // of a sequence such as Identify's segment part numbers.
            byte[] hardwareIdReply = { 0x6C, 0xF0, 0x10, 0x7C, 0x04, 0x00, 0xF8, 0x3C, 0x16 };

            Response<UInt32> response = new VPW().ParseUInt32FromBlockReadResponse(
                new Message(hardwareIdReply), BlockId.OperatingSystemID);

            AssertReadPast(response.Status);
        }

        [TestMethod]
        public void RefusalStillEndsTheQuery()
        {
            // A block the PCM does not support is refused with 7F, and the query must stop at once
            // rather than wait out its timeouts (Identify asks for several blocks a PCM may not have).
            byte[] refused = { 0x6C, 0xF0, 0x10, 0x7F, 0x3C, 0x0A, 0x31 };

            Response<UInt32> response = new VPW().ParseUInt32FromBlockReadResponse(
                new Message(refused), BlockId.OperatingSystemID);

            Assert.AreEqual(ResponseStatus.Error, response.Status);
        }

        [TestMethod]
        public void KernelOperatingSystemIdReplyParses()
        {
            byte[] kernelReply = { 0x6C, 0xF0, 0x10, 0x7D, 0x03, 0x00, 0xBA, 0x3F, 0xCD };

            Response<UInt32> response = new VPW().ParseOperatingSystemIdKernelResponse(new Message(kernelReply));

            Assert.AreEqual(ResponseStatus.Success, response.Status);
            Assert.AreEqual(Osid, response.Value);
        }

        [TestMethod]
        public void KernelReplyToAnotherQueryIsNotTakenAsTheOperatingSystemId()
        {
            // 7D 00 is the kernel ID reply; only 7D 03 carries the OS ID.
            byte[] kernelIdReply = { 0x6C, 0xF0, 0x10, 0x7D, 0x00, 0x00, 0x02, 0x40, 0x01 };

            Response<UInt32> response = new VPW().ParseOperatingSystemIdKernelResponse(new Message(kernelIdReply));

            AssertReadPast(response.Status);
        }

        [TestMethod]
        public async Task QueryReadsPastALateReplyToTheRightOne()
        {
            // The late reply reaches the queue ahead of the PCM's answer.
            MockLogger logger = new MockLogger();
            ScriptedDevice device = new ScriptedDevice(new MockLogger());
            device.Script(LateClearCodesReply, OsidReply);
            Protocol core = new Protocol(device, logger);

            Response<UInt32> response = await core.Request(
                core.VPW.CreateOperatingSystemIdReadRequest(),
                message => core.VPW.ParseUInt32FromBlockReadResponse(message, BlockId.OperatingSystemID),
                CancellationToken.None,
                maxTimeouts: 1);   // as the detect probe

            Assert.AreEqual(ResponseStatus.Success, response.Status);
            Assert.AreEqual(Osid, response.Value);
            Assert.AreEqual(1, device.Sent.Count, "the request is sent once");
            Assert.IsFalse(
                logger.DebugMessages.Any(line => line.StartsWith(Protocol.ExchangeCheckLogPrefix, StringComparison.Ordinal)),
                "the exchange check and the parser agree");
        }

        private static void AssertReadPast(ResponseStatus status)
        {
            // The retired Query stopped on Success (taken as the reply) and on Error (taken as a
            // refusal), and read the next message on any other status. Since step 5 the exchange
            // check decides which message is the reply; these pin what the parsers say.
            Assert.AreNotEqual(ResponseStatus.Success, status);
            Assert.AreNotEqual(ResponseStatus.Error, status);
        }
    }
}
