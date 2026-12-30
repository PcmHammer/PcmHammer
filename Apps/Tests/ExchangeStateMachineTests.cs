// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PcmHacking;

namespace Tests
{
    /// <summary>
    /// The exchange state machine (Docs/comms-layer-design.md, section 2.5) against injected traffic:
    /// chatter, late and duplicate replies, refusals of this request and of others, "still working",
    /// truncated and garbage messages, broadcasts, streams, unsolicited messages, bus switches and
    /// random noise. The first part drives <see cref="ExchangeCheck"/> with short scripts; the second
    /// runs real requests (<see cref="Protocol.Request{T}"/>) and parsers through the core, so each test also pins what
    /// the parsers do with the same traffic today and the shadow line that says where they differ.
    /// </summary>
    /// <remarks>
    /// Script lines: "TX hex" sends a request; "RX hex -> Verdict [code]" receives a message and
    /// names what the check must make of it (an empty hex is an empty message); "BUS CAN" and
    /// "BUS VPW" switch the bus, as a successful SetProtocol does in the core.
    /// </remarks>
    [TestClass]
    public class ExchangeStateMachineTests
    {
        // ======== VPW ========

        [TestMethod]
        public void VPW_ChatterBeforeTheReply_IsOther()
        {
            Run(
                "TX 6C 10 F0 3C 0A",
                "RX 6C F0 10 7D 00 6B 1B 79 26 01 -> Other",
                "RX 8C F0 10 54 -> Other",
                "RX 6C F0 40 6A FE 00 00 -> Other",
                "RX 6C F0 10 7C 0A 00 C0 76 7E -> Positive");
        }

        [TestMethod]
        public void VPW_ReplyToThePreviousRead_IsLate()
        {
            Run(
                "TX 6C 10 F0 3C 08",
                "TX 6C 10 F0 3C 0A",
                "RX 6C F0 10 7C 08 00 C0 76 7E -> Late",
                "RX 6C F0 10 7C 0A 00 C0 76 7E -> Positive");
        }

        [TestMethod]
        public void VPW_ReplyFromTwoRequestsBack_IsOther()
        {
            Run(
                "TX 6C 10 F0 3C 06",
                "TX 6C 10 F0 3C 08",
                "TX 6C 10 F0 3C 0A",
                "RX 6C F0 10 7C 06 00 00 00 01 -> Other");
        }

        [TestMethod]
        public void VPW_DuplicateAfterTheExchangeEnded_IsLate()
        {
            Run(
                "TX 6C 10 F0 3C 0A",
                "RX 6C F0 10 7C 0A 00 C0 76 7E -> Positive",
                "RX 6C F0 10 7C 0A 00 C0 76 7E -> Late",
                "RX 6C F0 10 7F 3C 0A 31 -> Late",
                "RX 6C F0 10 7C 08 00 C0 76 7E -> Other");
        }

        [TestMethod]
        public void VPW_Refusals_CarryTheirCode()
        {
            Run(
                "TX 6C 10 F0 34 00 08 A7 FF 80 00",
                "RX 6C F0 10 7F 34 00 08 A7 FF 80 33 -> Refused 33",
                "TX 6C 10 F0 3C 0A",
                "RX 6C F0 10 7F 3C 0A 31 -> Refused 31",
                "TX 6C 10 F0 27 01",
                "RX 6C F0 10 7F 27 01 37 -> Refused 37",
                "TX 6C 10 F0 3C 0A",
                "RX 6C F0 10 7F 3C -> Refused 00");
        }

        [TestMethod]
        public void VPW_RefusalOfAnotherService_IsOther()
        {
            Run(
                "TX 6C 10 F0 3C 0A",
                "RX 6C F0 10 7F 3B 01 31 -> Other",
                "RX 6C F0 10 7C 0A 00 C0 76 7E -> Positive");
        }

        [TestMethod]
        public void VPW_RefusalRepeatingThePreviousRequest_IsLate()
        {
            Run(
                "TX 6C 10 F0 3C 08",
                "TX 6C 10 F0 3C 0A",
                "RX 6C F0 10 7F 3C 08 31 -> Late",
                "RX 6C F0 10 7F 3C 0A 31 -> Refused 31");
        }

        [TestMethod]
        public void VPW_RefusalRepeatingAnUnknownRequest_StillRefusesThisOne()
        {
            // Not this request's bytes, nor the previous one's: refusing this one is the safe reading.
            Run(
                "TX 6C 10 F0 3C 0A",
                "RX 6C F0 10 7F 3C 0B 31 -> Refused 31");
        }

        [TestMethod]
        public void VPW_StillWorking_ThenTheReply()
        {
            Run(
                "TX 6C 10 F0 3D 03",
                "RX 6C F0 10 7F 3D 03 78 -> StillWorking",
                "RX 6C F0 10 7F 3D 03 78 -> StillWorking",
                "RX 6C F0 10 7D 03 00 C0 76 7E -> Positive");
        }

        [TestMethod]
        public void VPW_TruncatedMessages_AreOther()
        {
            Run(
                "TX 6C 10 F0 3C 0A",
                "RX -> Other",
                "RX 6C -> Other",
                "RX 6C F0 10 -> Other",
                "RX 6C F0 10 7C -> Other",
                "RX 6C F0 10 7F -> Other",
                "RX 6C F0 10 7C 0A -> Positive");
        }

        [TestMethod]
        public void VPW_ReplyForAnotherBlock_IsOther()
        {
            Run(
                "TX 6C 10 F0 3C 0A",
                "RX 6C F0 10 7C 08 00 C0 76 7E -> Other");
        }

