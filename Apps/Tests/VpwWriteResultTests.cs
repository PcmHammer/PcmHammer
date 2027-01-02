// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PcmHacking;

namespace Tests
{
    /// <summary>
    /// What WriteManager.Write returns after a VPW write. Callers turn it into an exit code, a
    /// "Completed" or "Failed" status, and the setting that hides the warnings before later writes, so
    /// a failed write must not come back as true.
    /// </summary>
    /// <remarks>
    /// The PCM is a stand-in for a P59 with AMD flash: it keeps an image in memory and answers the
    /// boot loader and kernel requests a write makes. The reply layouts are copied from a bench log.
    /// It has no timing, and a silent PCM times out at once, so this tests the result, not the bus.
    /// </remarks>
    [TestClass]
    public class VpwWriteResultTests
    {
        private const string ImageName = "P59_1024KiB_12592433.bin";

        // An unused word in the last sector (0F0000-0FFFFF), so that sector alone differs from the file.
        private const int UnusedAddress = 0xFFE00;

        private string kernelDirectory = string.Empty;

        [TestInitialize]
        public void CreateKernelFile()
        {
            // The upload needs a file to send. The stand-in does not run it, so the contents don't matter.
            this.kernelDirectory = Path.Combine(Path.GetTempPath(), "PcmHammerTests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(this.kernelDirectory);
            File.WriteAllBytes(Path.Combine(this.kernelDirectory, "Kernel-P01.bin"), new byte[16]);
        }

        [TestCleanup]
        public void DeleteKernelFile() => Directory.Delete(this.kernelDirectory, recursive: true);

        [TestMethod]
        public async Task WriteThatCompletes_ReturnsTrue()
        {
            byte[] image = LoadImage();
            (bool result, FakeP59 pcm, string log) = await this.Write(image, dieOnLastBlock: false);

            Assert.IsTrue(result, log);
            StringAssert.Contains(log, "Flash successful!");
            CollectionAssert.AreEqual(image, pcm.Flash);
        }

        /// <summary>
        /// The kernel stops answering at the last block, as seen on the bench. The writer gives up after
        /// its retries, and that has to reach the caller.
        /// </summary>
        [TestMethod]
        public async Task WriteThatStopsPartWay_ReturnsFalse()
        {
            (bool result, FakeP59 pcm, string log) = await this.Write(LoadImage(), dieOnLastBlock: true);

            // Prove the write got as far as the last block, so this can't pass because of an early abort.
            Assert.IsTrue(pcm.Died, log);
            Assert.IsFalse(log.Contains("Flash successful!"), log);
            Assert.IsFalse(result, "A failed write was reported as successful.");
        }

        private async Task<(bool, FakeP59, string)> Write(byte[] image, bool dieOnLastBlock)
        {
            byte[] flash = (byte[])image.Clone();
            flash[UnusedAddress] ^= 0xFF;

            TestLogger logger = new TestLogger();
            FakeP59 pcm = new FakeP59(flash, dieOnLastBlock);
            Vehicle vehicle = new Vehicle(new Protocol(pcm, logger), logger, this.kernelDirectory);

            // Forcing the type skips detection, which is not what these tests are about.
            WriteManager manager = new WriteManager(
                logger,
                vehicle,
                WriteType.Full,
                (message, title) => Task.CompletedTask,
                (message, title) => Task.FromResult(true),
                CancellationToken.None);
            bool result = await manager.Write(image, PcmType.P59);
            return (result, pcm, logger.UserMessages.ToString());
        }

        private static byte[] LoadImage()
        {
            for (DirectoryInfo? d = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory); d != null; d = d.Parent)
            {
                string candidate = Path.Combine(d.FullName, "TestData", ImageName);
                if (File.Exists(candidate))
                {
                    return File.ReadAllBytes(candidate);
                }
            }

            throw new FileNotFoundException("TestData\\" + ImageName + " was not found.");
        }

        /// <summary>A P59 that answers each request as it is sent. Requests it has no answer for get silence.</summary>
        private sealed class FakeP59 : ScriptedDevice
        {
            private const int RamStart = 0xFF0000; // the kernel is uploaded above this address
            private readonly bool dieOnLastBlock;

