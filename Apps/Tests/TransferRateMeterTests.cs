// SPDX-License-Identifier: GPL-3.0-only
using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PcmHacking;

namespace Tests
{
    [TestClass]
    public class TransferRateMeterTests
    {
        private TimeSpan now;

        private TransferRateMeter CreateMeter()
        {
            this.now = TimeSpan.Zero;
            return new TransferRateMeter(() => this.now);
        }

        [TestMethod]
        public void NoSpeedBeforeTheFirstBlock()
        {
            TransferRateMeter meter = this.CreateMeter();

            Assert.IsNull(meter.Kbps);
            Assert.IsNull(meter.EstimateRemaining(4096));
            Assert.AreEqual("T-", meter.FormatRemaining(4096));
        }

        [TestMethod]
        public void FirstBlockIsMeasuredFromTheStart()
        {
            TransferRateMeter meter = this.CreateMeter();

            this.now = TimeSpan.FromSeconds(2);
            meter.Record(1000);

            Assert.AreEqual(500, meter.BytesPerSecond, 0.001);
            Assert.AreEqual(4.0, meter.Kbps!.Value, 0.001);
        }

        /// <summary>
        /// VPW 1x with 4 KiB blocks, about 4.5 s each. Whether two or three blocks fall inside the
        /// window, a steady link must read the same speed every time: no bounce.
        /// </summary>
        [TestMethod]
        public void SteadyLinkReadsTheSameWhateverTheBlockCount()
        {
            TransferRateMeter meter = this.CreateMeter();
            double expectedKbps = 4096 * 8.0 / 4.5 / 1000.0;

            for (int block = 1; block <= 40; block++)
            {
                this.now = TimeSpan.FromSeconds(4.5 * block);
                meter.Record(4096L * block);
                Assert.AreEqual(expectedKbps, meter.Kbps!.Value, 0.0001, "block " + block);
            }
        }

        [TestMethod]
        public void SteadyLinkWithUnevenBlockSizesReadsTheSame()
        {
            TransferRateMeter meter = this.CreateMeter();
            long total = 0;
            double seconds = 0;
            int[] sizes = { 4096, 1024, 2048, 4096, 512, 4096, 3000, 4096, 100, 4096 };

            foreach (int size in sizes)
            {
                total += size;
                seconds += size / 1000.0;   // 1000 bytes per second
                this.now = TimeSpan.FromSeconds(seconds);
                meter.Record(total);
                Assert.AreEqual(1000, meter.BytesPerSecond, 0.001);
            }
        }

        /// <summary>
        /// A slow block (a retry) pulls the speed down until it is a full window behind, then the
        /// reading returns to the steady figure.
        /// </summary>
        [TestMethod]
        public void SlowBlockShowsForAboutOneWindowThenClears()
        {
            TransferRateMeter meter = this.CreateMeter();
            long total = 0;
            double seconds = 0;

            for (int block = 0; block < 10; block++)
            {
                total += 4096;
                seconds += 4.5;
                this.now = TimeSpan.FromSeconds(seconds);
                meter.Record(total);
            }

            double steady = meter.BytesPerSecond;

            // One block takes 2 s longer, as a retry would.
            total += 4096;
            seconds += 6.5;
            this.now = TimeSpan.FromSeconds(seconds);
            meter.Record(total);

            // Measured from the newest record at least 10 s old: two blocks in 11 s instead of 9 s.
            Assert.AreEqual(8192 / 11.0, meter.BytesPerSecond, 0.001);
            Assert.IsTrue(meter.BytesPerSecond < steady);

            // Once the slow block is a full window behind, the speed is back to steady.
            for (int block = 0; block < 4; block++)
            {
                total += 4096;
                seconds += 4.5;
                this.now = TimeSpan.FromSeconds(seconds);
                meter.Record(total);
            }

            Assert.AreEqual(steady, meter.BytesPerSecond, 0.001);
        }

        [TestMethod]
        public void FollowsAChangeInSpeedWithinAWindow()
        {
            TransferRateMeter meter = this.CreateMeter();
            long total = 0;
            double seconds = 0;

            // A minute at 1000 bytes per second, in one-second blocks.
            for (int block = 0; block < 60; block++)
            {
                total += 1000;
                seconds += 1;
                this.now = TimeSpan.FromSeconds(seconds);
                meter.Record(total);
            }

            // Then the link doubles. An average since the start would still read about 1100 after 11 s.
            for (int block = 0; block < 11; block++)
            {
                total += 2000;
                seconds += 1;
                this.now = TimeSpan.FromSeconds(seconds);
                meter.Record(total);
            }

            Assert.AreEqual(2000, meter.BytesPerSecond, 0.001);
        }

        [TestMethod]
        public void PauseBetweenBlocksCountsAgainstTheSpeed()
        {
            TransferRateMeter meter = this.CreateMeter();

            this.now = TimeSpan.FromSeconds(1);
            meter.Record(1000);

            // A 3 s erase before the next block.
            this.now = TimeSpan.FromSeconds(5);
            meter.Record(2000);

            Assert.AreEqual(400, meter.BytesPerSecond, 0.001);
        }

        [TestMethod]
        public void EstimatesTimeRemainingFromTheCurrentSpeed()
        {
            TransferRateMeter meter = this.CreateMeter();

            this.now = TimeSpan.FromSeconds(10);
            meter.Record(10000);

            Assert.AreEqual(TimeSpan.FromSeconds(192), meter.EstimateRemaining(192000));
            Assert.AreEqual("T-03:12", meter.FormatRemaining(192000));
        }
    }
}