        [TestMethod]
        public void VPW_FourXPermission_CollectsEveryModule()
        {
            Run(
                "TX 6C FE F0 A0",
                "RX 6C F0 10 E0 AA -> Positive",
                "RX 6C F0 40 E0 AA -> Positive",
                "RX 6C F0 28 7F A0 12 -> Refused 12",
                "RX 6C F0 58 E0 AA -> Positive",
                "RX 6C F0 10 E0 AA -> Positive");
        }

        [TestMethod]
        public void VPW_BeginFourX_HasOnlyRefusals()
        {
            Run(
                "TX 6C FE F0 A1",
                "RX 6C F0 28 7F A1 12 -> Refused 12",
                "RX 6C F0 40 7F A1 12 -> Refused 12",
                "RX 6C F0 10 E1 -> Other");
        }

        [TestMethod]
        public void VPW_DisableNormalCommunication_CollectsEveryModule()
        {
            Run(
                "TX 6C FE F0 28 00",
                "RX 6C F0 10 68 00 -> Positive",
                "RX 8C F0 40 68 00 -> Positive",
                "RX 6C F0 58 68 01 -> Other");
        }

        [TestMethod]
        public void VPW_Stream_RowsBelongToItUntilTheNextRequest()
        {
            Run(
                "TX 6C 10 F0 2C FE 11 00 0C",
                "RX 6C F0 10 6C FE -> Positive",
                "TX 6C 10 F0 2A 24 FE",
                "RX 6C F0 10 6A FE 01 02 03 04 05 06 -> Positive",
                "RX 6C F0 10 6A FE 01 02 03 04 05 07 -> Positive",
                "TX 8C FE F0 3F",
                "RX 6C F0 10 6A FE 01 02 03 04 05 08 -> Positive",
                // Halting gets no reply, so rows already on their way still belong to the stream.
                "TX 6C 10 F0 2A 00",
                "RX 6C F0 10 6A FE 01 02 03 04 05 09 -> Positive",
                "TX 6C 10 F0 3C 0A",
                "RX 6C F0 10 6A FE 01 02 03 04 05 0A -> Late",
                "RX 6C F0 10 7C 0A 00 C0 76 7E -> Positive");
        }

        [TestMethod]
        public void VPW_MessagesBeforeAnyRequest_AreNoExchange()
        {
            Run(
                "RX 6C F0 10 7C 0A 00 C0 76 7E -> NoExchange",
                "RX 8C FE 10 3F -> NoExchange",
                "RX -> NoExchange",
                "TX 8C FE F0 3F",
                "RX 6C F0 10 7C 0A 00 C0 76 7E -> NoExchange");
        }

        [TestMethod]
        public void VPW_ToolPresent_LeavesTheExchangeInFlight()
        {
            Run(
                "TX 6C 10 F0 3C 0A",
                "TX 8C FE F0 3F",
                "TX 8C FE F0 3F",
                "RX 6C F0 10 7C 0A 00 C0 76 7E -> Positive");
        }

        [TestMethod]
        public void VPW_RequestWithNoTableEntry_GetsTheGenericRule()
        {
            Run(
                "TX 6C 10 F0 3B 01 02",
                "RX 6C F0 10 7C 01 -> Other",
                "RX 6C F0 10 7B 01 -> Positive",
                "RX 6C F0 10 7F 3B 01 02 31 -> Late");
        }

        [TestMethod]
        public void VPW_KeyRejected_IsStillThePositiveReply()
        {
            // 67 02 35 is "invalid key": the decoder says so, not the framing.
            Run(
                "TX 6C 10 F0 27 02 E7 00",
                "RX 6C F0 10 67 02 35 -> Positive");
        }

        [TestMethod]
        public void VPW_KernelRead_TakesItsDataBlockOnly()
        {
            Run(
                "TX 6D 10 F0 35 01 10 00 00 00 00",
                "RX 6C F0 10 7D 00 6B 1B 79 26 01 -> Other",
                "RX 6D F0 10 36 00 10 00 00 00 00 00 FF -> Other",
                "RX 6D F0 10 36 01 10 00 00 00 00 00 FF CE -> Positive");
        }

        // ======== CAN ========

        [TestMethod]
        public void CAN_StillWorking_ManyTimes_ThenTheReply()
        {
            Run(
                "BUS CAN",
                "TX 34 00 00 0C 94",
                "RX 7F 34 78 -> StillWorking",
                "RX 7F 34 78 -> StillWorking",
                "RX 7F 34 78 -> StillWorking",
                "RX 74 -> Positive",
                "RX 7F 34 78 -> Late");
        }

        [TestMethod]
        public void CAN_KernelRead_AckThenData_ThenADuplicateAck()
        {
            Run(
                "BUS CAN",
                "TX 35 00 04 00 00 00 00",
                "RX 75 -> SequenceStep",
                "RX 75 -> Other",
                "RX 36 00 00 00 00 60 00 00 00 -> Positive",
                "RX 75 -> Late");
        }

        [TestMethod]
        public void CAN_KernelRead_DataBeforeTheAck()
        {
            Run(
                "BUS CAN",
                "TX 35 00 04 00 00 00 00",
                "RX 36 00 00 00 00 60 00 00 00 -> Positive",
                "RX 75 -> Late");
        }

        [TestMethod]
        public void CAN_ReturnToNormal_LeavingTheBootLoaderMarkerIsOther()
        {
            Run(
                "BUS CAN",
                "TX 20",
                "RX 98 -> Other",
                "RX 60 -> Positive");
        }

