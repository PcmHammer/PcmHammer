// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PcmHacking;

namespace Tests
{
    /// <summary>
    /// Unlocking a VPW PCM on a bus with other modules on it. In a vehicle, every module answers the
    /// broadcast "disable normal communication" (6C FE F0 28 00) with 68 00, and those answers can
    /// arrive while the seed and key are being exchanged. The sequences below come from a P59 unlock
    /// over an OBDX Pro VX in a vehicle with thirteen modules (seed 2D68, key 2B20), which reported
    /// "Unlock response truncated" for two of the other modules' 68 00 replies.
    /// </summary>
    [TestClass]
    public class VpwUnlockTests
    {
        // P01 and P59 use key algorithm 40.
        private const int P59KeyAlgorithm = 40;

        private static readonly byte[] SeedReply = { 0x6C, 0xF0, 0x10, 0x67, 0x01, 0x2D, 0x68 };
        private static readonly byte[] UnlockedReply = { 0x6C, 0xF0, 0x10, 0x67, 0x02, 0x34 };
        private static readonly byte[] AlreadyUnlockedReply = { 0x6C, 0xF0, 0x10, 0x67, 0x01, 0x37 };
        private static readonly byte[] DelayReply = { 0x6C, 0xF0, 0x10, 0x67, 0x02, 0x37 };
        private static readonly byte[] ExpectedKeyRequest = { 0x6C, 0x10, 0xF0, 0x27, 0x02, 0x2B, 0x20 };

        private static byte[] Chatter(byte module) => new byte[] { 0x6C, 0xF0, module, 0x68, 0x00 };

        [TestMethod]
        public void ParseUnlockResponse_AnotherModulesReplyIsNotATruncatedUnlockReply()
        {
            Protocol protocol = new Protocol();

            Response<bool> result = protocol.ParseUnlockResponse(Chatter(0xA7), out string errorMessage);

            Assert.IsFalse(result.Value);
            Assert.IsFalse(protocol.IsUnlockReply(Chatter(0xA7)));
            StringAssert.Contains(errorMessage, "Not a reply to the unlock request");
            Assert.IsFalse(errorMessage.Contains("truncated"), errorMessage);
        }

        [TestMethod]
        public void ParseUnlockResponse_AShortReplyFromThePcmIsTruncated()
        {
            Protocol protocol = new Protocol();
            byte[] shortReply = { 0x6C, 0xF0, 0x10, 0x67, 0x02 };

            protocol.ParseUnlockResponse(shortReply, out string errorMessage);

            Assert.IsTrue(protocol.IsUnlockReply(shortReply));
            StringAssert.Contains(errorMessage, "truncated");
        }

        [TestMethod]
        public void ParseUnlockResponse_Accepted()
        {
            Protocol protocol = new Protocol();

            Response<bool> result = protocol.ParseUnlockResponse(UnlockedReply, out string errorMessage);

            Assert.AreEqual(ResponseStatus.Success, result.Status);
            Assert.IsTrue(result.Value);
            Assert.IsNull(errorMessage);
        }

        [TestMethod]
        public void IsUnlockReply_IncludesANegativeResponseToTheKey()
        {
            Protocol protocol = new Protocol();

            Assert.IsTrue(protocol.IsUnlockReply(new byte[] { 0x6C, 0xF0, 0x10, 0x7F, 0x27, 0x02, 0x2B, 0x20, 0x35 }));
            Assert.IsFalse(protocol.IsUnlockReply(new byte[] { 0x6C, 0xF0, 0x10, 0x7F, 0x3C, 0x0A, 0x12 }));
        }

