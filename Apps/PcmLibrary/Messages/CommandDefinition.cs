// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;

namespace PcmHacking
{
    /// <summary>
    /// What a command gets back.
    /// </summary>
    public enum ReplyKind
    {
        /// <summary>Nothing: tool present, and sends whose replies are ignored.</summary>
        None,

        /// <summary>One reply.</summary>
        One,

        /// <summary>Replies in a set order, such as an acknowledgement and then the data.</summary>
        Sequence,

        /// <summary>Every reply until the bus goes quiet: broadcasts that several modules answer.</summary>
        AllUntilQuiet,

        /// <summary>Rows until the stream is halted: data logging.</summary>
        Stream,
    }

    /// <summary>
    /// Which module the replies come from.
    /// </summary>
    public enum ReplyFrom
    {
        /// <summary>The module the request was addressed to.</summary>
        Addressed,

        /// <summary>Any module: a functional or broadcast request.</summary>
        Any,
    }

    /// <summary>
    /// One positive reply a command expects: its service byte, or one of several, and how many of
    /// the request's bytes after the service it echoes.
    /// </summary>
    public sealed class ReplyStep
    {
        public ReplyStep(int echoed, params byte[] services)
        {
            this.Services = services;
            this.Echoed = echoed;
        }

        /// <summary>The service bytes a positive reply may start with.</summary>
        public IReadOnlyList<byte> Services { get; }

        /// <summary>How many request bytes after the service the reply repeats after its own.</summary>
        public int Echoed { get; }

        /// <summary>
        /// True when the reply, from its service byte on, is this step's answer to the request,
        /// also from its service byte on.
        /// </summary>
        public bool Matches(byte[] request, byte[] reply)
        {
            if (reply.Length < 1 + this.Echoed || !this.Services.Contains(reply[0]))
            {
                return false;
            }

            for (int i = 1; i <= this.Echoed; i++)
            {
                if (i >= request.Length || reply[i] != request[i])
                {
                    return false;
                }
            }

            return true;
        }
    }

    /// <summary>
    /// One command and what it gets back. The table entries for each bus are in
    /// <see cref="VPW.Commands"/> and <see cref="GMLAN.Commands"/>.
    /// </summary>
    /// <remarks>
    /// Since step 5 of Docs/comms-layer-design.md the exchange check decides from these which
    /// received message is a request's reply. <see cref="ResendSafe"/> is only reported so far: a
    /// request still goes out a second time as before, with a debug line when this says it should
    /// not. Since step 6 they also give each send its <see cref="ReplyPlan"/>.
    /// </remarks>
    public sealed class CommandDefinition
    {
        // Counts the replies to a stream request that asks for a set number of rows, or gives null.
        private readonly Func<byte[], int?>? replyCount;

        private CommandDefinition(string name, byte service, byte[] subFunction, ReplyKind reply, ReplyFrom from, ReplyStep[] steps, bool resendSafe, bool decoderDecides, Func<byte[], int?>? replyCount = null)
        {
            this.Name = name;
            this.Service = service;
            this.SubFunction = subFunction;
            this.Reply = reply;
            this.From = from;
            this.Steps = steps;
            this.ResendSafe = resendSafe;
            this.DecoderDecides = decoderDecides;
            this.replyCount = replyCount;
        }

        /// <summary>For logs.</summary>
        public string Name { get; }

        /// <summary>The request's service byte.</summary>
        public byte Service { get; }

        /// <summary>Request bytes after the service that must also match, if any.</summary>
        public IReadOnlyList<byte> SubFunction { get; }

        public ReplyKind Reply { get; }

        public ReplyFrom From { get; }

        /// <summary>The positive replies: one step for every kind but <see cref="ReplyKind.Sequence"/>.</summary>
        public IReadOnlyList<ReplyStep> Steps { get; }

        /// <summary>True when sending it again changes nothing: a read, not a write or a key.</summary>
        public bool ResendSafe { get; }

