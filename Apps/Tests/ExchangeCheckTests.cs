// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PcmHacking;

namespace Tests
{
    /// <summary>
    /// The exchange check and the command tables (step 4 of Docs/comms-layer-design.md), against
    /// real requests and replies: a P59 over VPW and an E38 over CAN.
    /// </summary>
    [TestClass]
    public class ExchangeCheckTests
    {
        // ---- VPW, from P59 reads ----

        [TestMethod]
        public void VPW_SeedReply_IsPositive()
        {
            Assert.AreEqual(ExchangeVerdict.Positive, VPW("6C 10 F0 27 01", "6C F0 10 67 01 4D AC"));
        }

        [TestMethod]
        public void VPW_KeyReply_IsPositive()
        {
            Assert.AreEqual(ExchangeVerdict.Positive, VPW("6C 10 F0 27 02 E7 00", "6C F0 10 67 02 34"));
        }

        [TestMethod]
        public void VPW_UploadRefusal_IsRefusedWithTheLastByteAsItsCode()
        {
            ExchangeCheck check = Asked(PcmHacking.VPW.FramingRules, PcmHacking.VPW.Commands, "6C 10 F0 34 00 08 A7 FF 80 00");

            ExchangeVerdict verdict = check.Classify(Bytes("6C F0 10 7F 34 00 08 A7 FF 80 33"), out byte code);

            Assert.AreEqual(ExchangeVerdict.Refused, verdict);
            Assert.AreEqual(0x33, code);
        }

        [TestMethod]
        public void VPW_UploadPermission_IsPositive()
        {
            Assert.AreEqual(ExchangeVerdict.Positive, VPW("6C 10 F0 34 00 08 A7 FF 80 00", "6C F0 10 74 00 44"));
        }

        [TestMethod]
        public void VPW_UploadBlock_IsAckedAtEitherPriority()
        {
            Assert.AreEqual(ExchangeVerdict.Positive, VPW("6D 10 F0 36 80 00 10 FF 80 00", "6D F0 10 76 00"));
            Assert.AreEqual(ExchangeVerdict.Positive, VPW("6D 10 F0 36 00 00 10 FF 90 00", "6C F0 10 76 00"));
        }

        [TestMethod]
        public void VPW_KernelRead_IsAnsweredWithADataBlock()
        {
            Assert.AreEqual(ExchangeVerdict.Positive, VPW("6D 10 F0 35 01 10 00 00 00 00", "6D F0 10 36 01 10 00 00 00 00 00 FF CE"));
        }

        [TestMethod]
        public void VPW_KernelReplyToAnotherQuery_IsNotTheReply()
        {
            Assert.AreEqual(ExchangeVerdict.Other, VPW("6C 10 F0 3D 02 01 00 00 0F 00 00", "6C F0 10 7D 00 6B 1B 79 26 01"));
        }

        [TestMethod]
        public void VPW_ToolPresent_DoesNotEndTheExchangeInFlight()
        {
            ExchangeCheck check = Asked(PcmHacking.VPW.FramingRules, PcmHacking.VPW.Commands, "6D 10 F0 35 01 10 00 00 00 00", "8C FE F0 3F");

            Assert.AreEqual("VPW kernel read", check.Command!.Name);
            Assert.AreEqual(ExchangeVerdict.Positive, check.Classify(Bytes("6D F0 10 36 01 10 00 00 00 00 00 FF CE"), out _));
        }

        [TestMethod]
        public void VPW_ReplyToThePreviousRequest_IsLate()
        {
            ExchangeCheck check = Asked(PcmHacking.VPW.FramingRules, PcmHacking.VPW.Commands, "6C 10 F0 3C 0A", "6C 10 F0 3D 00");

            Assert.AreEqual(ExchangeVerdict.Late, check.Classify(Bytes("6C F0 10 7C 0A 00 C0 76 7E"), out _));
        }

