// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PcmHacking;

namespace Tests
{
    /// <summary>
    /// The AVT driver with its background reader, against a port that answers like an AVT 852 with
    /// a module behind it. The reader is the only thing reading the port once the device is set up,
    /// so these cover what it must do on its own: split the stream into packets, queue bus traffic,
    /// keep the device's own replies apart for the driver's commands, and run ISO-TP on CAN.
    /// </summary>
    [TestClass]
    public class AvtReaderTests
    {
        private static readonly byte[] PcmRequest = { 0x6C, 0x10, 0xF0, 0x3C, 0x01 };
        private static readonly byte[] PcmReply = { 0x6C, 0xF0, 0x10, 0x7C, 0x01, 0x00, 0x31, 0x47 };

        private static async Task<(AvtDevice device, AvtPort port)> Open(
            Func<byte[], IEnumerable<byte[]>>? vpwModule = null,
            Func<uint, byte[], IEnumerable<(uint id, byte[] data)>>? canModule = null)
        {
            AvtPort port = new AvtPort(
                vpwModule ?? (frame => NoFrames),
                canModule ?? ((id, data) => NoCanFrames));
            AvtDevice device = new AvtDevice(port, new MockLogger());
            Assert.IsTrue(await device.Initialize());
            return (device, port);
        }

        private static async Task<(AvtDevice device, AvtPort port)> OpenCan(
            Func<uint, byte[], IEnumerable<(uint id, byte[] data)>> canModule)
        {
            (AvtDevice device, AvtPort port) = await Open(canModule: canModule);
            Assert.IsTrue(await device.SetProtocol(BusProtocol.Can500k));
            return (device, port);
        }

        [TestMethod]
        public async Task VPW_ReplyIsQueuedWithoutItsStatusByte()
        {
            (AvtDevice device, AvtPort _) = await Open(vpwModule: frame =>
                frame.SequenceEqual(PcmRequest) ? new[] { PcmReply } : NoFrames);
            using (device)
            {
                Assert.IsTrue(await device.SendMessage(new Message(PcmRequest)));

                Message reply = await device.ReceiveMessage();

                CollectionAssert.AreEqual(PcmReply, reply.GetBytes());
            }
        }

        [TestMethod]
        public async Task VPW_LongPacketArrivingInPieces_IsPutTogether()
        {
            (AvtDevice device, AvtPort port) = await Open();
            using (device)
            {
                byte[] frame = Enumerable.Range(0, 300).Select(i => (byte)i).ToArray();
                byte[] packet = AvtPort.VpwPacket(frame);
                Assert.AreEqual(0x12, packet[0], "A frame this long uses the two-byte length.");

                port.Arrive(packet.Take(100).ToArray());
                await Task.Delay(100);
                port.Arrive(packet.Skip(100).ToArray());

                Message received = await device.ReceiveMessage();

                CollectionAssert.AreEqual(frame, received.GetBytes());
            }
        }

        [TestMethod]
        public async Task SetBusFilters_TakesItsConfirmation_AndBusTrafficStaysQueued()
        {
            (AvtDevice device, AvtPort port) = await Open();
            using (device)
            {
                port.Arrive(AvtPort.VpwPacket(PcmReply));

                Assert.IsTrue(await device.SetBusFilters(BusFilters.All));

                Message received = await device.ReceiveMessage();
                CollectionAssert.AreEqual(PcmReply, received.GetBytes());
            }
        }

        [TestMethod]
        public async Task CAN_MultiFrameReply_GetsFlowControlAndIsPutTogether()
        {
            (AvtDevice device, AvtPort port) = await OpenCan((id, data) =>
            {
                if (data[0] == 0x02 && data[1] == 0x1A)
                {
                    return new[] { (0x7E8u, new byte[] { 0x10, 0x0A, 0x5A, 0xC9, 0x01, 0x02, 0x03, 0x04 }) };
                }

                if ((data[0] & 0xF0) == 0x30)
                {
                    return new[] { (0x7E8u, new byte[] { 0x21, 0x05, 0x06, 0x07, 0x08 }) };
                }

                return NoCanFrames;
            });
            using (device)
            {
                Assert.IsTrue(await device.SendMessage(new Message(new byte[] { 0x1A, 0xC9 })));

                Message reply = await device.ReceiveMessage();

                CollectionAssert.AreEqual(
                    new byte[] { 0x5A, 0xC9, 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08 },
                    reply.GetBytes());
                Assert.IsTrue(
                    port.SentCanFrames().Any(sent => sent.id == 0x7E0 && (sent.data[0] & 0xF0) == 0x30),
                    "The reader sends Flow Control.");
            }
        }