            public FakeP59(byte[] flash, bool dieOnLastBlock) : base(new MockLogger())
            {
                this.Flash = flash;
                this.dieOnLastBlock = dieOnLastBlock;

                // Long frames, so a sector takes few blocks. The writer pauses 50 ms before each one.
                this.SendLongFramesSlowly();
            }

            public byte[] Flash { get; }

            /// <summary>True once the kernel has stopped. Nothing is answered after that.</summary>
            public bool Died { get; private set; }

            protected internal override Task<bool> SendMessage(Message message)
            {
                byte[]? reply = this.Died ? null : this.Answer(message.GetBytes());
                if (reply != null)
                {
                    this.Script(reply);
                }

                return base.SendMessage(message);
            }

            // Requests are priority, to, from, mode, data. Addresses and sizes are 3 bytes, high byte first.
            private byte[]? Answer(byte[] request)
            {
                if (request.Length < 5 || request[1] != 0x10)
                {
                    return null;
                }

                switch (request[3])
                {
                    case 0x27: // security access: 1 asks for the seed, 2 sends the key (any key is accepted)
                        return request[4] == 1 ? Reply(0x67, 0x01, 0x56, 0x8A) : Reply(0x67, 0x02, 0x34);

                    case 0x34: // permission to upload
                        return Reply(0x74, 0x00, 0x44);

                    case 0x36: // kernel upload, or a block to write to flash
                        return this.AcceptBlock(request);

                    case 0x3D:
                        return this.AnswerKernelQuery(request);

                    default:
                        return null;
                }
            }

            // After the mode: command, size (2 bytes), address, data, checksum (2 bytes).
            private byte[]? AcceptBlock(byte[] request)
            {
                int size = (request[5] << 8) | request[6];
                int address = ReadAddress(request, 7);
                if (address >= RamStart)
                {
                    return new byte[] { 0x6D, 0xF0, 0x10, 0x76, 0x00, 0x73 };
                }

                // As on the bench, the last block is written in full before the kernel stops.
                Array.Copy(request, 10, this.Flash, address, size);
                if (this.dieOnLastBlock && address + size == this.Flash.Length)
                {
                    this.Died = true;
                    return null;
                }

                return Reply(0x76, 0x00, 0x00);
            }

            private byte[]? AnswerKernelQuery(byte[] request)
            {
                switch (request[4])
                {
                    case 0x00: // kernel version
                        return Reply(0x7D, 0x00, 0x6B, 0x38, 0x21, 0xC5, 0x01);

                    case 0x01: // flash chip: AMD AM29F800BB
                        return Reply(0x7D, 0x01, 0x00, 0x01, 0x22, 0x58);

                    case 0x02: // CRC: size, then address. Both are repeated in the reply.
                        uint crc = new Crc().GetCrc(
                            this.Flash, (uint)ReadAddress(request, 8), (uint)ReadAddress(request, 5));
                        return Reply(
                            0x7D, 0x02, request[5], request[6], request[7], request[8], request[9], request[10],
                            (byte)(crc >> 24), (byte)(crc >> 16), (byte)(crc >> 8), (byte)crc);

                    case 0x05: // erase. Only the 64 KiB sectors are needed here.
                        int address = ReadAddress(request, 5);
                        for (int i = 0; i < 0x10000; i++)
                        {
                            this.Flash[address + i] = 0xFF;
                        }

                        return Reply(0x7D, 0x05, 0x00, 0x00);

                    default:
                        return null;
                }
            }

            private static int ReadAddress(byte[] bytes, int index)
                => (bytes[index] << 16) | (bytes[index + 1] << 8) | bytes[index + 2];

            private static byte[] Reply(params byte[] data)
            {
                byte[] reply = new byte[data.Length + 3];
                reply[0] = 0x6C;
                reply[1] = 0xF0; // to the tool
                reply[2] = 0x10; // from the PCM
                data.CopyTo(reply, 3);
                return reply;
            }
        }
    }
}
