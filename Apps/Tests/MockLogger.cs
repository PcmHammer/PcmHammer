// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using PcmHacking;

namespace Tests
{
    class MockLogger : ILogger
    {
        private readonly List<string> debugMessages = new List<string>();

        /// <summary>The debug lines logged so far.</summary>
        public IReadOnlyList<string> DebugMessages
        {
            get
            {
                lock (this.debugMessages)
                {
                    return this.debugMessages.ToList();
                }
            }
        }

        public void AddDebugMessage(string message)
        {
            lock (this.debugMessages)
            {
                this.debugMessages.Add(message);
            }
        }

        private readonly List<string> userMessages = new List<string>();

        /// <summary>The user messages logged so far.</summary>
        public IReadOnlyList<string> UserMessages
        {
            get
            {
                lock (this.userMessages)
                {
                    return this.userMessages.ToList();
                }
            }
        }

        public void AddUserMessage(string message)
        {
            lock (this.userMessages)
            {
                this.userMessages.Add(message);
            }
        }

        public void StatusUpdateActivity(string activity)
        {
        }

        public void StatusUpdateTimeRemaining(string remaining)
        {
        }

        public void StatusUpdatePercentDone(string percent)
        {
        }

        public void StatusUpdateRetryCount(string retries)
        {
        }

        public void StatusUpdateProgressBar(double completed, bool visible)
        {
        }

        public void StatusUpdateTransferRate(double? kbps)
        {
        }

        public void StatusUpdateReset()
        {
        }
    }
}