        [TestMethod]
        public void CAN_RefusalOfAnotherService_ThenTheSecurityDelay()
        {
            Run(
                "BUS CAN",
                "TX 27 01",
                "RX 7F 1A 31 -> Other",
                "RX 7F 27 37 -> Refused 37",
                "RX 67 01 28 D0 -> Late");
        }

        [TestMethod]
        public void CAN_ReplyToThePreviousIdentifier_IsLate()
        {
            Run(
                "BUS CAN",
                "TX 1A C1",
                "TX 1A C9",
                "RX 5A C1 00 C0 87 9F -> Late",
                "RX 5A C9 00 C0 88 FC -> Positive");
        }

        [TestMethod]
        public void CAN_RefusalOfThePreviousIdentifier_CannotBeToldApart()
        {
            // CAN refusals repeat only the service, so a refusal meant for 1A C1 refuses 1A C9.
            Run(
                "BUS CAN",
                "TX 1A C1",
                "TX 1A C9",
                "RX 7F 1A 31 -> Refused 31");
        }

        [TestMethod]
        public void CAN_GarbageAndShortFrames_AreOther()
        {
            Run(
                "BUS CAN",
                "TX 3D 00",
                "RX -> Other",
                "RX 00 -> Other",
                "RX 00 3D 00 -> Other",
                "RX 7F -> Other",
                "RX 7D -> Other",
                "RX 7D 00 6A 3D E5 2C -> Positive");
        }

        [TestMethod]
        public void CAN_SendsWithNoReply_LeaveTheExchangeInFlight()
        {
            Run(
                "BUS CAN",
                "TX 10 02",
                "TX 3E",
                "TX A5 03",
                "RX 50 -> Positive",
                "TX 20",
                "RX 60 -> Positive",
                "TX 04",
                "RX 44 -> Other");
        }

        [TestMethod]
        public void CAN_ExecutingBlock_KernelStartedOrPlainAck()
        {
            Run(
                "BUS CAN",
                "TX 36 00 00 00 00 FF 90 00",
                "RX 99 -> Other",
                "RX 76 -> Positive",
                "TX 36 80 00 00 00 FF 90 00",
                "RX 99 -> Positive",
                "TX 36 80 00 00 00 FF 90 00",
                "RX 76 -> Positive");
        }

        [TestMethod]
        public void BusSwitch_ForgetsTheExchangeInFlight()
        {
            Run(
                "TX 6C 10 F0 3C 0A",
                "BUS CAN",
                "RX 6C F0 10 7C 0A 00 C0 76 7E -> NoExchange",
                "TX 1A C1",
                "RX 6C F0 10 7C 0A 00 C0 76 7E -> Other",
                "BUS VPW",
                "TX 6C 10 F0 3C 0A",
                "RX 6C F0 10 7C 0A 00 C0 76 7E -> Positive");
        }

        // ======== Random traffic ========