        [TestMethod]
        public async Task CAN_OtherModulesFrames_AreDroppedAndCounted()
        {
            (AvtDevice device, AvtPort _) = await OpenCan((id, data) => data[1] == 0x1A
                ? new[]
                {
                    (0x5E8u, new byte[] { 0x03, 0x41, 0x0C, 0x00 }),
                    (0x7E9u, new byte[] { 0x03, 0x5A, 0xC9, 0xFF }),
                    (0x7E8u, new byte[] { 0x03, 0x5A, 0xC9, 0x01 }),
                }
                : NoCanFrames);
            using (device)
            {
                await device.SendMessage(new Message(new byte[] { 0x1A, 0xC9 }));

                Message reply = await device.ReceiveMessage();

                CollectionAssert.AreEqual(new byte[] { 0x5A, 0xC9, 0x01 }, reply.GetBytes());
                Assert.AreEqual(2, device.DroppedMessageCount);
            }
        }

        [TestMethod]
        public async Task CAN_Monitoring_PassesEveryFrame()
        {
            (AvtDevice device, AvtPort port) = await OpenCan((id, data) => NoCanFrames);
            using (device)
            {
                Assert.IsTrue(await device.BeginMonitor(BusProtocol.Can500k));
                port.Arrive(AvtPort.CanPacket(0x5E8, 0x01, 0x02));
                port.Arrive(AvtPort.CanPacket(0x7E8, 0x03, 0x04));

                (uint id, byte[] frame) first = await device.ReceiveCanFrame();
                (uint id, byte[] frame) second = await device.ReceiveCanFrame();

                Assert.AreEqual(0x5E8u, first.id);
                Assert.AreEqual(0x7E8u, second.id);
                Assert.AreEqual(0, device.DroppedMessageCount);
            }
        }

        private static readonly byte[][] NoFrames = new byte[0][];
        private static readonly (uint id, byte[] data)[] NoCanFrames = new (uint id, byte[] data)[0];

        /// <summary>
        /// A port with an AVT 852 behind it, and a module behind that. It answers the interface
        /// commands the driver sends while setting up, and gives each bus packet to the module, whose
        /// frames arrive as the AVT would deliver them.
        /// </summary>
        private sealed class AvtPort : IPort
        {
            private readonly Func<byte[], IEnumerable<byte[]>> vpwModule;
            private readonly Func<uint, byte[], IEnumerable<(uint id, byte[] data)>> canModule;
            private readonly Queue<byte> incoming = new Queue<byte>();
            private readonly List<byte> input = new List<byte>();
            private readonly List<byte[]> sentBusPackets = new List<byte[]>();
            private bool can;

            public AvtPort(
                Func<byte[], IEnumerable<byte[]>> vpwModule,
                Func<uint, byte[], IEnumerable<(uint id, byte[] data)>> canModule)
            {
                this.vpwModule = vpwModule;
                this.canModule = canModule;
            }

            /// <summary>The CAN frames the tool sent, as id and data.</summary>
            public List<(uint id, byte[] data)> SentCanFrames()
            {
                lock (this.input)
                {
                    return this.sentBusPackets
                        .Where(packet => packet.Length >= 3)
                        .Select(packet => ((uint)((packet[1] << 8) | packet[2]), packet.Skip(3).ToArray()))
                        .ToList();
                }
            }

            /// <summary>A VPW frame as the AVT delivers it: a length, a zero status byte, the frame.</summary>
            public static byte[] VpwPacket(byte[] frame)
            {
                int length = frame.Length + 1;
                byte[] header = length <= 0x0F ? new[] { (byte)length }
                    : length <= 0xFF ? new byte[] { 0x11, (byte)length }
                    : new byte[] { 0x12, (byte)(length >> 8), (byte)length };
                return header.Concat(new byte[] { 0x00 }).Concat(frame).ToArray();
            }

            /// <summary>
            /// A CAN frame as the AVT delivers it: a length, flags and channel, the id, and the data
            /// padded to eight bytes as GM modules do.
            /// </summary>
            public static byte[] CanPacket(uint id, params byte[] data)
            {
                byte[] padded = Enumerable.Repeat((byte)0xAA, 8).ToArray();
                Array.Copy(data, padded, data.Length);
                byte[] payload = new byte[] { 0x00, (byte)(id >> 8), (byte)id }.Concat(padded).ToArray();
                return new[] { (byte)payload.Length }.Concat(payload).ToArray();
            }