        [TestMethod]
        public void VPW_FourXPermission_TakesEveryModulesAnswer()
        {
            ExchangeCheck check = Asked(PcmHacking.VPW.FramingRules, PcmHacking.VPW.Commands, "6C FE F0 A0");

            Assert.AreEqual(ExchangeVerdict.Positive, check.Classify(Bytes("6C F0 10 E0 AA"), out _));
            Assert.AreEqual(ExchangeVerdict.Positive, check.Classify(Bytes("6C F0 40 E0 AA"), out _));
            Assert.AreEqual(ExchangeVerdict.Refused, check.Classify(Bytes("6C F0 28 7F A0 12"), out _));
        }

        [TestMethod]
        public void NothingAsked_IsNoExchange()
        {
            Assert.AreEqual(ExchangeVerdict.NoExchange, new ExchangeCheck().Classify(Bytes("6C F0 10 7C 0A 00"), out _));
        }

        // ---- CAN, from E38 reads ----

        [TestMethod]
        public void CAN_SeedAndKeyReplies_ArePositive()
        {
            Assert.AreEqual(ExchangeVerdict.Positive, CAN("27 01", "67 01 28 D0"));
            Assert.AreEqual(ExchangeVerdict.Positive, CAN("27 02 80 32", "67 02"));
        }

        [TestMethod]
        public void CAN_SecurityDelay_IsRefusedWithItsCode()
        {
            ExchangeCheck check = Asked(GMLAN.FramingRules, GMLAN.Commands, "27 01");

            Assert.AreEqual(ExchangeVerdict.Refused, check.Classify(Bytes("7F 27 37"), out byte code));
            Assert.AreEqual(0x37, code);
        }

        [TestMethod]
        public void CAN_ReadByIdentifier_MatchesTheIdentifier()
        {
            Assert.AreEqual(ExchangeVerdict.Positive, CAN("1A C1", "5A C1 00 C0 87 9F"));
            Assert.AreEqual(ExchangeVerdict.Other, CAN("1A C1", "5A C9 00 C0 88 FC"));
        }

        [TestMethod]
        public void CAN_StillWorking_ThenTheReply()
        {
            ExchangeCheck check = Asked(GMLAN.FramingRules, GMLAN.Commands, "34 00 00 0C 94");

            Assert.AreEqual(ExchangeVerdict.StillWorking, check.Classify(Bytes("7F 34 78"), out _));
            Assert.AreEqual(ExchangeVerdict.Positive, check.Classify(Bytes("74"), out _));
        }

        [TestMethod]
        public void CAN_ReturnToNormal_UnsolicitedMarkerIsNotTheReply()
        {
            Assert.AreEqual(ExchangeVerdict.Other, CAN("20", "98"));
            Assert.AreEqual(ExchangeVerdict.Positive, CAN("20", "60"));
        }

        [TestMethod]
        public void CAN_KernelRead_AckThenData()
        {
            ExchangeCheck check = Asked(GMLAN.FramingRules, GMLAN.Commands, "35 00 04 00 00 00 00");

            Assert.AreEqual(ExchangeVerdict.SequenceStep, check.Classify(Bytes("75"), out _));
            Assert.AreEqual(ExchangeVerdict.Positive, check.Classify(Bytes("36 00 00 00 00 60 00 00 00"), out _));
        }

        [TestMethod]
        public void CAN_KernelRead_DataWithoutTheAck_IsStillTheReply()
        {
            // ReadMemoryBlock's address rule drops the 75 before anything reads it.
            Assert.AreEqual(ExchangeVerdict.Positive, CAN("35 00 04 00 00 00 00", "36 00 00 00 00 60 00 00 00"));
        }

        [TestMethod]
        public void CAN_ExecutingTransferBlock_IsAckedEitherWay()
        {
            Assert.AreEqual(ExchangeVerdict.Positive, CAN("36 80 00 00 00 FF 90 00", "99"));
            Assert.AreEqual(ExchangeVerdict.Positive, CAN("36 80 00 00 00 FF 90 00", "76"));
        }

        // ---- Coverage ----

