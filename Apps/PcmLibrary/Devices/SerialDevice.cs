// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace PcmHacking
{
    /// <summary>
    /// Base class for serial-port devices.
    /// </summary>
    public abstract class SerialDevice : Device
    {
        /// <summary>
        /// The serial port this device will use.
        /// </summary>
        protected IPort Port { get; private set; }

        /// <summary>
        /// Constructor.
        /// </summary>
        public SerialDevice(IPort port, ILogger logger) : base(logger)
        {
            this.Port = port;
        }

        /// <summary>
        /// Wait up to about <paramref name="waitMilliseconds"/> for bytes to arrive. Returns how many
        /// are waiting, or 0 when none came.
        /// </summary>
        /// <remarks>
        /// Asks the port how many bytes it holds rather than blocking in a read: a read that times
        /// out keeps running on some ports and takes the next bytes with it, which a reader that
        /// waits all the time would trip over constantly. Checking the count behaves the same on
        /// every port.
        /// </remarks>
        protected async Task<int> WaitForBytes(int waitMilliseconds, CancellationToken cancellationToken)
        {
            Stopwatch waited = Stopwatch.StartNew();
            while (!cancellationToken.IsCancellationRequested)
            {
                int available = await this.Port.GetReceiveQueueSize().ConfigureAwait(false);
                if (available > 0)
                {
                    this.NotePortActivity();
                    return available;
                }

                if (waited.ElapsedMilliseconds >= waitMilliseconds)
                {
                    return 0;
                }

                await this.PauseBeforeNextCheck(cancellationToken).ConfigureAwait(false);
            }

            return 0;
        }

        /// <summary>
        /// Disposer.
        /// </summary>
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                // A background reader reads the port, so it stops before the port closes.
                this.StopReader();

                if (this.Port != null)
                {
                    this.Port.Dispose();
                    this.Port = null!;
                }
            }
        }

        /// <summary>
        /// Generate a descriptive string for this device and the port that it is using.
        /// </summary>
        public override string ToString()
        {
            // Port is null once this device has been disposed (e.g. switching interfaces), but the
            // UI may still call ToString() on the stale instance to refresh a label - so never
            // dereference a null port here.
            IPort port = this.Port;
            return this.GetDeviceType() + " on " + (port != null ? port.ToString() : "(closed)");
        }
    }
}