        /// <summary>
        /// Seeded random requests and replies on both buses: well-formed replies, refusals with any
        /// code, replies to other commands, and noise. Every verdict must fit the rules, and every
        /// verdict must turn up.
        /// </summary>
        [TestMethod]
        public void RandomTraffic_EveryVerdictFitsTheRules()
        {
            Random random = new Random(20261212);
            ExchangeCheck check = new ExchangeCheck();
            bool vpw = true;
            CommandDefinition? asked = null;    // the command in flight
            byte[] askedPayload = Array.Empty<byte>();
            CommandDefinition? before = null;   // the one before it
            bool done = false;                  // its one reply or refusal has come
            Dictionary<ExchangeVerdict, int> seen = new Dictionary<ExchangeVerdict, int>();

            for (int i = 0; i < 20000; i++)
            {
                Framing framing = vpw ? PcmHacking.VPW.FramingRules : GMLAN.FramingRules;
                CommandTable table = vpw ? PcmHacking.VPW.Commands : GMLAN.Commands;
                int roll = random.Next(100);
                string where = $"step {i}, {framing.Bus}";

                if (roll < 1)
                {
                    vpw = !vpw;
                    check.Reset();
                    asked = before = null;
                    continue;
                }

                if (roll < 20)
                {
                    byte[] payload = RandomRequest(random, table);
                    Message request = Frame(framing, payload, toModule: true);
                    (CommandDefinition? command, _) = check.Begin(framing, table, request);
                    if (command != null && command.Reply != ReplyKind.None)
                    {
                        before = asked;
                        asked = command;
                        askedPayload = payload;
                        done = false;
                    }

                    continue;
                }

                Message message;
                bool wellFormedReply = false;
                bool ownRefusal = false;
                if (asked != null && roll < 45 && asked.Steps.Count > 0 && asked.Steps.Last().Services.Count > 0)
                {
                    // A well-formed reply to the request in flight: any step of it, usually the last.
                    int index = random.Next(3) == 0 ? random.Next(asked.Steps.Count) : asked.Steps.Count - 1;
                    ReplyStep step = asked.Steps[index];
                    if (step.Services.Count == 0)
                    {
                        step = asked.Steps.Last();
                        index = asked.Steps.Count - 1;
                    }

                    List<byte> reply = new List<byte> { step.Services[random.Next(step.Services.Count)] };
                    reply.AddRange(askedPayload.Skip(1).Take(step.Echoed));
                    reply.AddRange(RandomBytes(random, random.Next(6)));
                    message = Frame(framing, reply.ToArray(), toModule: false);
                    wellFormedReply = index == asked.Steps.Count - 1 && askedPayload.Length >= 1 + step.Echoed;
                }
                else if (asked != null && roll < 60)
                {
                    // A refusal of the request in flight, repeating it when the bus does.
                    List<byte> reply = new List<byte> { 0x7F, asked.Service };
                    if (framing.CodeIsLastByte)
                    {
                        reply.AddRange(askedPayload.Skip(1));
                    }

                    reply.Add(random.Next(4) == 0 ? (byte)0x78 : (byte)random.Next(256));
                    message = Frame(framing, reply.ToArray(), toModule: false);
                    ownRefusal = true;
                }
                else if (roll < 75)
                {
                    // A reply or refusal to some other command.
                    CommandDefinition other = table.All[random.Next(table.All.Count)];
                    byte first = random.Next(2) == 0 || other.Steps.Count == 0 || other.Steps[0].Services.Count == 0
                        ? (byte)0x7F
                        : other.Steps[0].Services[0];
                    List<byte> reply = new List<byte> { first };
                    if (first == 0x7F)
                    {
                        reply.Add(other.Service);
                    }

                    reply.AddRange(RandomBytes(random, random.Next(5)));
                    message = Frame(framing, reply.ToArray(), toModule: false);
                }
                else
                {
                    message = new Message(RandomBytes(random, random.Next(14)));
                }

                ExchangeVerdict verdict = check.Classify(message, out byte code);
                seen[verdict] = seen.TryGetValue(verdict, out int count) ? count + 1 : 1;
                byte[] got = framing.Payload(message);
                string what = $"{where}: {message.GetBytes().ToHex()} -> {verdict}";

                switch (verdict)
                {
                    case ExchangeVerdict.NoExchange:
                        Assert.IsNull(asked, what);
                        break;

                    case ExchangeVerdict.Positive:
                    case ExchangeVerdict.SequenceStep:
                        Assert.IsNotNull(asked, what);
                        Assert.IsFalse(done, what + " (the exchange had ended)");
                        Assert.IsTrue(asked!.Steps.Any(s => s.Services.Contains(got[0])), what);
                        break;

                    case ExchangeVerdict.Refused:
                    case ExchangeVerdict.StillWorking:
                        Assert.IsNotNull(asked, what);
                        Assert.IsFalse(done, what + " (the exchange had ended)");
                        Assert.AreEqual(0x7F, got[0], what);
                        Assert.AreEqual(asked!.Service, got[1], what);
                        Assert.AreEqual(verdict == ExchangeVerdict.StillWorking, code == 0x78, what);
                        break;

                    case ExchangeVerdict.Late:
                        Assert.IsNotNull(asked, what);
                        Assert.IsTrue(
                            got[0] == 0x7F
                            || asked!.Steps.Any(s => s.Services.Contains(got[0]))
                            || (before != null && before.Steps.Any(s => s.Services.Contains(got[0]))),
                            what);
                        break;
                }

                if (asked != null && !done && wellFormedReply)
                {
                    Assert.IsTrue(verdict == ExchangeVerdict.Positive, what + " (a well-formed reply)");
                }

                if (asked != null && !done && ownRefusal)
                {
                    Assert.IsTrue(verdict == ExchangeVerdict.Refused || verdict == ExchangeVerdict.StillWorking, what + " (its own refusal)");
                }

                if (asked != null && (asked.Reply == ReplyKind.One || asked.Reply == ReplyKind.Sequence)
                    && (verdict == ExchangeVerdict.Positive || verdict == ExchangeVerdict.Refused))
                {
                    done = true;
                }
            }

            foreach (ExchangeVerdict verdict in Enum.GetValues(typeof(ExchangeVerdict)))
            {
                Assert.IsTrue(seen.ContainsKey(verdict), $"no {verdict} in the random traffic");
            }
        }

        /// <summary>
        /// Noise around a real exchange through the core, a real request and the real parsers:
        /// nothing that is neither the reply nor a refusal may end the exchange on either side, so
        /// every run gets its value and no shadow line.
        /// </summary>
        [TestMethod]
        public async Task RandomNoise_VPW_NeverEndsTheExchange()
        {
            Random random = new Random(1207);
            for (int run = 0; run < 100; run++)
            {
                (Protocol core, ScriptedDevice device, MockLogger logger) = Create();
                List<byte[]?> traffic = Noise(random, run, header: new byte[] { 0x6C, 0xF0, 0x10 }, serviceIndex: 3, avoid: new byte[] { 0x74, 0x7F });
                traffic.Add(Hex("6C F0 10 74 00 44"));
                device.Script(traffic.ToArray());

                OSIDInfo p59 = new OSIDInfo(PcmType.P59);
                Response<bool> result = await core.Request(Bytes("6C 10 F0 34 00 08 A7 FF 80 00"),
                    m => core.VPW.ParseUploadPermissionResponse(p59, m), CancellationToken.None, maxTimeouts: 10);

                Assert.AreEqual(ResponseStatus.Success, result.Status, $"run {run}");
                AssertNoShadowLines(logger, $"run {run}");
            }
        }

