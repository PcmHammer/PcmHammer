// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PcmHacking;

namespace Tests
{
    /// <summary>
    /// The SLCAN driver with its background reader, against a port that answers like a module on
    /// the bus. The reader is the only thing reading the port, so these cover what it must do on its
    /// own: put replies together, send Flow Control, pass Flow Control to a send, and drop other
    /// modules' frames.
    /// </summary>
    [TestClass]
    public class SlcanReaderTests
    {
        private static async Task<(SlcanDevice device, ModulePort port)> Open(Func<uint, byte[], IEnumerable<string>> module)
        {
            ModulePort port = new ModulePort(module);
            SlcanDevice device = new SlcanDevice(port, new MockLogger());
            Assert.IsTrue(await device.Initialize());
            Assert.IsTrue(await device.SetProtocol(BusProtocol.Can500k));
            return (device, port);
        }

        [TestMethod]
        public async Task SingleFrameReply_IsQueued()
        {
            (SlcanDevice device, ModulePort _) = await Open((id, data) =>
                data[1] == 0x1A ? new[] { Frame(0x7E8, 0x04, 0x5A, 0xC9, 0x01, 0x02) } : None);
            using (device)
            {
                Assert.IsTrue(await device.SendMessage(new Message(new byte[] { 0x1A, 0xC9 })));

                Message reply = await device.ReceiveMessage();

                CollectionAssert.AreEqual(new byte[] { 0x5A, 0xC9, 0x01, 0x02 }, reply.GetBytes());
            }
        }

        [TestMethod]
        public async Task MultiFrameReply_GetsFlowControlAndIsPutTogether()
        {
            (SlcanDevice device, ModulePort port) = await Open((id, data) =>
            {
                if (data[0] == 0x02 && data[1] == 0x1A)
                {
                    return new[] { Frame(0x7E8, 0x10, 0x0A, 0x5A, 0xC9, 0x01, 0x02, 0x03, 0x04) };
                }

                if ((data[0] & 0xF0) == 0x30)
                {
                    return new[] { Frame(0x7E8, 0x21, 0x05, 0x06, 0x07, 0x08) };
                }

                return None;
            });
            using (device)
            {
                await device.SendMessage(new Message(new byte[] { 0x1A, 0xC9 }));

                Message reply = await device.ReceiveMessage();

                CollectionAssert.AreEqual(
                    new byte[] { 0x5A, 0xC9, 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08 },
                    reply.GetBytes());
                Assert.IsTrue(port.Sent.Any(line => line.StartsWith("t7E0830", StringComparison.Ordinal)), "The reader sends Flow Control.");
            }
        }

        [TestMethod]
        public async Task OtherModulesFrames_AreDroppedAndCounted()
        {
            (SlcanDevice device, ModulePort _) = await Open((id, data) => data[1] == 0x1A
                ? new[]
                {
                    Frame(0x5E8, 0x03, 0x41, 0x0C, 0x00),
                    Frame(0x7E9, 0x03, 0x5A, 0xC9, 0xFF),
                    Frame(0x7E8, 0x03, 0x5A, 0xC9, 0x01),
                }
                : None);
            using (device)
            {
                await device.SendMessage(new Message(new byte[] { 0x1A, 0xC9 }));

                Message reply = await device.ReceiveMessage();

                CollectionAssert.AreEqual(new byte[] { 0x5A, 0xC9, 0x01 }, reply.GetBytes());
                Assert.AreEqual(2, device.DroppedMessageCount);
            }
        }

        [TestMethod]
        public async Task MultiFrameSend_WaitsForTheModulesFlowControl()
        {
            (SlcanDevice device, ModulePort port) = await Open((id, data) =>
                (data[0] & 0xF0) == 0x10 ? new[] { Frame(0x7E8, 0x30, 0x00, 0x00) } : None);
            using (device)
            {
                byte[] payload = Enumerable.Range(0, 20).Select(i => (byte)i).ToArray();

                Assert.IsTrue(await device.SendMessage(new Message(payload)));

                string[] frames = port.Sent.Where(line => line.StartsWith("t7E0", StringComparison.Ordinal)).ToArray();
                Assert.AreEqual(3, frames.Length, "First Frame then two Consecutive Frames.");
                StringAssert.StartsWith(frames[1], "t7E0821");
                StringAssert.StartsWith(frames[2], "t7E0822");
            }
        }

