// SPDX-License-Identifier: GPL-3.0-only
using System;

namespace PcmHacking
{
    /// <summary>
    /// What the interface listens for after a send: nothing, a known number of replies, or replies
    /// until the bus goes quiet. The core works it out from the command table and hands it to the
    /// device with each send.
    /// </summary>
    /// <remarks>
    /// Only an interface that hears the bus just while one of its own commands runs needs it: the
    /// ScanTool's STPX takes the count as <c>R:n</c>. The other interfaces read all the time and
    /// ignore it. See Docs/comms-layer-design.md, sections 2.2 and 2.6.
    /// </remarks>
    public readonly struct ReplyPlan : IEquatable<ReplyPlan>
    {
        private ReplyPlan(int? replies)
        {
            this.Replies = replies;
        }

        /// <summary>
        /// How many messages to wait for, or null to listen until the bus goes quiet.
        /// </summary>
        public int? Replies { get; }

        /// <summary>True when nothing comes back: tool present, and sends whose replies are ignored.</summary>
        public bool ExpectsNoReply => this.Replies == 0;

        /// <summary>A send that gets no reply.</summary>
        public static ReplyPlan None => new ReplyPlan(0);

        /// <summary>
        /// Replies whose number is not known: every module answers a broadcast, or a module may
        /// answer "still working" before its reply. The interface listens until the bus is quiet.
        /// </summary>
        public static ReplyPlan UntilQuiet => new ReplyPlan(null);

        /// <summary>A known number of replies.</summary>
        public static ReplyPlan Count(int replies)
        {
            if (replies < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(replies));
            }

            return new ReplyPlan(replies);
        }

        public bool Equals(ReplyPlan other) => this.Replies == other.Replies;

        public override bool Equals(object? obj) => obj is ReplyPlan other && this.Equals(other);

        public override int GetHashCode() => this.Replies.GetHashCode();

        public override string ToString() => this.Replies.HasValue ? $"{this.Replies.Value} replies" : "replies until quiet";

        public static bool operator ==(ReplyPlan left, ReplyPlan right) => left.Equals(right);

        public static bool operator !=(ReplyPlan left, ReplyPlan right) => !left.Equals(right);
    }
}