        [TestMethod]
        public async Task RandomNoise_CAN_NeverEndsTheExchange()
        {
            Random random = new Random(1212);
            for (int run = 0; run < 100; run++)
            {
                (Protocol core, ScriptedDevice device, MockLogger logger) = Create();
                await core.SetProtocol(BusProtocol.Can500k);
                List<byte[]?> traffic = Noise(random, run, header: Array.Empty<byte>(), serviceIndex: 0, avoid: new byte[] { 0x7D, 0x7F });
                traffic.Add(Hex("7D 00 6A 3D E5 2C"));
                device.Script(traffic.ToArray());

                Response<ulong> result = await core.Request(Bytes("3D 00"), core.GMLAN.ParseKernelVersionResponse,
                    CancellationToken.None, maxTimeouts: 10, accept: AcceptAll);

                Assert.AreEqual(ResponseStatus.Success, result.Status, $"run {run}");
                Assert.AreEqual(0x6A3DE52C00ul, result.Value, $"run {run}");
                AssertNoShadowLines(logger, $"run {run}");
            }
        }

        // ======== Through the core with the real parsers ========
        //
        // Each of these pins what a request does with the injected traffic. Since step 5 the table's
        // verdict is the one that counts and the parsers only decode; the three tests named for the
        // disagreements step 4 found say what changed.

        [TestMethod]
        public async Task Core_VPW_MessagesForOtherModules_NeverReachTheCheck()
        {
            (Protocol core, ScriptedDevice device, MockLogger logger) = Create();
            device.Script(
                Hex("6C 40 F0 3C 0A"),                  // to another module
                Hex("6C F0 40 7C 0A 00 00 00 01"),      // to us, from another module
                Hex("6C F0 10 7C 0A 00 C0 76 7E"));

            Response<uint> result = await RequestOperatingSystemId(core);

            Assert.AreEqual(ResponseStatus.Success, result.Status);
            Assert.AreEqual(0x00C0767Eu, result.Value);
            AssertNoShadowLines(logger);
        }

        [TestMethod]
        public async Task Core_VPW_StrayMessageFromThePCM_IsReadPast()
        {
            (Protocol core, ScriptedDevice device, MockLogger logger) = Create();
            device.Script(
                Hex("6C F0 10 7D 00 6B 1B 79 26 01"),
                Hex("6C F0 10 7C 0A 00 C0 76 7E"));

            Response<uint> result = await RequestOperatingSystemId(core);

            // Since #233 the block-read parser reads past anything that is not this block's reply,
            // as the table does. Before, it failed the read here.
            Assert.AreEqual(ResponseStatus.Success, result.Status);
            Assert.AreEqual(0x00C0767Eu, result.Value);
            AssertNoShadowLines(logger);
        }

        [TestMethod]
        public async Task Core_VPW_LateReplyForAnotherBlock_IsReadPast()
        {
            (Protocol core, ScriptedDevice device, MockLogger logger) = Create();
            await core.SendMessage(Bytes("6C 10 F0 3C 08"));
            device.Script(
                Hex("6C F0 10 7C 08 00 00 00 08"),
                Hex("6C F0 10 7C 0A 00 C0 76 7E"));

            Response<uint> result = await RequestOperatingSystemId(core);

            // Since #233 the parser checks the block number, so block 08's late reply is read past
            // and the OS id comes back. Before, block 08's value came back as the OS id.
            Assert.AreEqual(ResponseStatus.Success, result.Status);
            Assert.AreEqual(0x00C0767Eu, result.Value);
            AssertNoShadowLines(logger);
        }

        [TestMethod]
        public async Task Core_VPW_RefusalOfTheRead_BothEndIt()
        {
            (Protocol core, ScriptedDevice device, MockLogger logger) = Create();
            device.Script(Hex("6C F0 10 7F 3C 0A 31"));

            Response<uint> result = await RequestOperatingSystemId(core);

            Assert.AreEqual(ResponseStatus.Error, result.Status);
            AssertNoShadowLines(logger);
        }

        [TestMethod]
        public async Task Core_VPW_RefusedUpload_EndsAtOnce()
        {
            (Protocol core, ScriptedDevice device, MockLogger logger) = Create();
            device.Script(Hex("6C F0 10 7F 34 00 08 A7 FF 80 33"));

            Response<bool> result = await RequestUploadPermission(core);

            // Before step 5 the parser's Refused made Query read on, time out and ask again, and
            // the caller got Error. The check ends it on the refusal.
            Assert.AreEqual(ResponseStatus.Refused, result.Status);
            Assert.AreEqual(1, device.Sent.Count);
            AssertNoShadowLines(logger);
        }

        [TestMethod]
        public async Task Core_VPW_StillWorkingThenTheReply_BothWait()
        {
            (Protocol core, ScriptedDevice device, MockLogger logger) = Create();
            device.Script(
                Hex("6C F0 10 7F 34 00 08 A7 FF 80 78"),
                Hex("6C F0 10 7F 34 00 08 A7 FF 80 78"),
                Hex("6C F0 10 74 00 44"));

            Response<bool> result = await RequestUploadPermission(core);

            Assert.AreEqual(ResponseStatus.Success, result.Status);
            AssertNoShadowLines(logger);
        }

        [TestMethod]
        public async Task Core_VPW_ReplyAfterATimeout_IsStillTaken()
        {
            (Protocol core, ScriptedDevice device, MockLogger logger) = Create();
            device.Script(null, null, Hex("6C F0 10 7C 0A 00 C0 76 7E"));

            Response<uint> result = await RequestOperatingSystemId(core, maxTimeouts: 5);

            Assert.AreEqual(ResponseStatus.Success, result.Status);
            Assert.AreEqual(1, device.Sent.Count);
            AssertNoShadowLines(logger);
        }