        [TestMethod]
        public async Task MultiFrameSend_FailsWithoutFlowControl()
        {
            (SlcanDevice device, ModulePort port) = await Open((id, data) => None);
            using (device)
            {
                await device.SetTimeout(TimeoutScenario.Detect);

                Assert.IsFalse(await device.SendMessage(new Message(new byte[20])));
                Assert.AreEqual(1, port.Sent.Count(line => line.StartsWith("t7E0", StringComparison.Ordinal)));
            }
        }

        [TestMethod]
        public async Task Silence_IsATimeout()
        {
            (SlcanDevice device, ModulePort _) = await Open((id, data) => None);
            using (device)
            {
                await device.SetTimeout(TimeoutScenario.Detect);

                Assert.IsNull(await device.ReceiveMessage());
            }
        }

        [TestMethod]
        public async Task Monitoring_PassesEveryFrame()
        {
            (SlcanDevice device, ModulePort port) = await Open((id, data) => None);
            using (device)
            {
                Assert.IsTrue(await device.BeginMonitor(BusProtocol.Can500k));
                port.Arrive(Frame(0x5E8, 0x01, 0x02), Frame(0x7E8, 0x03, 0x04));

                (uint id, byte[] frame) first = await device.ReceiveCanFrame();
                (uint id, byte[] frame) second = await device.ReceiveCanFrame();

                Assert.AreEqual(0x5E8u, first.id);
                Assert.AreEqual(0x7E8u, second.id);
                Assert.AreEqual(0, device.DroppedMessageCount);
            }
        }

        [TestMethod]
        public async Task Silence_IsNotALostReply()
        {
            (SlcanDevice device, ModulePort _) = await Open((id, data) => None);
            using (device)
            {
                await device.SetTimeout(TimeoutScenario.Detect);

                Assert.IsNull(await device.ReceiveMessage());
                Assert.IsFalse(device.LastReceiveLost);
            }
        }

        [TestMethod]
        public async Task ReplyMissingAFrame_EndsTheReceiveOnceTheModuleStops()
        {
            (SlcanDevice device, ModulePort _) = await Open((id, data) =>
                IsLongRequest(data) ? new[] { LongFirst() }
                : IsFlowControl(data) ? new[] { LongNext(1), LongNext(3) }
                : None);
            using (device)
            {
                await device.SendMessage(new Message(new byte[] { 0x1A, 0xC9 }));
                Stopwatch elapsed = Stopwatch.StartNew();

                Message reply = await device.ReceiveMessage();

                Assert.IsNull(reply);
                Assert.IsTrue(device.LastReceiveLost);
                Assert.IsTrue(elapsed.ElapsedMilliseconds < 900, $"Ended after {elapsed.ElapsedMilliseconds} ms, not at the 1000 ms timeout.");
            }
        }

        [TestMethod]
        public async Task ReplyMissingItsLastFrame_EndsTheReceiveOnceTheModuleStops()
        {
            (SlcanDevice device, ModulePort _) = await Open((id, data) =>
                IsLongRequest(data) ? new[] { LongFirst() }
                : IsFlowControl(data) ? new[] { LongNext(1), LongNext(2) }
                : None);
            using (device)
            {
                await device.SendMessage(new Message(new byte[] { 0x1A, 0xC9 }));
                Stopwatch elapsed = Stopwatch.StartNew();

                Message reply = await device.ReceiveMessage();

                Assert.IsNull(reply);
                Assert.IsTrue(device.LastReceiveLost);
                Assert.IsTrue(elapsed.ElapsedMilliseconds < 900, $"Ended after {elapsed.ElapsedMilliseconds} ms, not at the 1000 ms timeout.");
            }
        }

        [TestMethod]
        public async Task BrokenReplyFollowedByAWholeOne_IsNotALoss()
        {
            int flowControls = 0;
            (SlcanDevice device, ModulePort _) = await Open((id, data) =>
                IsLongRequest(data) ? new[] { LongFirst() }
                : IsFlowControl(data) ? (++flowControls == 1
                    ? new[] { LongNext(1), LongNext(3), LongFirst() }
                    : new[] { LongNext(1), LongNext(2), LongNext(3) })
                : None);
            using (device)
            {
                await device.SendMessage(new Message(new byte[] { 0x1A, 0xC9 }));

                Message reply = await device.ReceiveMessage();

                CollectionAssert.AreEqual(LongReply, reply.GetBytes());

                // Nothing is left over to end the next receive early.
                await device.SetTimeout(TimeoutScenario.Detect);
                Assert.IsNull(await device.ReceiveMessage());
                Assert.IsFalse(device.LastReceiveLost);
            }
        }