        /// <summary>
        /// The log's sequence: other modules' 68 00 replies around the seed and around the key.
        /// The inbound filter drops them; the unlock must succeed on the first key with no warning.
        /// </summary>
        [TestMethod]
        public async Task Unlock_OtherModulesTalkingDuringSeedAndKey_Succeeds()
        {
            ScriptedPcm pcm = new ScriptedPcm
            {
                AroundSeed = new[] { Chatter(0x58), Chatter(0x9A), Chatter(0xA6), SeedReply, Chatter(0xA7), Chatter(0xA1) },
                AroundKey = new[] { Chatter(0xA0), Chatter(0x1A), Chatter(0x9A), Chatter(0xA6), UnlockedReply },
            };

            TestLogger logger = new TestLogger();
            bool unlocked = await Unlock(pcm, logger);

            Assert.IsTrue(unlocked, logger.UserMessages.ToString());
            AssertCleanSingleUnlock(pcm, logger);
            Assert.AreEqual(9, pcm.Device.DroppedMessageCount, "Every other module's reply is dropped.");
        }

        /// <summary>
        /// The PCM's own late 68 00 (its answer to the broadcast) is from the PCM, so the inbound
        /// filter keeps it. It is not a reply to the key, so it must be skipped rather than reported
        /// as a truncated unlock reply.
        /// </summary>
        [TestMethod]
        public async Task Unlock_PcmsOwnLateReplyBeforeTheKeyReply_IsSkipped()
        {
            ScriptedPcm pcm = new ScriptedPcm
            {
                AroundSeed = new[] { SeedReply },
                AroundKey = new[] { Chatter(0x10), UnlockedReply },
            };

            TestLogger logger = new TestLogger();
            bool unlocked = await Unlock(pcm, logger);

            Assert.IsTrue(unlocked, logger.UserMessages.ToString());
            AssertCleanSingleUnlock(pcm, logger);
        }

        /// <summary>
        /// Enough unrelated messages before the key reply to use up every receive attempt. Before
        /// they were skipped, the unlock loop then asked for a fresh seed; the PCM, already unlocked,
        /// answered 67 01 37, which after a key reads as a security delay, and the unlock failed.
        /// </summary>
        [TestMethod]
        public async Task Unlock_ManyUnrelatedMessagesBeforeTheKeyReply_StillSucceeds()
        {
            ScriptedPcm pcm = new ScriptedPcm
            {
                AroundSeed = new[] { SeedReply },
                AroundKey = Enumerable.Repeat(Chatter(0x10), 6).Concat(new[] { UnlockedReply }).ToArray(),
            };

            TestLogger logger = new TestLogger();
            bool unlocked = await Unlock(pcm, logger);

            Assert.IsTrue(unlocked, logger.UserMessages.ToString());
            AssertCleanSingleUnlock(pcm, logger);
        }

        /// <summary>
        /// More unrelated messages than the unlock skips: the one past the limit is reported, but on
        /// the debug log only, since it is still chatter, and the real reply after it still counts.
        /// </summary>
        [TestMethod]
        public async Task Unlock_ChatterPastTheSkipLimit_IsReportedOnTheDebugLogOnly()
        {
            ScriptedPcm pcm = new ScriptedPcm
            {
                AroundSeed = new[] { SeedReply },
                AroundKey = Enumerable.Repeat(Chatter(0x10), 21).Concat(new[] { UnlockedReply }).ToArray(),
            };

            TestLogger logger = new TestLogger();
            bool unlocked = await Unlock(pcm, logger);

            string user = logger.UserMessages.ToString();
            Assert.IsTrue(unlocked, user);
            Assert.IsFalse(user.Contains("Not a reply"), user);
            StringAssert.Contains(logger.DebugMessages.ToString(), "Not a reply to the unlock request: 6C F0 10 68 00");
            Assert.AreEqual(1, pcm.KeyRequests.Count);
        }