        [TestMethod]
        public async Task Core_CAN_RefusalOfAnotherService_IsReadPast()
        {
            (Protocol core, ScriptedDevice device, MockLogger logger) = Create();
            await core.SetProtocol(BusProtocol.Can500k);
            device.Script(Hex("7F 1A 31"), Hex("7D 00 6A 3D E5 2C"));

            Response<ulong> result = await RequestKernelVersion(core);

            // Before step 5 the GMLAN parser stopped on any refusal, whatever it refused, and the
            // query failed. The check drops a refusal of another service.
            Assert.AreEqual(ResponseStatus.Success, result.Status);
            Assert.AreEqual(0x6A3DE52C00ul, result.Value);
            Assert.IsTrue(logger.DebugMessages.Any(line => line.StartsWith("Dropped 7F 1A 31: Other", StringComparison.Ordinal)));
            AssertNoShadowLines(logger);
        }

        [TestMethod]
        public async Task Core_CAN_ReplyToAnotherQuery_BothReadPast()
        {
            (Protocol core, ScriptedDevice device, MockLogger logger) = Create();
            await core.SetProtocol(BusProtocol.Can500k);
            device.Script(Hex("7D 01 00 00 00 01"), Hex("98"), Hex("7D 00 6A 3D E5 2C"));

            Response<ulong> result = await RequestKernelVersion(core);

            Assert.AreEqual(ResponseStatus.Success, result.Status);
            AssertNoShadowLines(logger);
        }

        [TestMethod]
        public async Task Core_CAN_StillWorkingPastTheLimit_EndsIt()
        {
            (Protocol core, ScriptedDevice device, MockLogger logger) = Create();
            await core.SetProtocol(BusProtocol.Can500k);
            for (int i = 0; i < 51; i++)
            {
                device.Script(Hex("7F 3D 78"));
            }

            Response<ulong> result = await RequestKernelVersion(core);

            // Fifty "still working" replies are waited through; the 51st ends the request.
            Assert.AreEqual(ResponseStatus.Error, result.Status);
            Assert.AreEqual(0, device.Unread);
            Assert.AreEqual(1, device.Sent.Count);
            Assert.IsTrue(logger.DebugMessages.Contains("Response pending limit reached; giving up the wait."));
            AssertNoShadowLines(logger);
        }

        [TestMethod]
        public async Task Core_CAN_ReturnToNormal_SkipsTheBootLoaderMarker()
        {
            (Protocol core, ScriptedDevice device, MockLogger logger) = Create();
            await core.SetProtocol(BusProtocol.Can500k);
            device.Script(Hex("98"), Hex("60"));

            Response<bool> result = await core.Request(Bytes("20"),
                m => m.GetBytes().Length > 0 && m.GetBytes()[0] == 0x60
                    ? Response.Create(ResponseStatus.Success, true)
                    : Response.Create(ResponseStatus.UnexpectedResponse, false),
                CancellationToken.None, maxTimeouts: 1, accept: AcceptAll);

            Assert.AreEqual(ResponseStatus.Success, result.Status);
            AssertNoShadowLines(logger);
        }

        [TestMethod]
        public async Task Core_Request_ChecksWhatIsLeftOverFromTheLastExchange()
        {
            (Protocol core, ScriptedDevice device, MockLogger logger) = Create();
            device.Script(null, null);
            Response<uint> first = await RequestOperatingSystemId(core);
            Assert.AreEqual(ResponseStatus.Timeout, first.Status);

            // The OS id arrives after the request gave up, with some chatter, before the next one.
            device.Arrive(Hex("6C F0 10 7C 0A 00 C0 76 7E"), Hex("8C FE 40 3F"));
            device.Script(Hex("6C F0 10 7C 08 00 00 00 08"));
            Response<uint> second = await core.Request(Bytes("6C 10 F0 3C 08"),
                m => core.VPW.ParseUInt32FromBlockReadResponse(m, BlockId.CalibrationID), CancellationToken.None, maxTimeouts: 1);

            Assert.AreEqual(ResponseStatus.Success, second.Status);
            Assert.AreEqual(8u, second.Value);
            Assert.IsTrue(logger.DebugMessages.Contains("Left over from the VPW read block exchange: 6C F0 10 7C 0A 00 C0 76 7E (Positive)."));
            Assert.IsTrue(logger.DebugMessages.Contains("1 other message(s) left over from before this request."));
            AssertNoShadowLines(logger);
        }

        [TestMethod]
        public async Task Core_Request_NamesASecondSendTheTableCallsUnsafe()
        {
            (Protocol core, ScriptedDevice device, MockLogger logger) = Create();
            device.Script(null, null);

            Response<bool> result = await core.Request(Bytes("6C 10 F0 27 02 12 34"),
                m => Response.Create(ResponseStatus.Success, true), CancellationToken.None, maxTimeouts: 1);

            // Resends stay as they were before step 5 (open decision 3); the log says where the
            // table disagrees.
            Assert.AreEqual(ResponseStatus.Timeout, result.Status);
            Assert.AreEqual(2, device.Sent.Count);
            StringAssert.Contains(ShadowLines(logger).Single(), "VPW key: sending it again, though the table says a resend is not safe.");
        }

        [TestMethod]
        public async Task Core_Request_RefusalThatIsData_GoesToTheDecoder()
        {
            (Protocol core, ScriptedDevice device, MockLogger logger) = Create();
            await core.SetProtocol(BusProtocol.Can500k);
            device.Script(Hex("7F 3E 12"), Hex("7F 27 35"));

            Response<string> result = await core.Request(Bytes("27 02 12 34"),
                m => m.GetBytes()[0] == 0x7F
                    ? Response.Create(ResponseStatus.Success, "invalid key " + m.GetBytes()[2].ToString("X2"))
                    : Response.Create(ResponseStatus.Success, "unlocked"),
                CancellationToken.None, maxTimeouts: 1, accept: AcceptAll);

            Assert.AreEqual(ResponseStatus.Success, result.Status);
            Assert.AreEqual("invalid key 35", result.Value);
            Assert.AreEqual(0, device.Unread);
            AssertNoShadowLines(logger);
        }