        [TestMethod]
        public async Task Request_SendsTheRequestAgainAtOnceWhenAReplyIsLost()
        {
            int flowControls = 0;
            (SlcanDevice device, ModulePort port) = await Open((id, data) =>
                IsLongRequest(data) ? new[] { LongFirst() }
                : IsFlowControl(data) ? (++flowControls == 1
                    ? new[] { LongNext(1), LongNext(3) }
                    : new[] { LongNext(1), LongNext(2), LongNext(3) })
                : None);
            using (device)
            {
                Protocol protocol = new Protocol(device, new MockLogger());
                Stopwatch elapsed = Stopwatch.StartNew();

                Response<byte[]> result = await protocol.Request(
                    new Message(new byte[] { 0x1A, 0xC9 }),
                    m => Response.Create(ResponseStatus.Success, m.GetBytes()),
                    CancellationToken.None,
                    accept: _ => (m => true));

                Assert.AreEqual(ResponseStatus.Success, result.Status);
                CollectionAssert.AreEqual(LongReply, result.Value);
                Assert.AreEqual(
                    2,
                    port.Sent.Count(line => line.StartsWith("t7E0", StringComparison.Ordinal) && line.Substring(5).StartsWith("021AC9", StringComparison.Ordinal)),
                    "The request went twice.");
                Assert.IsTrue(elapsed.ElapsedMilliseconds < 1000, $"Took {elapsed.ElapsedMilliseconds} ms; waiting out the timeouts takes 5 s.");
            }
        }

        private static readonly string[] None = new string[0];

        // A 26-byte reply: a First Frame and three Consecutive Frames.
        private static readonly byte[] LongReply = Enumerable.Range(0, 26).Select(i => i == 0 ? (byte)0x5A : (byte)i).ToArray();

        private static bool IsLongRequest(byte[] data) => data[0] == 0x02 && data[1] == 0x1A;

        private static bool IsFlowControl(byte[] data) => (data[0] & 0xF0) == 0x30;

        private static string LongFirst() => Frame(0x7E8, new byte[] { 0x10, (byte)LongReply.Length }.Concat(LongReply.Take(6)).ToArray());

        private static string LongNext(int sequence) =>
            Frame(0x7E8, new[] { (byte)(0x20 | sequence) }.Concat(LongReply.Skip(6 + ((sequence - 1) * 7)).Take(7)).ToArray());

        /// <summary>
        /// An SLCAN line for a standard frame, padded to eight bytes as GM modules do.
        /// </summary>
        private static string Frame(uint id, params byte[] data)
        {
            byte[] padded = Enumerable.Repeat((byte)0xAA, 8).ToArray();
            Array.Copy(data, padded, data.Length);
            return "t" + id.ToString("X3", CultureInfo.InvariantCulture) + "8" + string.Concat(padded.Select(b => b.ToString("X2", CultureInfo.InvariantCulture))) + "\r";
        }

        /// <summary>
        /// A port with a module behind it. Each frame the tool sends is given to the module, and
        /// whatever lines it answers with arrive on the port.
        /// </summary>
        private sealed class ModulePort : IPort
        {
            private readonly Func<uint, byte[], IEnumerable<string>> module;
            private readonly Queue<byte> incoming = new Queue<byte>();

            public ModulePort(Func<uint, byte[], IEnumerable<string>> module)
            {
                this.module = module;
            }

            /// <summary>Lines the tool sent, without their terminators.</summary>
            public List<string> Sent { get; } = new List<string>();

            public void Arrive(params string[] lines)
            {
                lock (this.incoming)
                {
                    foreach (byte b in Encoding.ASCII.GetBytes(string.Concat(lines)))
                    {
                        this.incoming.Enqueue(b);
                    }
                }
            }

            Task IPort.Send(byte[] buffer)
            {
                string line = Encoding.ASCII.GetString(buffer).TrimEnd('\r');
                lock (this.Sent)
                {
                    this.Sent.Add(line);
                }

                if (line == "V")
                {
                    this.Arrive("V1013\r");
                }
                else if (line.Length >= 5 && line[0] == 't')
                {
                    uint id = uint.Parse(line.Substring(1, 3), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                    int length = line[4] - '0';
                    byte[] data = new byte[length];
                    for (int i = 0; i < length; i++)
                    {
                        data[i] = byte.Parse(line.Substring(5 + (i * 2), 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                    }

                    this.Arrive(this.module(id, data).ToArray());
                }

                return Task.CompletedTask;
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