        /// <summary>
        /// A non-stream interface (ScanTool's STPX R:1) stops listening after the first reply it
        /// gets. If that is another message, the PCM's reply to the key is never seen. The PCM did
        /// accept the key, so a fresh seed request is answered 67 01 37 and the unlock succeeds.
        /// </summary>
        [TestMethod]
        public async Task Unlock_ReplyToTheKeyNeverSeen_RecoversWithAFreshSeed()
        {
            ScriptedPcm pcm = new ScriptedPcm
            {
                AroundSeed = new[] { SeedReply },
                AroundKey = new[] { Chatter(0x10) },
            };

            TestLogger logger = new TestLogger();
            bool unlocked = await Unlock(pcm, logger);

            string user = logger.UserMessages.ToString();
            Assert.IsTrue(unlocked, user);
            StringAssert.Contains(user, "No reply to the unlock key; retrying with a fresh seed.");
            StringAssert.Contains(user, "PCM is already unlocked.");
            Assert.AreEqual(2, pcm.SeedRequests);
            Assert.AreEqual(1, pcm.KeyRequests.Count, "The PCM was already unlocked: no second key.");
        }

        /// <summary>
        /// A reply to the key that arrives mangled (e.g. over Bluetooth). The PCM did accept the key;
        /// the fresh seed request is answered 67 01 37, which must read as unlocked, not as a delay.
        /// </summary>
        [TestMethod]
        public async Task Unlock_ReplyToTheKeyTruncated_RecoversWithAFreshSeed()
        {
            ScriptedPcm pcm = new ScriptedPcm
            {
                AroundSeed = new[] { SeedReply },
                AroundKey = new[] { new byte[] { 0x6C, 0xF0, 0x10, 0x67, 0x02 } },
            };

            TestLogger logger = new TestLogger();
            bool unlocked = await Unlock(pcm, logger);

            string user = logger.UserMessages.ToString();
            Assert.IsTrue(unlocked, user);
            StringAssert.Contains(user, "Unlock reply was incomplete; retrying with a fresh seed.");
            StringAssert.Contains(user, "PCM is already unlocked.");
            Assert.IsFalse(user.Contains("lockout"), user);
            Assert.AreEqual(1, pcm.KeyRequests.Count);
        }

        /// <summary>
        /// When the PCM really did answer the key with "time delay not expired", a later 67 01 37 is
        /// the delay, not an unlock. Slow: it waits out the forced security delay twice.
        /// </summary>
        [TestMethod]
        public async Task Unlock_KeyRejectedWithADelay_IsStillALockout()
        {
            ScriptedPcm pcm = new ScriptedPcm
            {
                AcceptsKey = false,
                AroundSeed = new[] { SeedReply },
                AroundKey = new[] { DelayReply },
            };

            TestLogger logger = new TestLogger();
            bool unlocked = await Unlock(pcm, logger);

            string user = logger.UserMessages.ToString();
            Assert.IsFalse(unlocked, user);
            Assert.IsFalse(user.Contains("PCM is already unlocked."), user);
            StringAssert.Contains(user, "PCM is still in a security time-delay lockout; unable to unlock.");
        }

        /// <summary>
        /// Every module answers the broadcast; all of the answers must be read, not just the first,
        /// so none is left queued for the next exchange.
        /// </summary>
        [TestMethod]
        public async Task SuppressChatter_ReadsEveryModulesReply()
        {
            byte[] modules = { 0xA0, 0x1A, 0x58, 0x9A, 0xA6, 0xA7, 0xA1 };
            ScriptedPcm pcm = new ScriptedPcm
            {
                AroundDisableNormalCommunication = modules.Select(Chatter).ToArray(),
            };

            TestLogger logger = new TestLogger();
            Protocol protocol = new Protocol();
            Vehicle vehicle = pcm.CreateVehicle(protocol, logger);

            await vehicle.SuppressChatter();

            Assert.IsNull(await pcm.Device.ReceiveMessage(), "No reply may be left queued.");
            int ignored = logger.DebugMessages.ToString()
                .Split(new[] { Environment.NewLine }, StringSplitOptions.RemoveEmptyEntries)
                .Count(line => line.StartsWith("Ignoring chatter: "));
            Assert.AreEqual(modules.Length, ignored);
        }

