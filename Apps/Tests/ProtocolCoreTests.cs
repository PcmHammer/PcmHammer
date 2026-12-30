// SPDX-License-Identifier: GPL-3.0-only
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PcmHacking;

namespace Tests
{
    /// <summary>
    /// The protocol core's own decisions: which received messages belong to an exchange, and
    /// waiting through "still working" replies. Everything else in the core forwards to the device.
    /// </summary>
    [TestClass]
    public class ProtocolCoreTests
    {
        // A VPW block read from the tool (F0) to the PCM (10).
        private static readonly Message VPWRequest = new Message(new byte[] { 0x6C, 0x10, 0xF0, 0x3C, 0x01 });

        private static (Protocol core, ScriptedDevice device) Create()
        {
            ScriptedDevice device = new ScriptedDevice(new MockLogger());
            return (new Protocol(device, new MockLogger()), device);
        }

        [TestMethod]
        public async Task StillWorking_IsWaitedThroughOnCan()
        {
            (Protocol core, ScriptedDevice device) = Create();
            device.Script(
                new byte[] { 0x7F, 0x34, 0x78 },
                new byte[] { 0x7F, 0x34, 0x78 },
                new byte[] { 0x74, 0x20, 0x08, 0x00 });

            Message reply = await core.ReceiveMessage();

            CollectionAssert.AreEqual(new byte[] { 0x74, 0x20, 0x08, 0x00 }, reply.GetBytes());
        }

        [TestMethod]
        public async Task StillWorking_StopsWaitingAfterFifty()
        {
            // A module that never sends anything else must not hold the exchange for ever. The 51st
            // goes back to the caller, whose own loop then fails the exchange.
            (Protocol core, ScriptedDevice device) = Create();
            for (int i = 0; i < 60; i++)
            {
                device.Script(new byte[] { 0x7F, 0x34, 0x78 });
            }

            Message reply = await core.ReceiveMessage();

            CollectionAssert.AreEqual(new byte[] { 0x7F, 0x34, 0x78 }, reply.GetBytes());
            Assert.AreEqual(9, device.Unread, "Fifty waited through, the fifty-first returned.");
        }

        [TestMethod]
        public async Task StillWorking_OtherRefusalsAreReturned()
        {
            // 7F 34 22 is a refusal (conditions not correct), not a request to wait.
            (Protocol core, ScriptedDevice device) = Create();
            device.Script(new byte[] { 0x7F, 0x34, 0x22 });

            Message reply = await core.ReceiveMessage();

            CollectionAssert.AreEqual(new byte[] { 0x7F, 0x34, 0x22 }, reply.GetBytes());
        }

        [TestMethod]
        public async Task StillWorking_IsNotRecognisedInVPWLayout()
        {
            // Step 2 keeps behaviour unchanged, and VPW was never checked: the header comes first.
            (Protocol core, ScriptedDevice device) = Create();
            device.Script(new byte[] { 0x6C, 0xF0, 0x10, 0x7F, 0x34, 0x78 });

            Message reply = await core.ReceiveMessage();

            CollectionAssert.AreEqual(new byte[] { 0x6C, 0xF0, 0x10, 0x7F, 0x34, 0x78 }, reply.GetBytes());
        }

        [TestMethod]
        public async Task Silence_IsNull()
        {
            (Protocol core, ScriptedDevice _) = Create();

            Assert.IsNull(await core.ReceiveMessage());
        }

        [TestMethod]
        public async Task ExpectRepliesTo_DropsOtherConversations()
        {
            (Protocol core, ScriptedDevice device) = Create();
            device.Script(
                new byte[] { 0x6C, 0xF0, 0x40, 0x7C, 0x01 },        // to the tool, from another module
                new byte[] { 0x6C, 0x40, 0xF0, 0x3C, 0x01 },        // to another module
                new byte[] { 0x6C, 0xF0, 0x10, 0x7C, 0x01, 0x31 }); // the reply

            Message reply;
            using (core.ExpectRepliesTo(VPWRequest))
            {
                reply = await core.ReceiveMessage();
            }

            CollectionAssert.AreEqual(new byte[] { 0x6C, 0xF0, 0x10, 0x7C, 0x01, 0x31 }, reply.GetBytes());
            Assert.AreEqual(2, device.DroppedMessageCount);
        }

        [TestMethod]
        public async Task ExpectRepliesTo_EndsWithItsScope()
        {
            (Protocol core, ScriptedDevice device) = Create();
            using (core.ExpectRepliesTo(VPWRequest))
            {
            }

            device.Script(new byte[] { 0x6C, 0xF0, 0x40, 0x7C, 0x01 });

            Assert.IsNotNull(await core.ReceiveMessage());
            Assert.AreEqual(0, device.DroppedMessageCount);
        }

        [TestMethod]
        public async Task ExpectRepliesTo_UsesTheExchangeRuleWhenGiven()
        {
            // A CAN exchange passes its own rule: here, only positive replies to 1A.
            (Protocol core, ScriptedDevice device) = Create();
            device.Script(
                new byte[] { 0x00, 0x00, 0x07, 0xE0 },  // the interface's echo of the request
                new byte[] { 0x5A, 0xC9, 0x01 });

            Message request = new Message(new byte[] { 0x1A, 0xC9 });
            Message reply;
            using (core.ExpectRepliesTo(request, _ => received => received[0] == 0x5A))
            {
                reply = await core.ReceiveMessage();
            }

            CollectionAssert.AreEqual(new byte[] { 0x5A, 0xC9, 0x01 }, reply.GetBytes());
            Assert.AreEqual(1, device.DroppedMessageCount);
        }

        [TestMethod]
        public async Task ExpectRepliesTo_InnermostScopeIsInForce()
        {
            (Protocol core, ScriptedDevice device) = Create();
            Message toAnotherModule = new Message(new byte[] { 0x6C, 0x40, 0xF0, 0x3C, 0x01 });

            using (core.ExpectRepliesTo(VPWRequest))
            {
                using (core.ExpectRepliesTo(toAnotherModule))
                {
                    device.Script(new byte[] { 0x6C, 0xF0, 0x40, 0x7C, 0x01 });
                    Assert.IsNotNull(await core.ReceiveMessage(), "The inner exchange is with module 40.");
                }

                device.Script(new byte[] { 0x6C, 0xF0, 0x40, 0x7C, 0x01 });
                Assert.IsNull(await core.ReceiveMessage(), "Back to the outer exchange, with module 10.");
            }
        }
    }
}