        /// <summary>
        /// The decoder, not the framing, says whether it worked: a positive reply can carry a
        /// failure (the VPW key status), or a refusal is data to show (a CAN identifier the module
        /// does not have). Only whether a reply ends the exchange is compared for these.
        /// </summary>
        public bool DecoderDecides { get; }

        /// <summary>
        /// The command assumed for a request with no table entry: one reply, service | 0x40.
        /// </summary>
        public static CommandDefinition Generic(byte service)
            => new CommandDefinition($"service {service:X2} (no table entry)", service, Array.Empty<byte>(), ReplyKind.One, ReplyFrom.Addressed, new[] { new ReplyStep(0, (byte)(service | 0x40)) }, false, false);

        /// <summary>A command whose positive reply is service | 0x40, repeating <paramref name="echoed"/> request bytes.</summary>
        public static CommandDefinition Standard(string name, byte[] request, ReplyKind reply = ReplyKind.One, int echoed = 0, ReplyFrom from = ReplyFrom.Addressed, bool resendSafe = true, bool decoderDecides = false)
            => Custom(name, request, reply, new[] { new ReplyStep(echoed, (byte)(request[0] | 0x40)) }, from, resendSafe, decoderDecides);

        /// <summary>
        /// A stream: rows until halted, or, when <paramref name="replyCount"/> reads a number from the
        /// request (from its service byte on), that many rows.
        /// </summary>
        public static CommandDefinition Stream(string name, byte[] request, Func<byte[], int?> replyCount)
            => new CommandDefinition(name, request[0], request.Skip(1).ToArray(), ReplyKind.Stream, ReplyFrom.Addressed,
                new[] { new ReplyStep(0, (byte)(request[0] | 0x40)) }, true, false, replyCount);

        /// <summary>A command with its own positive replies.</summary>
        public static CommandDefinition Custom(string name, byte[] request, ReplyKind reply, ReplyStep[] steps, ReplyFrom from = ReplyFrom.Addressed, bool resendSafe = true, bool decoderDecides = false)
            => new CommandDefinition(name, request[0], request.Skip(1).ToArray(), reply, from, steps, resendSafe, decoderDecides);

        /// <summary>A send that gets no reply.</summary>
        public static CommandDefinition NoReply(string name, byte[] request, ReplyFrom from = ReplyFrom.Any)
            => new CommandDefinition(name, request[0], request.Skip(1).ToArray(), ReplyKind.None, from, Array.Empty<ReplyStep>(), true, false);

        /// <summary>
        /// What the interface listens for after sending this command.
        /// </summary>
        /// <param name="request">The request, from its service byte on.</param>
        /// <param name="framing">The bus it goes out on.</param>
        /// <remarks>
        /// An interface that counts replies counts every message, "still working" ones included. On
        /// a bus where a module may answer "still working" first (<see cref="Framing.StillWorkingBeforeReply"/>),
        /// a single reply therefore gets no count: the interface listens until the bus is quiet. A
        /// <see cref="ReplyKind.Sequence"/> lists every reply in order, so it is counted on either
        /// bus: the CAN kernel's block read, an acknowledgement and then the data.
        /// </remarks>
        public ReplyPlan PlanFor(byte[] request, Framing framing)
        {
            switch (this.Reply)
            {
                case ReplyKind.None:
                    return ReplyPlan.None;

                case ReplyKind.One:
                    return framing.StillWorkingBeforeReply ? ReplyPlan.UntilQuiet : ReplyPlan.Count(1);

                case ReplyKind.Sequence:
                    return ReplyPlan.Count(this.Steps.Count);

                case ReplyKind.Stream:
                    int? rows = this.replyCount?.Invoke(request);
                    return rows.HasValue ? ReplyPlan.Count(rows.Value) : ReplyPlan.UntilQuiet;

                default:
                    return ReplyPlan.UntilQuiet;
            }
        }

        /// <summary>True when the request, from its service byte on, is this command.</summary>
        public bool Matches(byte[] request)
        {
            if (request.Length < 1 + this.SubFunction.Count || request[0] != this.Service)
            {
                return false;
            }

            for (int i = 0; i < this.SubFunction.Count; i++)
            {
                if (request[1 + i] != this.SubFunction[i])
                {
                    return false;
                }
            }

            return true;
        }
    }