            public void Arrive(byte[] bytes)
            {
                lock (this.incoming)
                {
                    foreach (byte b in bytes)
                    {
                        this.incoming.Enqueue(b);
                    }
                }
            }

            Task IPort.Send(byte[] buffer)
            {
                // The driver sends a packet's length and its body in separate writes.
                lock (this.input)
                {
                    this.input.AddRange(buffer);
                    while (this.TryTakePacket(out byte header, out byte[] body))
                    {
                        this.Handle(header, body);
                    }
                }

                return Task.CompletedTask;
            }

            private bool TryTakePacket(out byte header, out byte[] body)
            {
                header = 0;
                body = Array.Empty<byte>();
                if (this.input.Count == 0)
                {
                    return false;
                }

                header = this.input[0];
                int headerLength;
                int length;
                if (header == 0x11)
                {
                    if (this.input.Count < 2) return false;
                    headerLength = 2;
                    length = this.input[1];
                }
                else if (header == 0x12)
                {
                    if (this.input.Count < 3) return false;
                    headerLength = 3;
                    length = (this.input[1] << 8) | this.input[2];
                }
                else
                {
                    headerLength = 1;
                    length = header & 0x0F;
                }

                if (this.input.Count < headerLength + length)
                {
                    return false;
                }

                body = this.input.Skip(headerLength).Take(length).ToArray();
                this.input.RemoveRange(0, headerLength + length);
                return true;
            }

            private void Handle(byte header, byte[] body)
            {
                int type = header >> 4;
                if (header == 0x11 || header == 0x12 || type == 0)
                {
                    this.sentBusPackets.Add(body);
                    if (this.can)
                    {
                        uint id = (uint)(((body[1] << 8) | body[2]) & 0x7FF);
                        foreach ((uint replyId, byte[] data) in this.canModule(id, body.Skip(3).ToArray()))
                        {
                            this.Arrive(CanPacket(replyId, data));
                        }
                    }
                    else
                    {
                        foreach (byte[] frame in this.vpwModule(body))
                        {
                            this.Arrive(VpwPacket(frame));
                        }
                    }

                    return;
                }

                byte[] command = new[] { header }.Concat(body).ToArray();
                if (command.SequenceEqual(new byte[] { 0xF1, 0xA5 }))
                {
                    // Reset: the 852 identifies itself, then reports its firmware unasked.
                    this.can = false;
                    this.Arrive(new byte[] { 0x91, 0x27 });
                    this.Arrive(new byte[] { 0x92, 0x04, 0x15 });
                }
                else if (command.SequenceEqual(new byte[] { 0xE1, 0x33 }))
                {
                    this.can = false;
                    this.Arrive(new byte[] { 0x91, 0x07 });
                }
                else if (command.SequenceEqual(new byte[] { 0xE1, 0x99 }))
                {
                    this.can = true;
                    this.Arrive(new byte[] { 0x91, 0x99 });
                }
                else if (type == 0x5)
                {
                    this.Arrive(new[] { (byte)(0x60 | body.Length) }.Concat(body).ToArray());
                }
                else if (type == 0x7)
                {
                    // CAN configuration: an 8x acknowledgement, which the driver drains unparsed.
                    this.Arrive(new[] { (byte)(0x80 | body.Length) }.Concat(body).ToArray());
                }
                else if (type == 0xC)
                {
                    this.Arrive(command);
                }
            }

            Task<int> IPort.Receive(byte[] buffer, int offset, int count)
            {
                lock (this.incoming)
                {
                    int read = 0;
                    while (read < count && this.incoming.Count > 0)
                    {
                        buffer[offset + read] = this.incoming.Dequeue();
                        read++;
                    }

                    return Task.FromResult(read);
                }
            }

            Task<int> IPort.GetReceiveQueueSize()
            {
                lock (this.incoming)
                {
                    return Task.FromResult(this.incoming.Count);
                }
            }

            Task IPort.OpenAsync(PortConfiguration configuration) => Task.CompletedTask;

            Task IPort.ChangeBaudRate(int baudRate) => Task.CompletedTask;

            Task IPort.DiscardBuffers()
            {
                lock (this.incoming)
                {
                    this.incoming.Clear();
                }

                return Task.CompletedTask;
            }

            void IPort.SetTimeout(int milliseconds)
            {
            }

            public void Dispose()
            {
            }
        }
    }
}
