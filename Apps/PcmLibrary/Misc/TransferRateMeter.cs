// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace PcmHacking
{
    /// <summary>
    /// The transfer speed and time remaining shown during a read or write, worked out the same way for
    /// every protocol.
    /// </summary>
    /// <remarks>
    /// The caller records the running byte total each time a block completes. The speed is measured
    /// from the most recent record that is at least <see cref="Window"/> old up to the newest one, on
    /// wall-clock time, so everything between blocks counts: requests, acknowledgements, retries,
    /// keep-alives and erase pauses. Measuring between block completions, not counting the bytes that
    /// happen to fall inside a fixed time slot, means the reading does not jump as a block enters or
    /// leaves the window; a steady link reads the same whatever the block size. Only recent blocks
    /// count, so the figure follows a change in speed instead of being diluted by the whole transfer.
    /// </remarks>
    public sealed class TransferRateMeter
    {
        /// <summary>How far back the speed is measured: steady at VPW 1x, still quick to show a change.</summary>
        public static readonly TimeSpan Window = TimeSpan.FromSeconds(10);

        private readonly Func<TimeSpan> clock;

        // The oldest record the speed is measured from, and the records after it, oldest first.
        private Sample anchor;
        private readonly Queue<Sample> samples = new Queue<Sample>();

        private double bytesPerSecond;

        /// <summary>Starts measuring now, from zero bytes.</summary>
        public TransferRateMeter()
            : this(CreateStopwatchClock())
        {
        }

        /// <summary>Starts measuring at the clock's current time, from zero bytes. For tests.</summary>
        public TransferRateMeter(Func<TimeSpan> clock)
        {
            this.clock = clock;
            this.anchor = new Sample(clock(), 0);
        }

        /// <summary>Bytes per second over the window; zero until a block has completed.</summary>
        public double BytesPerSecond => this.bytesPerSecond;

        /// <summary>Kilobits per second over the window, or null until a block has completed.</summary>
        public double? Kbps => this.bytesPerSecond > 0 ? this.bytesPerSecond * 8.0 / 1000.0 : (double?)null;

        /// <summary>Record the total bytes transferred so far, when a block completes.</summary>
        public void Record(long totalBytes)
        {
            TimeSpan now = this.clock();
            this.samples.Enqueue(new Sample(now, totalBytes));

            // Move the anchor up to the newest record that is still at least a window old, so the
            // measurement always spans a full window (or the whole transfer, early on).
            while (this.samples.Count > 1 && now - this.samples.Peek().Time >= Window)
            {
                this.anchor = this.samples.Dequeue();
            }

            double seconds = (now - this.anchor.Time).TotalSeconds;
            this.bytesPerSecond = seconds > 0 ? (totalBytes - this.anchor.Bytes) / seconds : 0;
        }

        /// <summary>Time to move the remaining bytes at the current speed, or null before there is one.</summary>
        public TimeSpan? EstimateRemaining(long bytesRemaining)
        {
            if (this.bytesPerSecond <= 0)
            {
                return null;
            }

            return TimeSpan.FromSeconds(Math.Max(0, bytesRemaining) / this.bytesPerSecond);
        }

        /// <summary>The time remaining as the status bar shows it, for example "T-03:12"; "T-" before there is a speed.</summary>
        public string FormatRemaining(long bytesRemaining)
        {
            TimeSpan? remaining = this.EstimateRemaining(bytesRemaining);
            return "T-" + (remaining.HasValue ? remaining.Value.ToString("mm\\:ss") : string.Empty);
        }

        private static Func<TimeSpan> CreateStopwatchClock()
        {
            Stopwatch stopwatch = Stopwatch.StartNew();
            return () => stopwatch.Elapsed;
        }

        private readonly struct Sample
        {
            public Sample(TimeSpan time, long bytes)
            {
                this.Time = time;
                this.Bytes = bytes;
            }

            public TimeSpan Time { get; }

            public long Bytes { get; }
        }
    }
}
