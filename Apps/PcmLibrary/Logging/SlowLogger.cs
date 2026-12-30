// SPDX-License-Identifier: GPL-3.0-only
//#define FAST_LOGGING

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace PcmHacking
{    
    /// <summary>
    /// Extends the logger class with a slow implementation.
    /// </summary>
    /// <remarks>
    /// This implementation sends a new request for each row of log data: a one-row request
    /// (<c>2A 01</c>), or, for a PCM that has none (the P08), a stream halted after the row.
    /// </remarks>
    public class SlowLogger : Logger
    {
        /// <summary>
        /// True when the PCM has no one-row request: each row is taken from a stream, halted once
        /// the row is in.
        /// </summary>
        private bool rowsFromStream;

        /// <summary>
        /// Constructor.
        /// </summary>
        public SlowLogger(
            Vehicle vehicle,
            uint osid,
            DpidConfiguration dpidConfiguration,
            MathValueProcessor mathValueProcessor,
            ILogger uiLogger)
            : base(
                  vehicle,
                  osid,
                  dpidConfiguration,
                  mathValueProcessor,
                  uiLogger)
        {
        }

        /// <summary>
        /// Invoke this once to begin a logging session.
        /// </summary>
        /// <remarks>
        /// Asks for one row, to learn whether the PCM answers one-row requests. The P08 refuses
        /// them as not supported, and before this asked again for every row, getting nothing.
        /// </remarks>
        protected override async Task<bool> StartLoggingInternal()
        {
            int scenario = ((int)TimeoutScenario.DataLogging1 - 1);
            scenario += this.DpidConfiguration.ParameterGroups.Count;
            await this.Vehicle.SetDeviceTimeout((TimeoutScenario)scenario);

            if (!await this.Vehicle.TakesOneRowRequests(this.Dpids))
            {
                if (!this.Vehicle.SupportsRowFromStream)
                {
                    throw new LoggingNotSupportedException(
                        "This PCM does not answer one-row log requests, and this interface cannot take rows " +
                        "from a stream instead. Log this PCM with an OBDLink or OBDX Pro interface.");
                }

                this.rowsFromStream = true;
                this.UILogger.AddDebugMessage(
                    "The PCM does not answer one-row log requests, so each row is taken from a stream, halted after the row.");
            }

            return true;
        }

        /// <summary>
        /// Invoke this repeatedly to get each row of data from the PCM.
        /// </summary>
        protected override async Task GetNextRowInternal(LogRowParser row)
        {
            try
            {
                Thread.CurrentThread.Priority = ThreadPriority.Highest;
                bool requested = this.rowsFromStream
                    ? await this.Vehicle.RequestRowFromStream(this.Dpids)
                    : await this.Vehicle.RequestDpids(this.Dpids, false);

                if (!requested)
                {
                    return;
                }

                while (!row.IsComplete)
                {
                    RawLogData? rawData = await this.Vehicle.ReadLogData();
                    if (rawData == null)
                    {
                        return;
                    }

                    row.ParseData(rawData);
                }

            }
            finally
            {
                // Halted even when the row did not come, so nothing streams between rows.
                if (this.rowsFromStream)
                {
                    await this.Vehicle.HaltRowStream();
                }

                Thread.CurrentThread.Priority = ThreadPriority.Normal;
            }
        }
    }
}
