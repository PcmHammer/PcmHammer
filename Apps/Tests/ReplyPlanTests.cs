// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PcmHacking;

namespace Tests
{
    /// <summary>
    /// Reply plans, from step 6 of Docs/comms-layer-design.md: what an interface that hears the bus
    /// only while one of its own commands runs (the ScanTool's STPX) is told to listen for after each
    /// send. The command tables give the plan, the core hands it over with every send, and the
    /// ScanTool turns it into <c>R:n</c>, where it used to guess from the timeout scenario.
    /// </summary>
    [TestClass]
    public class ReplyPlanTests
    {
        // "Until the bus is quiet" in the rows below.
        private const int UntilQuiet = -1;

        // ======== The plans from the tables ========

        [DataTestMethod]
        [DataRow("8C FE F0 3F", 0)]                          // tool present: no reply
        [DataRow("6C 10 F0 3C 01", 1)]                       // read block
        [DataRow("6C 10 F0 35 01 04 00 00 94 00", 1)]        // kernel read: the data block alone
        [DataRow("6C FE F0 28 00", UntilQuiet)]              // silence the bus: every module answers
        [DataRow("6C FE F0 A0", UntilQuiet)]                 // 4x permission: every module answers
        [DataRow("6C 10 F0 2A 01 FE FD FF FF", 2)]           // one row of two DPIDs, padded with FF
        [DataRow("6C 10 F0 2A 01 FE FD FC FB", 4)]           // one row of four DPIDs
        [DataRow("6C 10 F0 2A 24 FE FD 00 00", 3)]           // streaming: the refusal and one row of each DPID
        [DataRow("6C 10 F0 2A 14 FE FD FC 00", 4)]           // streaming, three DPIDs padded with 00
        [DataRow("6C 10 F0 2A 00", 0)]                       // halt the stream: no reply
        [DataRow("6C 10 F0 2A 00 FE FD 00 00", 0)]           // halt naming DPIDs: no reply
        [DataRow("6C 10 F0 B4", 1)]                          // no table entry: one reply
        public void VPW(string request, int replies)
        {
            Protocol protocol = new Protocol(new ScriptedDevice(new MockLogger()), new MockLogger());

            Assert.AreEqual(Expected(replies), protocol.PlanFor(new Message(Hex(request))));
        }

        [DataTestMethod]
        [DataRow("3E", 0)]                          // tester present: no reply
        [DataRow("A5 03", 0)]                       // enable programming mode: no reply
        [DataRow("35 01 04 00 00 00 00", 2)]        // kernel read: acknowledgement, then the data
        [DataRow("1A 90", UntilQuiet)]              // a module may answer "still working" first
        [DataRow("27 01", UntilQuiet)]
        [DataRow("B4", UntilQuiet)]                 // no table entry: one reply, so the same
        public async Task CAN(string request, int replies)
        {
            Protocol protocol = new Protocol(new ScriptedDevice(new MockLogger()), new MockLogger());
            await protocol.SetProtocol(BusProtocol.Can500k);

            Assert.AreEqual(Expected(replies), protocol.PlanFor(new Message(Hex(request))));
        }

        [TestMethod]
        public async Task TheCoreGivesEachSendItsPlan()
        {
            ScriptedDevice device = new ScriptedDevice(new MockLogger());
            Protocol protocol = new Protocol(device, new MockLogger());
            device.Script(Hex("6C F0 10 7C 01 00 31 47 31"));

            await protocol.Request(
                new Message(Hex("6C 10 F0 3C 01")),
                message => Response.Create(ResponseStatus.Success, true),
                CancellationToken.None,
                maxTimeouts: 1);
            await protocol.RequestAll(
                new Message(Hex("6C FE F0 28 00")),
                message => Response.Create(ResponseStatus.Success, true),
                CancellationToken.None);
            await protocol.SendMessage(new Message(Hex("8C FE F0 3F")));

            CollectionAssert.AreEqual(
                new[] { ReplyPlan.Count(1), ReplyPlan.UntilQuiet, ReplyPlan.None },
                device.Plans);
        }

        // ======== The ScanTool's STPX ========

        [TestMethod]
        public async Task ScanTool_NoReply_IsR0_AndAnEmptyAnswerIsFine()
        {
            (ScanToolDeviceImplementation scanTool, TestPort port, List<Message> received) = CreateScanTool("\r>");

            Assert.IsTrue(await scanTool.SendMessage(new Message(Hex("8C FE F0 3F")), ReplyPlan.None));

            Assert.AreEqual("STPX H:8CFEF0, R:0, D:3F \r", Encoding.ASCII.GetString(port.MessagesSent[0]));
            Assert.AreEqual(0, received.Count);
        }

        [TestMethod]
        public async Task ScanTool_UntilQuiet_HasNoCount_AndTakesEveryReply()
        {
            (ScanToolDeviceImplementation scanTool, TestPort port, List<Message> received) =
                CreateScanTool("6CF010680021\r6CF040680022\r\r>");

            Assert.IsTrue(await scanTool.SendMessage(new Message(Hex("6C FE F0 28 00")), ReplyPlan.UntilQuiet));

            Assert.AreEqual("STPX H:6CFEF0, D:2800 \r", Encoding.ASCII.GetString(port.MessagesSent[0]));
            CollectionAssert.AreEqual(
                new[] { "6C F0 10 68 00", "6C F0 40 68 00" },
                received.Select(message => message.GetBytes().ToHex()).ToArray());
        }

        [TestMethod]
        public async Task ScanTool_AKnownCount_IsRn()
        {
            (ScanToolDeviceImplementation scanTool, TestPort port, List<Message> _) = CreateScanTool("NO DATA\r>");

            Assert.IsTrue(await scanTool.SendMessage(new Message(Hex("6C 10 F0 2A 01 FE FD FF FF")), ReplyPlan.Count(2)));

            Assert.AreEqual("STPX H:6C10F0, R:2, D:2A01FEFDFFFF \r", Encoding.ASCII.GetString(port.MessagesSent[0]));
        }

        [TestMethod]
        public async Task ScanTool_WithoutAPlan_WaitsForOneReplyOnVPW()
        {
            // The scenario no longer matters: the data-logging scenarios used to set the count.
            (ScanToolDeviceImplementation scanTool, TestPort port, List<Message> _) = CreateScanTool("NO DATA\r>");
            scanTool.TimeoutScenario = TimeoutScenario.DataLogging3;

            Assert.IsTrue(await scanTool.SendMessage(new Message(Hex("6C 10 F0 3C 01"))));

            Assert.AreEqual("STPX H:6C10F0, R:1, D:3C01 \r", Encoding.ASCII.GetString(port.MessagesSent[0]));
        }

        // ======== Helpers ========

        private static ReplyPlan Expected(int replies) => replies == UntilQuiet ? ReplyPlan.UntilQuiet : ReplyPlan.Count(replies);

        private static (ScanToolDeviceImplementation, TestPort, List<Message>) CreateScanTool(string answer)
        {
            TestLogger logger = new TestLogger();
            TestPort port = new TestPort(logger);
            List<Message> received = new List<Message>();
            ScanToolDeviceImplementation scanTool = new ScanToolDeviceImplementation(
                received.Add,
                () => received.Count,
                port,
                logger);

            port.EnqueueBytes(Encoding.ASCII.GetBytes(answer));
            port.BytesToReceive.Position = 0;
            return (scanTool, port, received);
        }

        private static byte[] Hex(string hex) => hex.Split(' ').Select(b => Convert.ToByte(b, 16)).ToArray();
    }
}