        /// <summary>
        /// The OBDX reads one packet at a time. When the inbound filter drops a packet, the read must
        /// carry on to the next one instead of returning nothing, which the caller counts as silence.
        /// </summary>
        [TestMethod]
        public async Task ObdxVpwReceive_ReadsPastFramesTheFilterDrops()
        {
            TestLogger logger = new TestLogger();
            TestPort port = new TestPort(logger);
            OBDXProDevice device = new OBDXProDevice(port, logger);

            foreach (byte module in new byte[] { 0xA7, 0xA1, 0xA0, 0x1A, 0x9A })
            {
                port.EnqueueBytes(DviNetworkFrame(Chatter(module)));
            }

            port.EnqueueBytes(DviNetworkFrame(UnlockedReply));
            port.BytesToReceive.Position = 0;

            Message keyRequest = new Message(ExpectedKeyRequest);
            Message received;
            using (device.FilterInbound(MessageFilters.RepliesFrom(keyRequest)))
            {
                received = await device.ReceiveMessage();
            }

            Assert.IsNotNull(received, "The PCM's reply is behind five dropped frames.");
            CollectionAssert.AreEqual(UnlockedReply, received.GetBytes());
            Assert.AreEqual(5, device.DroppedMessageCount);
        }

        /// <summary>
        /// The AVT also reads one packet at a time, and must read past packets the filter drops.
        /// </summary>
        [TestMethod]
        public async Task AvtVpwReceive_ReadsPastFramesTheFilterDrops()
        {
            TestLogger logger = new TestLogger();
            TestPort port = new TestPort(logger);
            AvtDevice device = new AvtDevice(port, logger);

            foreach (byte module in new byte[] { 0xA7, 0xA1, 0xA0, 0x1A, 0x9A })
            {
                port.EnqueueBytes(AvtShortPacket(Chatter(module)));
            }

            port.EnqueueBytes(AvtShortPacket(UnlockedReply));
            port.BytesToReceive.Position = 0;

            Message keyRequest = new Message(ExpectedKeyRequest);
            Message received;
            using (device.FilterInbound(MessageFilters.RepliesFrom(keyRequest)))
            {
                received = await device.ReceiveMessage();
            }

            Assert.IsNotNull(received, "The PCM's reply is behind five dropped packets.");
            CollectionAssert.AreEqual(UnlockedReply, received.GetBytes());
            Assert.AreEqual(5, device.DroppedMessageCount);
        }

        /// <summary>
        /// An AVT short VPW packet: the low nibble counts the status byte and the payload.
        /// </summary>
        private static byte[] AvtShortPacket(byte[] payload)
        {
            byte[] packet = new byte[payload.Length + 2];
            packet[0] = (byte)(payload.Length + 1);
            packet[1] = 0x00;
            Buffer.BlockCopy(payload, 0, packet, 2, payload.Length);
            return packet;
        }

        private static async Task<bool> Unlock(ScriptedPcm pcm, TestLogger logger)
        {
            Protocol protocol = new Protocol();
            Vehicle vehicle = pcm.CreateVehicle(protocol, logger);
            return await vehicle.UnlockEcu(P59KeyAlgorithm, CancellationToken.None);
        }

        private static void AssertCleanSingleUnlock(ScriptedPcm pcm, TestLogger logger)
        {
            string user = logger.UserMessages.ToString();
            Assert.IsFalse(user.Contains("truncated"), user);
            Assert.IsFalse(user.Contains("Not a reply"), user);
            Assert.IsFalse(user.Contains("retrying"), user);
            Assert.AreEqual(1, pcm.SeedRequests, "One seed request: no fresh seed after the key.");
            Assert.AreEqual(1, pcm.KeyRequests.Count, "One key.");
            CollectionAssert.AreEqual(ExpectedKeyRequest, pcm.KeyRequests[0]);
        }

        /// <summary>
        /// A DVI network frame as the OBDX delivers it: 08, length, payload, then the one's
        /// complement of the byte sum.
        /// </summary>
        private static byte[] DviNetworkFrame(byte[] payload)
        {
            byte[] frame = new byte[payload.Length + 3];
            frame[0] = 0x08;
            frame[1] = (byte)payload.Length;
            Buffer.BlockCopy(payload, 0, frame, 2, payload.Length);

            byte sum = 0;
            for (int i = 0; i < frame.Length - 1; i++)
            {
                sum += frame[i];
            }

            frame[frame.Length - 1] = (byte)~sum;
            return frame;
        }

