// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PcmHacking;

namespace Tests
{
    /// <summary>
    /// Serial detection gives up on a port whose calls never return, instead of waiting with it.
    /// </summary>
    /// <remarks>
    /// Found on the bench: the CLI's detect on a USB serial port whose device answered none of the
    /// probes never finished.
    /// </remarks>
    [TestClass]
    public class SerialDetectTimeLimitTests
    {
        [TestMethod]
        public async Task DetectGivesUpOnAPortThatNeverReturns()
        {
            TestLogger logger = new TestLogger();
            using (HangingPort port = new HangingPort())
            {
                Stopwatch elapsed = Stopwatch.StartNew();
                Device? device = await SerialDeviceDetector.Detect(port, "COM99", logger, TimeSpan.FromMilliseconds(300));

                Assert.IsNull(device);
                Assert.IsTrue(elapsed.ElapsedMilliseconds < 5000, $"took {elapsed.ElapsedMilliseconds} ms");
                Assert.IsTrue(port.Called, "the probe reached the port");
                StringAssert.Contains(logger.UserMessages.ToString(), "COM99 did not finish answering");
            }
        }

        [TestMethod]
        public async Task DetectWithinTheLimitStillReturnsTheDevice()
        {
            TestLogger logger = new TestLogger();
            using (MockPort port = new MockPort(logger))
            {
                Device? device = await SerialDeviceDetector.Detect(port, MockPort.PortName, logger, TimeSpan.FromSeconds(30));

                Assert.IsInstanceOfType(device, typeof(MockDevice));
                Assert.AreEqual(string.Empty, logger.UserMessages.ToString());
            }
        }

        /// <summary>
        /// A port whose every call blocks until the test ends, as a stalled serial driver call does.
        /// </summary>
        private sealed class HangingPort : IPort
        {
            private readonly ManualResetEventSlim released = new ManualResetEventSlim(false);

            public bool Called { get; private set; }

            public Task OpenAsync(PortConfiguration configuration) => Task.CompletedTask;

            public Task Send(byte[] buffer) => this.Hang();

            public Task ChangeBaudRate(int baudRate) => this.Hang();

            public Task<int> Receive(byte[] buffer, int offset, int count)
            {
                this.Hang();
                return Task.FromResult(0);
            }

            public Task DiscardBuffers() => this.Hang();

            public Task<int> GetReceiveQueueSize()
            {
                this.Hang();
                return Task.FromResult(0);
            }

            public void SetTimeout(int milliseconds)
            {
            }

            // Lets the abandoned probe's thread go when the test ends.
            public void Dispose() => this.released.Set();

            private Task Hang()
            {
                this.Called = true;
                this.released.Wait();
                return Task.CompletedTask;
            }
        }
    }
}