        [TestMethod]
        public async Task Core_Request_Cancelled_SendsNothing()
        {
            (Protocol core, ScriptedDevice device, MockLogger logger) = Create();
            device.Script(Hex("6C F0 10 7C 0A 00 C0 76 7E"));

            Response<uint> result = await core.Request(Bytes("6C 10 F0 3C 0A"),
                m => core.VPW.ParseUInt32FromBlockReadResponse(m, BlockId.OperatingSystemID), new CancellationToken(canceled: true));

            Assert.AreEqual(ResponseStatus.Cancelled, result.Status);
            Assert.AreEqual(0, device.Sent.Count);
        }

        [TestMethod]
        public async Task Core_RequestAll_ReadLimitEndsAChatteringBus()
        {
            (Protocol core, ScriptedDevice device, MockLogger _) = Create();
            device.Script(Enumerable.Range(0, 20).Select(_ => Hex("6C F0 10 68 00")).ToArray());

            Response<IReadOnlyList<Response<bool>>> result = await core.RequestAll(Bytes("6C FE F0 28 00"),
                m => Response.Create(ResponseStatus.Success, true), CancellationToken.None, maxReads: 5);

            Assert.AreEqual(ResponseStatus.Success, result.Status);
            Assert.AreEqual(5, result.Value.Count);
            Assert.AreEqual(15, device.Unread);
            Assert.AreEqual(1, device.Sent.Count);
        }

        [TestMethod]
        public async Task Core_RequestAll_Cancelled_SendsNothing()
        {
            (Protocol core, ScriptedDevice device, MockLogger _) = Create();
            device.Script(Hex("6C F0 10 68 00"));

            Response<IReadOnlyList<Response<bool>>> result = await core.RequestAll(Bytes("6C FE F0 28 00"),
                m => Response.Create(ResponseStatus.Success, true), new CancellationToken(canceled: true));

            Assert.AreEqual(ResponseStatus.Cancelled, result.Status);
            Assert.AreEqual(0, result.Value.Count);
            Assert.AreEqual(0, device.Sent.Count);
        }

        [TestMethod]
        public async Task Core_RequestAll_TakesOnlyTheModuleAsked_WhenTheTableSaysSo()
        {
            (Protocol core, ScriptedDevice device, MockLogger _) = Create();
            device.Script(
                Hex("6C F0 18 59 03 00 DA"),          // the transmission, not asked
                Hex("6C F0 10 59 01 71 DA"),
                null);

            Response<IReadOnlyList<Response<byte>>> result = await core.RequestAll(Bytes("6C 10 F0 19 DA FF 00"),
                m => Response.Create(ResponseStatus.Success, m[2]), CancellationToken.None);

            CollectionAssert.AreEqual(new byte[] { 0x10 }, result.Value.Select(r => r.Value).ToArray());
        }

        [TestMethod]
        public async Task Core_CAN_DirectReadOfTheMarker_IsNamed()
        {
            (Protocol core, ScriptedDevice device, MockLogger logger) = Create();
            await core.SetProtocol(BusProtocol.Can500k);
            device.Script(Hex("98"));

            await core.SendMessage(Bytes("20"));
            await core.ReceiveMessage();
            await core.SendMessage(Bytes("3D 00"));

            StringAssert.Contains(ShadowLines(logger).Single(), "CAN return to normal: the table would drop 98 (Other)");
        }

        [TestMethod]
        public async Task Core_BusSwitch_EndsTheExchangeInFlight()
        {
            (Protocol core, ScriptedDevice device, MockLogger logger) = Create();
            device.Script(Hex("7C 0A 00 C0 76 7E"));

            await core.SendMessage(Bytes("6C 10 F0 3C 0A"));
            await core.SetProtocol(BusProtocol.Can500k);
            await core.ReceiveMessage();
            await core.SendMessage(Bytes("1A C1"));

            StringAssert.Contains(ShadowLines(logger).Single(), "no request yet: the table would drop 7C 0A 00 C0 76 7E (NoExchange)");
        }

        [TestMethod]
        public async Task Core_Monitor_ChecksNothing()
        {
            (Protocol core, ScriptedDevice device, MockLogger logger) = Create();
            Assert.IsTrue(await core.BeginMonitor(BusProtocol.VPW));
            device.Script(Hex("6C F0 10 7D 00 6B"), Hex("8C FE 40 3F"), Hex("6C F0 10 7C 0A"));

            await core.SendMessage(Bytes("6C 10 F0 3C 0A"));
            await core.ReceiveMessage();
            await core.ReceiveMessage();
            await core.SendMessage(Bytes("6C 10 F0 99 01"));
            await core.ReceiveMessage();
            await core.EndMonitor();
            await core.SendMessage(Bytes("6C 10 F0 3C 0A"));

            AssertNoShadowLines(logger);
        }

        // ======== Helpers ========

        private static readonly Func<Message, Predicate<Message>> AcceptAll = _ => (m => true);

