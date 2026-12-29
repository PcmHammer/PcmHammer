// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace PcmHacking
{
    /// <summary>
    /// This interface allows other classes to send user-friendly status messages and
    /// developer-oriented debug messages to the UI.
    /// </summary>
    public interface ILogger
    {
        /// <summary>
        /// Add a message to the 'results' pane of the UI.
        /// </summary>
        /// <remarks>
        /// These messages should be things that end users will understand.
        /// They should describe major operations, not sequences of bytes.
        /// </remarks>
        void AddUserMessage(string message);

        /// <summary>
        /// Add a message to the 'debug' pane of the UI.
        /// </summary>
        /// These should be things that we can use to diagnose errors.
        /// Feel free to include raw sequences of bytes.
        void AddDebugMessage(string message);

        /// <summary>
        /// Status Strip Updater's
        /// </summary>
        void StatusUpdateActivity(string activity);
        void StatusUpdateTimeRemaining(string remaining);
        void StatusUpdatePercentDone(string percent);
        void StatusUpdateRetryCount(string retries);
        void StatusUpdateProgressBar(double completed, bool visible);

        /// <summary>
        /// The transfer speed in kilobits per second (see <see cref="TransferRateMeter"/>), or null to
        /// clear it. Each UI formats the number for itself.
        /// </summary>
        void StatusUpdateTransferRate(double? kbps);

        void StatusUpdateReset();
    }

    /// <summary>
    /// A logger whose views can show links. User messages with links (<c>[text](address)</c>, see
    /// <see cref="LogText"/>) reach it as written; every other logger gets them as plain text.
    /// </summary>
    /// <remarks>
    /// A logger opts in only when every view its messages reach can show links, or turns the ones
    /// that cannot into plain text with <see cref="LogText.ToPlainText"/>.
    /// </remarks>
    public interface ILinkLogger : ILogger
    {
    }

    public static class LoggerExtensions
    {
        /// <summary>
        /// Add a user message that has links. A logger that can show them gets the message as written;
        /// any other gets the plain text, with each address once at the end.
        /// </summary>
        public static void AddUserMessageWithLinks(this ILogger logger, string message)
        {
            logger.AddUserMessage(logger is ILinkLogger ? message : LogText.ToPlainText(message));
        }
    }
}