        [TestMethod]
        public void EveryRequestOnTheBench_HasATableEntry()
        {
            string[] vpw =
            {
                "3F", "35 01", "37 01", "3D 00", "3D 01", "3D 02", "3D 05", "14", "3C 0A", "20", "04", "36 80", "36 00",
                "A1", "A0", "28 00", "34 00", "27 01", "27 02",
            };
            string[] can =
            {
                "35 00", "20", "04", "3E", "3D 00", "3D 01", "3D 02", "3D 04", "3D 05", "36 80", "36 00", "36 44",
                "34 00", "27 01", "27 02", "1A C1", "1A C9", "1A CA", "A5 01", "A5 03", "28", "10 02",
            };

            foreach (string request in vpw)
            {
                Assert.IsNotNull(PcmHacking.VPW.Commands.Find(Hex(request)), "VPW " + request);
            }

            foreach (string request in can)
            {
                Assert.IsNotNull(GMLAN.Commands.Find(Hex(request)), "CAN " + request);
            }
        }

        [TestMethod]
        public void LongerSubFunction_IsFoundFirst()
        {
            Assert.AreEqual("VPW kernel erase", PcmHacking.VPW.Commands.Find(Hex("3D 05 00 00 00"))!.Name);
            Assert.AreEqual("VPW kernel query", PcmHacking.VPW.Commands.Find(Hex("3D 02 00 00 00"))!.Name);
            Assert.AreEqual("CAN transfer, execute", GMLAN.Commands.Find(Hex("36 80 00"))!.Name);
            Assert.AreEqual("CAN transfer", GMLAN.Commands.Find(Hex("36 00 00"))!.Name);
        }

        // ---- The core: requests, and shadow mode on the raw path ----

        [TestMethod]
        public async Task Core_Request_IsQuietWhenTheTableAndDecoderAgree()
        {
            (Protocol core, ScriptedDevice device, MockLogger logger) = Create();
            device.Script(Hex("6C F0 10 7C 0A 00 C0 76 7E"));

            Response<uint> result = await core.Request(Bytes("6C 10 F0 3C 0A"),
                m => core.VPW.ParseUInt32FromBlockReadResponse(m, BlockId.OperatingSystemID), CancellationToken.None, maxTimeouts: 1);

            Assert.AreEqual(ResponseStatus.Success, result.Status);
            Assert.AreEqual(0x00C0767Eu, result.Value);
            Assert.AreEqual(0, ShadowLines(logger).Length, string.Join(Environment.NewLine, ShadowLines(logger)));
        }

        [TestMethod]
        public async Task Core_Request_LogsAReplyTheDecoderCannotRead_AndReadsOn()
        {
            (Protocol core, ScriptedDevice device, MockLogger logger) = Create();
            device.Script(Hex("6C F0 10 7C 0A 00 C0"), Hex("6C F0 10 7C 0A 00 C0 76 7E"));

            Response<uint> result = await core.Request(Bytes("6C 10 F0 3C 0A"),
                m => core.VPW.ParseUInt32FromBlockReadResponse(m, BlockId.OperatingSystemID), CancellationToken.None, maxTimeouts: 1);

            // The short reply matches the table's rule but not the decoder; the whole one that
            // follows is still taken, rather than dropped as a duplicate.
            Assert.AreEqual(ResponseStatus.Success, result.Status);
            Assert.AreEqual(0x00C0767Eu, result.Value);
            string line = ShadowLines(logger).Single();
            StringAssert.Contains(line, "VPW read block");
            StringAssert.Contains(line, "the decoder says Truncated; reading on");
        }

        [TestMethod]
        public async Task Core_LogsAMessageACallerReadThatTheTableWouldDrop()
        {
            (Protocol core, ScriptedDevice device, MockLogger logger) = Create();
            device.Script(Hex("6C F0 10 7D 00 6B 1B 79 26 01"));

            await core.SendMessage(Bytes("6C 10 F0 3D 02 01 00 00 0F 00 00"));
            await core.ReceiveMessage();
            await core.SendMessage(Bytes("6C 10 F0 3D 02 01 00 00 0F 00 00"));

            string line = ShadowLines(logger).Single();
            StringAssert.Contains(line, "the table would drop 6C F0 10 7D 00");
            StringAssert.Contains(line, "(Other)");
        }