        /// <summary>Run a script against a fresh check: see the class remarks for its lines.</summary>
        private static void Run(params string[] script)
        {
            ExchangeCheck check = new ExchangeCheck();
            Framing framing = PcmHacking.VPW.FramingRules;
            CommandTable table = PcmHacking.VPW.Commands;

            for (int i = 0; i < script.Length; i++)
            {
                string line = script[i].Trim();
                string where = $"line {i + 1}: {line}";

                if (line == "BUS CAN" || line == "BUS VPW")
                {
                    bool can = line == "BUS CAN";
                    framing = can ? GMLAN.FramingRules : PcmHacking.VPW.FramingRules;
                    table = can ? GMLAN.Commands : PcmHacking.VPW.Commands;
                    check.Reset();
                }
                else if (line.StartsWith("TX", StringComparison.Ordinal))
                {
                    check.Begin(framing, table, Bytes(line.Substring(2)));
                }
                else if (line.StartsWith("RX", StringComparison.Ordinal))
                {
                    int arrow = line.IndexOf("->", StringComparison.Ordinal);
                    Assert.IsTrue(arrow > 0, "no verdict on " + where);
                    Message message = Bytes(line.Substring(2, arrow - 2));
                    string[] expected = line.Substring(arrow + 2).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);

                    ExchangeVerdict verdict = check.Classify(message, out byte code);

                    Assert.AreEqual((ExchangeVerdict)Enum.Parse(typeof(ExchangeVerdict), expected[0]), verdict, where);
                    if (expected.Length > 1)
                    {
                        Assert.AreEqual(byte.Parse(expected[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture), code, where + " (code)");
                    }
                }
                else
                {
                    Assert.Fail("unreadable script " + where);
                }
            }
        }

        private static Task<Response<uint>> RequestOperatingSystemId(Protocol core, int maxTimeouts = 1)
            => core.Request(Bytes("6C 10 F0 3C 0A"),
                m => core.VPW.ParseUInt32FromBlockReadResponse(m, BlockId.OperatingSystemID),
                CancellationToken.None, maxTimeouts);

        private static Task<Response<bool>> RequestUploadPermission(Protocol core)
        {
            OSIDInfo p59 = new OSIDInfo(PcmType.P59);
            return core.Request(Bytes("6C 10 F0 34 00 08 A7 FF 80 00"),
                m => core.VPW.ParseUploadPermissionResponse(p59, m), CancellationToken.None, maxTimeouts: 1);
        }

        private static Task<Response<ulong>> RequestKernelVersion(Protocol core)
            => core.Request(Bytes("3D 00"), core.GMLAN.ParseKernelVersionResponse,
                CancellationToken.None, maxTimeouts: 1, accept: AcceptAll);

        /// <summary>
        /// Up to 30 messages and three silences of noise. Half carry the header (so they pass the
        /// address check); none has a service byte in <paramref name="avoid"/>.
        /// </summary>
        private static List<byte[]?> Noise(Random random, int run, byte[] header, int serviceIndex, byte[] avoid)
        {
            List<byte[]?> traffic = new List<byte[]?>();
            int silences = 0;
            int count = random.Next(31);
            for (int i = 0; i < count; i++)
            {
                if (silences < 3 && random.Next(10) == 0)
                {
                    traffic.Add(null);
                    silences++;
                    continue;
                }

                byte[] bytes = random.Next(2) == 0
                    ? header.Concat(RandomBytes(random, random.Next(12))).ToArray()
                    : RandomBytes(random, random.Next(14));
                if (bytes.Length > serviceIndex && avoid.Contains(bytes[serviceIndex]))
                {
                    bytes[serviceIndex] = 0x55;
                }

                traffic.Add(bytes);
            }

            return traffic;
        }

        private static byte[] RandomRequest(Random random, CommandTable table)
        {
            if (random.Next(10) == 0)
            {
                // A request no table has.
                return new[] { (byte)0x0F }.Concat(RandomBytes(random, random.Next(4))).ToArray();
            }

            CommandDefinition command = table.All[random.Next(table.All.Count)];
            return new[] { command.Service }
                .Concat(command.SubFunction)
                .Concat(RandomBytes(random, random.Next(5)))
                .ToArray();
        }

        /// <summary>A payload as a request to the PCM or a reply from it, in the bus's layout.</summary>
        private static Message Frame(Framing framing, byte[] payload, bool toModule)
        {
            return framing.ServiceIndex == 0
                ? new Message(payload)
                : new Message((toModule ? new byte[] { 0x6C, 0x10, 0xF0 } : new byte[] { 0x6C, 0xF0, 0x10 }).Concat(payload).ToArray());
        }

        private static byte[] RandomBytes(Random random, int count)
        {
            byte[] bytes = new byte[count];
            random.NextBytes(bytes);
            return bytes;
        }

        private static (Protocol core, ScriptedDevice device, MockLogger logger) Create()
        {
            MockLogger logger = new MockLogger();
            ScriptedDevice device = new ScriptedDevice(new MockLogger());
            return (new Protocol(device, logger), device, logger);
        }

        private static string[] ShadowLines(MockLogger logger)
            => logger.DebugMessages.Where(line => line.StartsWith(Protocol.ExchangeCheckLogPrefix, StringComparison.Ordinal)).ToArray();

        private static void AssertNoShadowLines(MockLogger logger, string context = "")
        {
            string[] lines = ShadowLines(logger);
            Assert.AreEqual(0, lines.Length, context + Environment.NewLine + string.Join(Environment.NewLine, lines));
        }

        private static Message Bytes(string hex) => new Message(Hex(hex));

        private static byte[] Hex(string hex)
            => hex.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(b => byte.Parse(b, NumberStyles.HexNumber, CultureInfo.InvariantCulture))
                .ToArray();
    }
}