    /// <summary>
    /// The commands of one bus, looked up by the request's bytes.
    /// </summary>
    public sealed class CommandTable
    {
        private readonly CommandDefinition[] commands;

        public CommandTable(params CommandDefinition[] commands)
        {
            // Longest sub-function first, so "3D 05" is found before a plain "3D".
            this.commands = commands.OrderByDescending(c => c.SubFunction.Count).ToArray();
        }

        public IReadOnlyList<CommandDefinition> All => this.commands;

        /// <summary>
        /// The command a request is, from its service byte on, or null when the table has none.
        /// </summary>
        public CommandDefinition? Find(byte[] request)
        {
            return request.Length == 0 ? null : this.commands.FirstOrDefault(c => c.Matches(request));
        }
    }

    /// <summary>
    /// Where a bus puts things in a message: the only difference between VPW and CAN that the
    /// protocol core sees. Both follow the OBD-II rules from the service byte on.
    /// </summary>
    public sealed class Framing
    {
        public Framing(string bus, int serviceIndex, bool codeIsLastByte, bool stillWorkingBeforeReply)
        {
            this.Bus = bus;
            this.ServiceIndex = serviceIndex;
            this.CodeIsLastByte = codeIsLastByte;
            this.StillWorkingBeforeReply = stillWorkingBeforeReply;
        }

        /// <summary>For logs.</summary>
        public string Bus { get; }

        /// <summary>
        /// True when a module may answer "still working" (7F xx 78) before its reply, so an
        /// interface that counts replies cannot be given a count of one: CAN. On VPW the ScanTool has
        /// always waited for one reply, and still does.
        /// </summary>
        public bool StillWorkingBeforeReply { get; }

        /// <summary>
        /// Where the service byte is: after priority, destination and source on VPW; first on CAN,
        /// where the addressing is in the CAN id.
        /// </summary>
        public int ServiceIndex { get; }

        /// <summary>
        /// Where a negative reply keeps its code. VPW repeats the request after 7F and the service
        /// and puts the code last; CAN has 7F, the service, then the code.
        /// </summary>
        public bool CodeIsLastByte { get; }

        /// <summary>The message from its service byte on, or empty when it is too short to have one.</summary>
        public byte[] Payload(Message message)
        {
            byte[] bytes = message?.GetBytes() ?? Array.Empty<byte>();
            return bytes.Length > this.ServiceIndex ? bytes.Skip(this.ServiceIndex).ToArray() : Array.Empty<byte>();
        }

        /// <summary>
        /// True for a negative reply to <paramref name="service"/>, with its code. A reply too short
        /// to carry a code has code 0.
        /// </summary>
        public bool IsNegative(byte[] reply, byte service, out byte code)
        {
            code = 0;
            if (reply.Length < 2 || reply[0] != 0x7F || reply[1] != service)
            {
                return false;
            }

            if (this.CodeIsLastByte)
            {
                code = reply.Length > 2 ? reply[reply.Length - 1] : (byte)0;
            }
            else
            {
                code = reply.Length > 2 ? reply[2] : (byte)0;
            }

            return true;
        }

        /// <summary>
        /// False when a negative reply repeats request bytes that are not <paramref name="request"/>'s:
        /// it refuses another request with the same service. Only VPW repeats the request, and only
        /// the bytes it repeats are compared; a CAN refusal, which repeats none, always matches.
        /// </summary>
        public bool EchoMatches(byte[] negativeReply, byte[] request)
        {
            if (!this.CodeIsLastByte)
            {
                return true;
            }

            // 7F, service, the repeated request bytes, then the code.
            int repeated = Math.Min(negativeReply.Length - 3, request.Length - 1);
            for (int i = 0; i < repeated; i++)
            {
                if (negativeReply[2 + i] != request[1 + i])
                {
                    return false;
                }
            }

            return true;
        }
    }
}