        /// <summary>
        /// A PCM and the other modules on its bus, as seen through an interface. Each request the
        /// tool sends puts the scripted messages on the bus; the PCM answers a seed request with
        /// 67 01 37 once it has accepted a key, as a real one does.
        /// </summary>
        private class ScriptedPcm
        {
            public ScriptedPcm()
            {
                this.Device = new ScriptedVpwDevice(this);
            }

            public byte[][] AroundSeed { get; set; } = new byte[0][];
            public byte[][] AroundKey { get; set; } = new byte[0][];
            public byte[][] AroundDisableNormalCommunication { get; set; } = new byte[0][];

            /// <summary>Whether the PCM accepts the key, whatever reaches the tool.</summary>
            public bool AcceptsKey { get; set; } = true;

            public ScriptedVpwDevice Device { get; }
            public int SeedRequests { get; private set; }
            public List<byte[]> KeyRequests { get; } = new List<byte[]>();
            private bool unlocked;
            private bool delayActive;

            public Vehicle CreateVehicle(Protocol protocol, ILogger logger)
            {
                return new Vehicle(this.Device, protocol, logger, new ToolPresentNotifier(this.Device, protocol, logger), string.Empty);
            }

            public IEnumerable<byte[]> Respond(byte[] request)
            {
                if (request.Length >= 5 && request[3] == 0x27 && request[4] == 0x01)
                {
                    this.SeedRequests++;
                    return (this.unlocked || this.delayActive) ? new[] { AlreadyUnlockedReply } : this.AroundSeed;
                }

                if (request.Length >= 5 && request[3] == 0x27 && request[4] == 0x02)
                {
                    this.KeyRequests.Add(request);
                    this.unlocked = this.AcceptsKey;
                    this.delayActive = this.AroundKey.Any(reply => reply.SequenceEqual(DelayReply));
                    return this.AroundKey;
                }

                if (request.Length >= 5 && request[3] == 0x28)
                {
                    return this.AroundDisableNormalCommunication;
                }

                return Enumerable.Empty<byte[]>();
            }
        }

        /// <summary>
        /// Delivers the bus one message per read, as an interface does, and reads past messages the
        /// inbound filter drops.
        /// </summary>
        private class ScriptedVpwDevice : Device
        {
            private readonly ScriptedPcm pcm;
            private readonly Queue<byte[]> bus = new Queue<byte[]>();

            public ScriptedVpwDevice(ScriptedPcm pcm) : base(new TestLogger())
            {
                this.pcm = pcm;
            }

            public override Task<bool> Initialize() => Task.FromResult(true);

            public override Task<TimeoutScenario> SetTimeout(TimeoutScenario scenario) => Task.FromResult(scenario);

            public override Task<byte?> ReadBroadcastState(byte command) => Task.FromResult<byte?>(null);

            public override string GetDeviceType() => "Scripted VPW";

            public override Task<bool> CheckDeviceConnection() => Task.FromResult(true);

            public override Task<bool> SendMessage(Message message)
            {
                foreach (byte[] reply in this.pcm.Respond(message.GetBytes()))
                {
                    this.bus.Enqueue(reply);
                }

                return Task.FromResult(true);
            }

            public override void ClearMessageBuffer()
            {
                this.bus.Clear();
            }

            protected override Task<bool> SetVPWSpeedInternal(VPWSpeed newSpeed) => Task.FromResult(true);

            protected override void Dispose(bool disposing)
            {
            }

            protected override Task Receive()
            {
                while (this.bus.Count > 0)
                {
                    if (this.Enqueue(new Message(this.bus.Dequeue())))
                    {
                        break;
                    }
                }

                return Task.CompletedTask;
            }
        }
    }
}
