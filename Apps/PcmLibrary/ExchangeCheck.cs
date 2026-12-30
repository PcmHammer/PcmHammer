// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;

namespace PcmHacking
{
    /// <summary>
    /// What the exchange check makes of a received message.
    /// </summary>
    public enum ExchangeVerdict
    {
        /// <summary>The reply, or the last step of a sequence. Ends the exchange.</summary>
        Positive,

        /// <summary>An earlier step of a sequence: keep waiting for the rest.</summary>
        SequenceStep,

        /// <summary>A negative reply to the request, with a code other than "still working". Ends the exchange.</summary>
        Refused,

        /// <summary>A negative reply with code 78: the module is still working on it.</summary>
        StillWorking,

        /// <summary>A reply to the exchange before this one.</summary>
        Late,

        /// <summary>Nothing to do with this exchange.</summary>
        Other,

        /// <summary>Nothing has been asked yet.</summary>
        NoExchange,
    }

    /// <summary>
    /// Checks each received message against the command in flight, using the command tables:
    /// checks 2 to 5 of section 2.5 in Docs/comms-layer-design.md. The address check, check 1, is
    /// the device's.
    /// </summary>
    /// <remarks>
    /// Since step 5 its verdict is the one that counts for <see cref="Protocol.Request{T}"/>. On
    /// the raw path, for callers not moved onto requests yet, it still runs in shadow mode: the
    /// protocol core logs where such a caller took a message the check would drop.
    /// </remarks>
    public sealed class ExchangeCheck
    {
        private Framing? framing;
        private CommandDefinition? command;
        private byte[] request = Array.Empty<byte>();
        private int step;

        // A command with one answer (One, Sequence) is over once that answer or a refusal came;
        // anything more for it is late. Broadcasts and streams take every reply until the next request.
        private bool completed;

        private Framing? previousFraming;
        private CommandDefinition? previousCommand;
        private byte[] previousRequest = Array.Empty<byte>();

        // Where the exchange stood before the last Classify, for RejectLast.
        private int stepBefore;
        private bool completedBefore;

        /// <summary>The command in flight, or null before the first request.</summary>
        public CommandDefinition? Command => this.command;

        /// <summary>
        /// A request is going out: find its command, and make it the exchange in flight unless it
        /// gets no reply. A send such as tool present goes out between or during exchanges without
        /// ending the one in flight. Returns the command (the generic rule when the table has none)
        /// and whether the table had it; null for a message too short to have a service byte.
        /// </summary>
        public (CommandDefinition? command, bool known) Begin(Framing framing, CommandTable table, Message request)
        {
            byte[] payload = framing.Payload(request);
            if (payload.Length == 0)
            {
                return (null, false);
            }

            CommandDefinition? found = table.Find(payload);
            CommandDefinition used = found ?? CommandDefinition.Generic(payload[0]);
            if (used.Reply != ReplyKind.None)
            {
                this.previousFraming = this.framing;
                this.previousCommand = this.command;
                this.previousRequest = this.request;

                this.framing = framing;
                this.command = used;
                this.request = payload;
                this.step = 0;
                this.completed = false;
            }

            return (used, found != null);
        }

        /// <summary>
        /// Forget the exchanges in flight: the bus changed, or a monitor took over.
        /// </summary>
        public void Reset()
        {
            this.framing = null;
            this.command = null;
            this.request = Array.Empty<byte>();
            this.step = 0;
            this.completed = false;
            this.previousFraming = null;
            this.previousCommand = null;
            this.previousRequest = Array.Empty<byte>();
        }

        /// <summary>
        /// What a received message is to the exchange in flight. <paramref name="code"/> is the
        /// negative reply's code, when it is one.
        /// </summary>
        public ExchangeVerdict Classify(Message message, out byte code)
        {
            code = 0;
            this.stepBefore = this.step;
            this.completedBefore = this.completed;
            if (this.command == null || this.framing == null)
            {
                return ExchangeVerdict.NoExchange;
            }

            byte[] reply = this.framing.Payload(message);
            if (reply.Length == 0)
            {
                return ExchangeVerdict.Other;
            }

            if (this.framing.IsNegative(reply, this.command.Service, out code))
            {
                // A VPW refusal that repeats the previous request, not this one, refuses that.
                if (!this.framing.EchoMatches(reply, this.request) && this.IsReplyToPrevious(message))
                {
                    return ExchangeVerdict.Late;
                }

                if (this.completed)
                {
                    return ExchangeVerdict.Late;
                }

                if (code == 0x78)
                {
                    return ExchangeVerdict.StillWorking;
                }

                this.Complete();
                return ExchangeVerdict.Refused;
            }

            if (this.completed)
            {
                return this.command.Steps.Any(s => s.Matches(this.request, reply)) || this.IsReplyToPrevious(message)
                    ? ExchangeVerdict.Late
                    : ExchangeVerdict.Other;
            }

            for (int i = this.step; i < this.command.Steps.Count; i++)
            {
                if (!this.command.Steps[i].Matches(this.request, reply))
                {
                    continue;
                }

                if (this.command.Reply == ReplyKind.Sequence && i < this.command.Steps.Count - 1)
                {
                    this.step = i + 1;
                    return ExchangeVerdict.SequenceStep;
                }

                this.Complete();
                return ExchangeVerdict.Positive;
            }

            if (this.IsReplyToPrevious(message))
            {
                return ExchangeVerdict.Late;
            }

            return ExchangeVerdict.Other;
        }

        /// <summary>
        /// Take back the last verdict: the decoder could not read what the table took as the reply,
        /// so the exchange waits on as if that message had not come.
        /// </summary>
        public void RejectLast()
        {
            this.step = this.stepBefore;
            this.completed = this.completedBefore;
        }

        private void Complete()
        {
            ReplyKind reply = this.command!.Reply;
            this.completed = reply == ReplyKind.One || reply == ReplyKind.Sequence;
        }

        private bool IsReplyToPrevious(Message message)
        {
            if (this.previousCommand == null || this.previousFraming == null)
            {
                return false;
            }

            byte[] reply = this.previousFraming.Payload(message);
            if (reply.Length == 0)
            {
                return false;
            }

            if (this.previousFraming.IsNegative(reply, this.previousCommand.Service, out _))
            {
                return this.previousFraming.EchoMatches(reply, this.previousRequest);
            }

            return this.previousCommand.Steps.Any(s => s.Matches(this.previousRequest, reply));
        }
    }
}
