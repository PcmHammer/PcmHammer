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
    /// Keep-alive in the protocol core, from step 6 of Docs/comms-layer-design.md. The command sets
    /// switch it on and off; while it is on, the core sends a tool present (VPW) or tester present
    /// (CAN) before a send once one is due. It replaced the tool-present notifier and the calls to it
    /// scattered through the loops.
    /// </summary>
    [TestClass]
    public class KeepAliveTests
    {
        private const string ToolPresent = "8C FE F0 3F";
        private const string OsidRequest = "6C 10 F0 3C 0A";
        private const string OsidReply = "6C F0 10 7C 0A 00 C0 76 7E";

        [TestMethod]
        public async Task Off_NoKeepAlive()
        {
            (Protocol protocol, ScriptedDevice device) = Create();
            protocol.KeepAliveInterval = TimeSpan.Zero;

            await Ask(protocol, device);
            await Ask(protocol, device);

            CollectionAssert.AreEqual(new[] { OsidRequest, OsidRequest }, Sent(device));
        }

        [TestMethod]
        public async Task On_OneGoesFirstWhenDue()
        {
            (Protocol protocol, ScriptedDevice device) = Create();
            protocol.KeepAliveInterval = TimeSpan.Zero;
            protocol.StartKeepAlive();

            await Ask(protocol, device);
            await Ask(protocol, device);

            CollectionAssert.AreEqual(new[] { ToolPresent, OsidRequest, ToolPresent, OsidRequest }, Sent(device));
            Assert.AreEqual(ReplyPlan.None, device.Plans[0], "A keep-alive gets no reply.");
        }

        [TestMethod]
        public async Task On_NoneAgainUntilTheIntervalHasPassed()
        {
            (Protocol protocol, ScriptedDevice device) = Create();
            protocol.KeepAliveInterval = TimeSpan.FromHours(1);
            protocol.StartKeepAlive();

            await Ask(protocol, device);
            await Ask(protocol, device);

            // The first is due because none has gone out yet.
            CollectionAssert.AreEqual(new[] { ToolPresent, OsidRequest, OsidRequest }, Sent(device));
        }

        [TestMethod]
        public async Task AKeepAliveIsNotFollowedByAnotherBeforeSomethingElseGoesOut()
        {
            (Protocol protocol, ScriptedDevice device) = Create();
            protocol.KeepAliveInterval = TimeSpan.Zero;
            protocol.StartKeepAlive();

            // The read kernel's tool present between blocks, then the block request.
            await protocol.SendKeepAlive();
            await Ask(protocol, device);

            CollectionAssert.AreEqual(new[] { ToolPresent, OsidRequest }, Sent(device));
        }

        [TestMethod]
        public async Task RawSendsGetOneToo()
        {
            (Protocol protocol, ScriptedDevice device) = Create();
            protocol.KeepAliveInterval = TimeSpan.Zero;
            protocol.StartKeepAlive();

            await protocol.SendMessage(new Message(Hex(OsidRequest)));

            CollectionAssert.AreEqual(new[] { ToolPresent, OsidRequest }, Sent(device));
        }

        [TestMethod]
        public async Task AnInterfaceThatSendsLongFramesSlowly_GetsOneBeforeEverySend()
        {
            // The ScanTool LX, MX and SX: one long frame can take most of the 2 seconds.
            (Protocol protocol, ScriptedDevice device) = Create();
            device.SendLongFramesSlowly();
            protocol.KeepAliveInterval = TimeSpan.FromHours(1);
            protocol.StartKeepAlive();

            await Ask(protocol, device);
            await Ask(protocol, device);

            CollectionAssert.AreEqual(new[] { ToolPresent, OsidRequest, ToolPresent, OsidRequest }, Sent(device));
        }

        [TestMethod]
        public async Task WhileWaiting_OneAfterEachEmptyWindow_EvenWhenOff()
        {
            (Protocol protocol, ScriptedDevice device) = Create();
            device.Script(null, null, Hex(OsidReply));

            Response<bool> reply = await protocol.Request(
                new Message(Hex(OsidRequest)),
                message => Response.Create(ResponseStatus.Success, true),
                CancellationToken.None,
                maxTimeouts: 3,
                keepAliveWhileWaiting: true);

            Assert.AreEqual(ResponseStatus.Success, reply.Status);
            CollectionAssert.AreEqual(new[] { OsidRequest, ToolPresent, ToolPresent }, Sent(device));
        }

        [TestMethod]
        public async Task OnCan_ItIsTesterPresent()
        {
            (Protocol protocol, ScriptedDevice device) = Create();
            await protocol.SetProtocol(BusProtocol.Can500k);

            await protocol.SendKeepAlive();

            CollectionAssert.AreEqual(new[] { "3E" }, Sent(device));
            Assert.AreEqual(ReplyPlan.None, device.Plans[0]);
        }

        [TestMethod]
        public async Task SwitchingToTheOtherBusTurnsItOff()
        {
            (Protocol protocol, ScriptedDevice _) = Create();
            protocol.StartKeepAlive();

            await protocol.SetProtocol(BusProtocol.VPW);
            Assert.IsTrue(protocol.KeepAliveOn, "Setting the bus it is already on changes nothing.");

            await protocol.SetProtocol(BusProtocol.Can500k);
            Assert.IsFalse(protocol.KeepAliveOn);
        }

        // ======== Where the command sets switch it ========

        [TestMethod]
        public async Task SilencingTheBusTurnsItOn_AndTheKernelExitTurnsItOff()
        {
            (Protocol protocol, ScriptedDevice device) = Create();
            protocol.KeepAliveInterval = TimeSpan.Zero;
            Vehicle vehicle = new Vehicle(protocol, new MockLogger(), string.Empty);

            await vehicle.SuppressChatter();
            Assert.IsTrue(protocol.KeepAliveOn);

            await vehicle.ExitKernel();
            Assert.IsFalse(protocol.KeepAliveOn);

            // Silence the bus, a tool present right after as before, and the exit with none before it.
            string[] sent = Sent(device);
            Assert.AreEqual(3, sent.Length, string.Join(" | ", sent));
            Assert.AreEqual("6C FE F0 28 00", sent[0]);
            Assert.AreEqual(ToolPresent, sent[1]);
            StringAssert.EndsWith(sent[2], "20");
        }

        [TestMethod]
        public async Task UnlockTurnsItOn_AndSendsOneBeforeTheSeed()
        {
            (Protocol protocol, ScriptedDevice device) = Create();
            Vehicle vehicle = new Vehicle(protocol, new MockLogger(), string.Empty);
            device.Script(
                Hex("6C F0 10 67 01 12 34"),
                Hex("6C F0 10 67 02 34"));

            Assert.IsTrue(await vehicle.UnlockEcu(40, CancellationToken.None));

            Assert.IsTrue(protocol.KeepAliveOn);
            string[] sent = Sent(device);
            Assert.AreEqual(ToolPresent, sent[0]);
            Assert.AreEqual("6C 10 F0 27 01", sent[1]);
        }

        [TestMethod]
        public async Task TheCanBruteForceSessionTurnsItOnAndOff()
        {
            (Protocol protocol, ScriptedDevice _) = Create();
            await protocol.SetProtocol(BusProtocol.Can500k);
            CanCommands commands = new Vehicle(protocol, new MockLogger(), string.Empty).CreateCanCommands();

            commands.KeepSessionAlive(true);
            Assert.IsTrue(protocol.KeepAliveOn);

            commands.KeepSessionAlive(false);
            Assert.IsFalse(protocol.KeepAliveOn);
        }

        // ======== Helpers ========

        private static (Protocol, ScriptedDevice) Create()
        {
            ScriptedDevice device = new ScriptedDevice(new MockLogger());
            return (new Protocol(device, new MockLogger()), device);
        }

        private static Task<Response<bool>> Ask(Protocol protocol, ScriptedDevice device)
        {
            device.Script(Hex(OsidReply));
            return protocol.Request(
                new Message(Hex(OsidRequest)),
                message => Response.Create(ResponseStatus.Success, true),
                CancellationToken.None,
                maxTimeouts: 1);
        }

        private static string[] Sent(ScriptedDevice device) => device.Sent.Select(message => message.GetBytes().ToHex()).ToArray();

        private static byte[] Hex(string hex) => hex.Split(' ').Select(b => Convert.ToByte(b, 16)).ToArray();
    }
}