        [TestMethod]
        public async Task Core_ToolPresent_DoesNotEndTheRawExchange()
        {
            (Protocol core, ScriptedDevice device, MockLogger logger) = Create();
            device.Script(Hex("6C F0 10 7D 00 6B 1B 79 26 01"));

            await core.SendMessage(Bytes("6C 10 F0 3D 02 01 00 00 0F 00 00"));
            await core.ReceiveMessage();
            await core.SendMessage(Bytes("8C FE F0 3F"));

            // A tool present goes out during an exchange without ending it, so nothing is judged yet.
            Assert.AreEqual(0, ShadowLines(logger).Length, string.Join(Environment.NewLine, ShadowLines(logger)));

            await core.SendMessage(Bytes("6C 10 F0 3D 02 01 00 00 0F 00 00"));
            StringAssert.Contains(ShadowLines(logger).Single(), "the table would drop 6C F0 10 7D 00");
        }

        [TestMethod]
        public async Task Core_NamesARequestWithNoTableEntryOnce()
        {
            (Protocol core, ScriptedDevice _, MockLogger logger) = Create();

            await core.SendMessage(Bytes("6C 10 F0 3B 01 02"));
            await core.SendMessage(Bytes("6C 10 F0 3B 01 02"));

            StringAssert.Contains(ShadowLines(logger).Single(), "no VPW table entry for 6C 10 F0 3B 01 02");
        }

        [TestMethod]
        public async Task Core_Request_RefusalEndsIt_WithItsCodeLogged()
        {
            (Protocol core, ScriptedDevice device, MockLogger logger) = Create();
            device.Script(Hex("6C F0 10 7F 34 00 08 A7 FF 80 33"));
            OSIDInfo p59 = new OSIDInfo(PcmType.P59);

            Response<bool> result = await core.Request(Bytes("6C 10 F0 34 00 08 A7 FF 80 00"),
                m => core.VPW.ParseUploadPermissionResponse(p59, m), CancellationToken.None, maxTimeouts: 1);

            Assert.AreEqual(ResponseStatus.Refused, result.Status);
            Assert.AreEqual(1, device.Sent.Count);
            Assert.IsTrue(logger.DebugMessages.Contains("VPW upload request refused, code 33."));
            Assert.AreEqual(0, ShadowLines(logger).Length, string.Join(Environment.NewLine, ShadowLines(logger)));
        }

        // ---- Helpers ----

        private static ExchangeVerdict VPW(string request, string reply)
            => Asked(PcmHacking.VPW.FramingRules, PcmHacking.VPW.Commands, request).Classify(Bytes(reply), out _);

        private static ExchangeVerdict CAN(string request, string reply)
            => Asked(GMLAN.FramingRules, GMLAN.Commands, request).Classify(Bytes(reply), out _);

        private static ExchangeCheck Asked(Framing framing, CommandTable table, params string[] requests)
        {
            ExchangeCheck check = new ExchangeCheck();
            foreach (string request in requests)
            {
                check.Begin(framing, table, Bytes(request));
            }

            return check;
        }

        private static (Protocol core, ScriptedDevice device, MockLogger logger) Create()
        {
            MockLogger logger = new MockLogger();
            ScriptedDevice device = new ScriptedDevice(new MockLogger());
            return (new Protocol(device, logger), device, logger);
        }

        private static string[] ShadowLines(MockLogger logger)
            => logger.DebugMessages.Where(line => line.StartsWith(Protocol.ExchangeCheckLogPrefix, StringComparison.Ordinal)).ToArray();

        private static Message Bytes(string hex) => new Message(Hex(hex));

        private static byte[] Hex(string hex)
            => hex.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(b => byte.Parse(b, NumberStyles.HexNumber, CultureInfo.InvariantCulture))
                .ToArray();
    }
}
