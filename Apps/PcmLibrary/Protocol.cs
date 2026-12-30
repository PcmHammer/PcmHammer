// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace PcmHacking
{
    /// <summary>
    /// The protocol core: the one path between the command sets and the device. The command sets
    /// (<see cref="Vehicle"/>, <see cref="CanCommands"/>) and their helpers talk to this, never to the
    /// device. The two sides, <see cref="PcmHacking.VPW"/> and <see cref="PcmHacking.GMLAN"/>, build
    /// and parse the messages for each bus.
    /// </summary>
    /// <remarks>
    /// Built up in the steps of Docs/comms-layer-design.md. <see cref="Request{T}"/> runs one
    /// exchange: it sends a command and the exchange check, from the command tables, decides what
    /// each received message is to it (step 5). The core chooses the address rule for each exchange
    /// (<see cref="ExpectRepliesTo"/>) and waits through "still working" replies. Every send carries
    /// its reply plan from the table (<see cref="PlanFor"/>), and the core keeps the modules'
    /// diagnostic state alive (<see cref="StartKeepAlive"/>) (step 6). Only the core reaches the
    /// device (step 7).
    ///
    /// Since step 8 everything that reads the bus does it through the core: data logging through a
    /// stream (<see cref="StartStream"/>, <see cref="ReadRow{T}"/>, <see cref="StopStream"/>), the
    /// bus monitors through <see cref="Listen"/> while <see cref="BeginMonitor"/> holds the gate,
    /// recovery detection through <see cref="ReadBroadcastState"/>, and an exploring tool through
    /// <see cref="Raw"/>. The raw <see cref="SendMessage"/> is left for sends whose replies nobody
    /// reads; on it the check runs in shadow mode (step 4).
    /// </remarks>
    public sealed class Protocol : IDisposable
    {
        /// <summary>
        /// Starts every line the shadow exchange check writes, so they can be found in a log.
        /// </summary>
        public const string ExchangeCheckLogPrefix = "Exchange check: ";

        private readonly ExchangeCheck exchangeCheck = new ExchangeCheck();

        // Requests with no table entry, logged once each.
        private readonly HashSet<string> unknownCommandsLogged = new HashSet<string>();

        // The bus the tables are chosen for: the last one SetProtocol switched to.
        private BusProtocol bus = BusProtocol.VPW;

        // A bus monitor reads everything, so there is no exchange to check.
        private bool monitoring;

        // The last message the raw ReceiveMessage returned and what the check made of it, until the
        // next receive, send or request.
        private Message? unjudged;
        private ExchangeVerdict unjudgedVerdict;
        private byte unjudgedCode;
        private CommandDefinition? unjudgedCommand;

        /// <summary>
        /// The interface. Only the core holds it.
        /// </summary>
        private readonly Device device;

        /// <summary>
        /// Provides access to the Results and Debug panes.
        /// </summary>
        private readonly ILogger logger;

        /// <summary>
        /// Constructor.
        /// </summary>
        public Protocol(Device device, ILogger logger)
        {
            this.device = device ?? throw new ArgumentNullException(nameof(device));
            this.logger = logger;
            this.VPW = new VPW();
            this.GMLAN = new GMLAN();
        }

        /// <summary>
        /// Builds and parses VPW messages. Holds the VPW id of the current target.
        /// </summary>
        public VPW VPW { get; }

        /// <summary>
        /// Builds and parses GMLAN messages.
        /// </summary>
        public GMLAN GMLAN { get; }

        /// <summary>
        /// Describes the interface, for the user and for the few interface-specific workarounds.
        /// </summary>
        public string DeviceDescription => this.device.ToString();

        /// <summary>
        /// The interface's CAN addressing, when it can talk CAN to a chosen module.
        /// </summary>
        public ICanTarget? CanTarget => this.device as ICanTarget;

        /// <summary>
        /// True when the interface can hand out every CAN frame it hears, for the monitors.
        /// </summary>
        public bool StreamsRawCanFrames => this.device is IRawCanMonitor;

        /// <summary>
        /// The next CAN frame the interface heard, with its id. An empty frame when none arrived in
        /// time, or when the interface has no raw frame stream (<see cref="StreamsRawCanFrames"/>).
        /// </summary>
        public Task<(uint id, byte[] frame)> ReceiveCanFrame()
            => this.device is IRawCanMonitor monitor
                ? monitor.ReceiveCanFrame()
                : Task.FromResult((0u, Array.Empty<byte>()));

        // ---- Capabilities of the interface ----

        /// <inheritdoc cref="Device.Supports4X"/>
        public bool Supports4X => this.device.Supports4X;

        /// <inheritdoc cref="Device.Enable4xReadWrite"/>
        public bool Enable4xReadWrite
        {
            get => this.device.Enable4xReadWrite;
            set => this.device.Enable4xReadWrite = value;
        }

        /// <inheritdoc cref="Device.MaxKernelSendSize"/>
        public int MaxKernelSendSize => this.device.MaxKernelSendSize;

        /// <inheritdoc cref="Device.MaxFlashWriteSendSize"/>
        public int MaxFlashWriteSendSize => this.device.MaxFlashWriteSendSize;

        /// <inheritdoc cref="Device.MaxReceiveSize"/>
        public int MaxReceiveSize => this.device.MaxReceiveSize;

        /// <inheritdoc cref="Device.MaxCanKernelBlockSize"/>
        public int MaxCanKernelBlockSize => this.device.MaxCanKernelBlockSize;

        /// <inheritdoc cref="Device.MonitorableProtocols"/>
        public IReadOnlyList<BusProtocol> MonitorableProtocols => this.device.MonitorableProtocols;

        /// <inheritdoc cref="Device.SupportsSingleDpidLogging"/>
        public bool SupportsSingleDpidLogging => this.device.SupportsSingleDpidLogging;

        /// <inheritdoc cref="Device.SupportsStreamLogging"/>
        public bool SupportsStreamLogging => this.device.SupportsStreamLogging;

        /// <inheritdoc cref="Device.SupportsRowFromStream"/>
        public bool SupportsRowFromStream => this.device.SupportsRowFromStream;

        // ---- Messages ----

        /// <summary>
        /// Largest number of consecutive "still working" replies (7F xx 78) to wait through before
        /// giving up. Each one grants a fresh receive window, so this multiplied by the device read
        /// timeout bounds the total wait for one slow operation, such as a flash erase.
        /// </summary>
        private const int MaxResponsePending = 50;

        /// <summary>
        /// Send a message on the raw path, with its reply plan from the table. A keep-alive that is
        /// due goes first, as before a request.
        /// </summary>
        public async Task<bool> SendMessage(Message message)
        {
            await this.KeepAliveIfDue();
            this.ShadowSend(message);
            bool sent = await this.device.SendMessage(message, this.PlanFor(message));
            this.sentSinceKeepAlive = true;
            return sent;
        }

        /// <summary>
        /// Take the next message for the current exchange. Null when nothing arrived within the
        /// device's timeout.
        /// </summary>
        /// <remarks>
        /// A "still working" reply (7F xx 78) means the module accepted the request and will send
        /// the real reply later, for example during a long flash erase. It is not the answer, so it is
        /// handled here once rather than in every parser: swallowed, with a fresh receive window for
        /// each one (the ISO "extend the timeout" behaviour). The caller never sees it and never spends
        /// its timeout budget on it. Bounded, so a module that sends nothing else still ends.
        ///
        /// Internal since step 8: every reader in the library has moved onto requests, streams and
        /// listens. The tests still read this way, to pin what shadow mode logs.
        /// </remarks>
        internal async Task<Message> ReceiveMessage()
        {
            this.FlushUnjudged();
            for (int pendings = 0; ; )
            {
                Message message = await this.device.ReceiveMessage();
                if (message == null || !IsResponsePending(message))
                {
                    this.ShadowReceive(message);
                    return message!;
                }

                if (++pendings > MaxResponsePending)
                {
                    // Pathological: stop extending and let the caller's loop see it and fail.
                    this.logger.AddDebugMessage("Response pending limit reached; giving up the wait.");
                    this.ShadowReceive(message);
                    return message;
                }

                this.logger.AddDebugMessage("Response pending (7F..78); waiting for the final response.");
            }
        }

        /// <summary>
        /// True for an ISO-14229 "response pending" negative response (7F service 78): the module
        /// accepted the request and is still working on it.
        /// </summary>
        /// <remarks>
        /// CAN layout only: CAN payloads arrive as the UDS bytes, with the service byte at index 0.
        /// VPW messages carry a three-byte header first and do not match, so VPW behaves as it did
        /// before the core existed.
        /// </remarks>
        internal static bool IsResponsePending(Message message)
        {
            byte[] bytes = message?.GetBytes() ?? Array.Empty<byte>();
            return bytes.Length >= 3 && bytes[0] == 0x7F && bytes[2] == 0x78;
        }

        // ---- Requests ----

        /// <summary>
        /// How many receive windows a request waits for its reply before sending again, unless the
        /// caller says otherwise. Each window is the device's receive timeout for its current
        /// <see cref="TimeoutScenario"/>.
        /// </summary>
        public const int DefaultMaxTimeouts = 5;

        /// <summary>
        /// How many times a request goes out when no reply comes: once, and once more.
        /// </summary>
        public const int MaxSends = 2;

        /// <summary>
        /// The most messages read for one send before it counts as unanswered: a bound for a bus
        /// that never stops talking. "Still working" replies are not counted.
        /// </summary>
        private const int MaxReadsPerSend = 50;

        /// <summary>
        /// One exchange at a time: a request holds this from before its send until its result.
        /// </summary>
        private readonly SemaphoreSlim exchangeGate = new SemaphoreSlim(1, 1);

        /// <summary>
        /// Send a command and wait for its reply. The exchange check decides what each received
        /// message is to it, from the command table: the reply, a refusal, "still working", or
        /// something to drop (a late reply to an earlier request, another conversation). Only the
        /// reply and refusals reach <paramref name="decode"/>.
        /// </summary>
        /// <param name="request">The command.</param>
        /// <param name="decode">
        /// Turns the reply into a value. It is also given refusals, so a command whose refusal is data
        /// (a security delay, an identifier the module does not have) can say what it means. When it
        /// answers <see cref="ResponseStatus.UnexpectedResponse"/> or <see cref="ResponseStatus.Truncated"/>
        /// to what the table took as the reply, the request reads on; to a refusal, the result is
        /// <see cref="ResponseStatus.Refused"/>.
        /// </param>
        /// <param name="cancellationToken">Ends the wait with <see cref="ResponseStatus.Cancelled"/>.</param>
        /// <param name="maxTimeouts">Receive windows to wait before sending again.</param>
        /// <param name="keepAliveWhileWaiting">
        /// Send the keep-alive (<see cref="SendKeepAlive"/>) after each receive window that ends with
        /// nothing, whether or not keep-alive is on: a slow module, such as a Black Box working out a
        /// seed, is kept awake while it works.
        /// </param>
        /// <param name="accept">
        /// An address rule of the exchange's own, as for <see cref="ExpectRepliesTo"/>. Null for the
        /// default: replies to the tool from the module asked.
        /// </param>
        /// <param name="sends">
        /// How many times the request may go out: 2, as the retired <c>Query</c> did, or 1 where the
        /// caller owns the retries (the kernel reader retries a block itself, and tells the user).
        /// </param>
        /// <param name="clearInterface">
        /// Whether to empty the interface's own buffer before sending, as the retired <c>Query</c> did.
        /// The queue is checked and emptied either way. False keeps the bulk kernel loops as they
        /// were, sending without it.
        /// </param>
        /// <param name="waitFor">
        /// Wait this long for the reply after each send, however many receive windows and reads that
        /// takes, in place of <paramref name="maxTimeouts"/> windows and the read limit. For an answer
        /// that other traffic comes between, such as the VPW DPID configuration while rows from a
        /// stream that was just halted are still arriving, and for an interface whose reads can come
        /// back early with part of a frame (Bluetooth).
        /// </param>
        /// <returns>
        /// The decoder's result for the reply or a refusal; <see cref="ResponseStatus.Refused"/> for a
        /// refusal it does not read; <see cref="ResponseStatus.Timeout"/> when no reply came to either
        /// send; <see cref="ResponseStatus.Cancelled"/>; or <see cref="ResponseStatus.Error"/> when the
        /// request could not be sent or the module stayed "still working" past the limit.
        /// </returns>
        /// <remarks>
        /// Steps 1 to 7 of "An exchange, step by step" in Docs/comms-layer-design.md, section 2.3.
        /// What is left in the queue from the last exchange is checked against it and logged, then
        /// the queue is cleared. A request goes out a second time when no reply came within
        /// <paramref name="maxTimeouts"/> windows, or a CAN reply broke part way, as the retired
        /// <c>Query</c> did; a debug line names a command the table says is not safe to
        /// send twice.
        /// </remarks>
        public async Task<Response<T>> Request<T>(
            Message request,
            Func<Message, Response<T>> decode,
            CancellationToken cancellationToken,
            int maxTimeouts = DefaultMaxTimeouts,
            bool keepAliveWhileWaiting = false,
            Func<Message, Predicate<Message>>? accept = null,
            int sends = MaxSends,
            bool clearInterface = true,
            TimeSpan? waitFor = null)
        {
            try
            {
                await this.exchangeGate.WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return Response.Create(ResponseStatus.Cancelled, default(T)!);
            }

            try
            {
                this.CheckLeftovers();
                if (clearInterface)
                {
                    this.device.ClearMessageBuffer();
                }

                CommandDefinition? command = this.BeginRequest(request);

                // The rule is removed however the exchange ends.
                using (this.ExpectRepliesTo(request, accept))
                {
                    return await this.RunExchange(request, command, decode, cancellationToken, Math.Max(1, maxTimeouts), Math.Max(1, sends), keepAliveWhileWaiting, waitFor);
                }
            }
            finally
            {
                this.exchangeGate.Release();
            }
        }

        private async Task<Response<T>> RunExchange<T>(
            Message request,
            CommandDefinition? command,
            Func<Message, Response<T>> decode,
            CancellationToken cancellationToken,
            int maxTimeouts,
            int sends,
            bool keepAliveWhileWaiting,
            TimeSpan? waitFor)
        {
            // The check cannot follow a request too short to have a service byte, or a send that
            // gets no reply; for those the decoder decides, as parsers did before step 5.
            bool decoderDecides = command == null || command.Reply == ReplyKind.None;
            string name = CommandName(command);
            ReplyPlan plan = this.PlanFor(request);
            bool sent = false;
            int pendings = 0;

            for (int send = 1; send <= sends; send++)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    return Response.Create(ResponseStatus.Cancelled, default(T)!);
                }

                if (send > 1 && sent && command != null && !command.ResendSafe)
                {
                    this.logger.AddDebugMessage($"{ExchangeCheckLogPrefix}{name}: sending it again, though the table says a resend is not safe.");
                }

                await this.KeepAliveIfDue();
                bool wentOut = await this.device.SendMessage(request, plan);
                this.sentSinceKeepAlive = true;
                if (!wentOut)
                {
                    this.logger.AddDebugMessage("Send failed. Attempt #" + send.ToString());
                    continue;
                }

                sent = true;
                int timeouts = 0;
                int reads = 0;
                Stopwatch? waited = waitFor.HasValue ? Stopwatch.StartNew() : null;
                while (waited == null ? reads < MaxReadsPerSend : waited.Elapsed < waitFor!.Value)
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        return Response.Create(ResponseStatus.Cancelled, default(T)!);
                    }

                    Message message = await this.device.ReceiveMessage();
                    reads++;
                    if (message == null)
                    {
                        if (this.device.LastReceiveLost)
                        {
                            // The reply broke part way and the module has stopped sending it, so
                            // nothing more will come: ask again now, as a timeout would after waiting.
                            this.logger.AddDebugMessage("Reply lost part way. Sending the request again. Attempt #" + send.ToString());
                            break;
                        }

                        if (waited != null)
                        {
                            // Waiting by time: an empty window, or a read that came back early with
                            // part of a frame, is not the end.
                            await Task.Delay(5);
                            continue;
                        }

                        if (++timeouts >= maxTimeouts)
                        {
                            this.logger.AddDebugMessage($"Receive timed out. Attempt #{send}, Timeout #{timeouts}.");
                            break;
                        }

                        if (keepAliveWhileWaiting)
                        {
                            await this.SendKeepAlive();
                        }

                        continue;
                    }

                    if (decoderDecides)
                    {
                        Response<T> parsed = decode(message);
                        if (parsed.Status == ResponseStatus.Success || parsed.Status == ResponseStatus.Error)
                        {
                            return parsed;
                        }

                        this.logger.AddDebugMessage($"Received an unexpected response, status {parsed.Status}.");
                        continue;
                    }

                    ExchangeVerdict verdict;
                    byte code;
                    lock (this.exchangeCheck)
                    {
                        verdict = this.exchangeCheck.Classify(message, out code);
                    }

                    switch (verdict)
                    {
                        case ExchangeVerdict.Positive:
                            Response<T> reply = decode(message);
                            if (!DecoderRejected(reply.Status))
                            {
                                return reply;
                            }

                            lock (this.exchangeCheck)
                            {
                                this.exchangeCheck.RejectLast();
                            }

                            this.logger.AddDebugMessage(
                                $"{ExchangeCheckLogPrefix}{name}: the table takes {Describe(message)} as the reply, but the decoder says {reply.Status}; reading on.");
                            break;

                        case ExchangeVerdict.Refused:
                            this.logger.AddDebugMessage($"{name} refused, code {code:X2}.");
                            Response<T> refusal = decode(message);
                            return DecoderRejected(refusal.Status)
                                ? Response.Create(ResponseStatus.Refused, default(T)!)
                                : refusal;

                        case ExchangeVerdict.StillWorking:
                            if (++pendings > MaxResponsePending)
                            {
                                this.logger.AddDebugMessage("Response pending limit reached; giving up the wait.");
                                return Response.Create(ResponseStatus.Error, default(T)!);
                            }

                            // A fresh receive window, not counted against the reads.
                            reads--;
                            this.logger.AddDebugMessage("Response pending (7F..78); waiting for the final response.");
                            break;

                        case ExchangeVerdict.SequenceStep:
                            break;

                        default:
                            this.logger.AddDebugMessage($"Dropped {Describe(message)}: {verdict}, waiting for the {name} reply.");
                            break;
                    }
                }

                if (waited != null && waited.Elapsed >= waitFor!.Value)
                {
                    this.logger.AddDebugMessage($"No {name} reply within {(int)waitFor.Value.TotalMilliseconds} ms. Attempt #{send}.");
                }
            }

            return Response.Create(sent ? ResponseStatus.Timeout : ResponseStatus.Error, default(T)!);
        }

        /// <summary>
        /// The most messages a collecting request reads, unless the caller says otherwise: a bound
        /// for a module that never stops answering.
        /// </summary>
        public const int DefaultMaxCollectReads = 300;

        /// <summary>
        /// Send a command that several replies answer, and collect them until the bus is quiet: a
        /// broadcast that every module answers (the AllUntilQuiet reply kind), or a module that sends
        /// a list one message at a time. Sent once. The exchange check drops what is not a reply or a
        /// refusal; the rest go to <paramref name="decode"/>, in order.
        /// </summary>
        /// <param name="request">The command.</param>
        /// <param name="decode">
        /// Reads one reply or refusal. When it answers <see cref="ResponseStatus.UnexpectedResponse"/>
        /// or <see cref="ResponseStatus.Truncated"/> the message is read past; a refusal it does not
        /// read is collected as <see cref="ResponseStatus.Refused"/>.
        /// </param>
        /// <param name="cancellationToken">Ends the collection with <see cref="ResponseStatus.Cancelled"/>.</param>
        /// <param name="isLast">True for a reply after which nothing more is wanted: a list's end, or a refusal.</param>
        /// <param name="timeLimit">Stop collecting after this long, quiet or not.</param>
        /// <param name="maxReads">The most messages read, dropped ones included.</param>
        /// <param name="afterSend">Run once the request is out, before the first receive: a tool present that helps an ELM interface pick up the replies.</param>
        /// <param name="afterEach">Run after each reply is collected.</param>
        /// <param name="afterDropped">Run after a message that is not a reply is dropped.</param>
        /// <param name="clearInterface">As for <see cref="Request{T}"/>.</param>
        /// <returns>
        /// <see cref="ResponseStatus.Success"/> with the replies, none when nothing answered;
        /// <see cref="ResponseStatus.Cancelled"/> with those collected so far; or
        /// <see cref="ResponseStatus.Error"/> when the request could not be sent.
        /// </returns>
        /// <remarks>
        /// One receive window with nothing ends the collection: the device's timeout for its current
        /// <see cref="TimeoutScenario"/>. The address rule comes from the command table: replies from
        /// any module when the command is functional or broadcast, else from the module asked.
        /// </remarks>
        public async Task<Response<IReadOnlyList<Response<T>>>> RequestAll<T>(
            Message request,
            Func<Message, Response<T>> decode,
            CancellationToken cancellationToken,
            Func<Response<T>, bool>? isLast = null,
            TimeSpan? timeLimit = null,
            int maxReads = DefaultMaxCollectReads,
            Func<Task>? afterSend = null,
            Func<Response<T>, Task>? afterEach = null,
            Func<Task>? afterDropped = null,
            bool clearInterface = true)
        {
            List<Response<T>> replies = new List<Response<T>>();
            try
            {
                await this.exchangeGate.WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return Response.Create(ResponseStatus.Cancelled, (IReadOnlyList<Response<T>>)replies);
            }

            try
            {
                this.CheckLeftovers();
                if (clearInterface)
                {
                    this.device.ClearMessageBuffer();
                }

                CommandDefinition? command = this.BeginRequest(request);
                Func<Message, Predicate<Message>>? rule = command != null && command.From == ReplyFrom.Any
                    ? AcceptEveryMessage
                    : null;

                using (this.ExpectRepliesTo(request, rule))
                {
                    ResponseStatus status = await this.CollectReplies(
                        request, command, decode, replies, cancellationToken, isLast, timeLimit, maxReads, afterSend, afterEach, afterDropped);
                    return Response.Create(status, (IReadOnlyList<Response<T>>)replies);
                }
            }
            finally
            {
                this.exchangeGate.Release();
            }
        }

        /// <summary>
        /// The address rule for a reply from any module: everything the interface passes.
        /// </summary>
        private static readonly Func<Message, Predicate<Message>> AcceptEveryMessage = _ => (message => true);

        private async Task<ResponseStatus> CollectReplies<T>(
            Message request,
            CommandDefinition? command,
            Func<Message, Response<T>> decode,
            List<Response<T>> replies,
            CancellationToken cancellationToken,
            Func<Response<T>, bool>? isLast,
            TimeSpan? timeLimit,
            int maxReads,
            Func<Task>? afterSend,
            Func<Response<T>, Task>? afterEach,
            Func<Task>? afterDropped)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return ResponseStatus.Cancelled;
            }

            await this.KeepAliveIfDue();
            bool wentOut = await this.device.SendMessage(request, this.PlanFor(request));
            this.sentSinceKeepAlive = true;
            if (!wentOut)
            {
                this.logger.AddDebugMessage("Send failed.");
                return ResponseStatus.Error;
            }

            if (afterSend != null)
            {
                await afterSend();
            }

            // As for a single reply, the decoder decides for a request the check cannot follow.
            bool decoderDecides = command == null || command.Reply == ReplyKind.None;
            string name = CommandName(command);
            Stopwatch clock = Stopwatch.StartNew();
            int pendings = 0;
            int reads = 0;
            while (reads < maxReads)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    return ResponseStatus.Cancelled;
                }

                if (timeLimit.HasValue && clock.Elapsed >= timeLimit.Value)
                {
                    break;
                }

                Message message = await this.device.ReceiveMessage();
                if (message == null)
                {
                    break;
                }

                reads++;
                ExchangeVerdict verdict = ExchangeVerdict.Positive;
                byte code = 0;
                if (!decoderDecides)
                {
                    lock (this.exchangeCheck)
                    {
                        verdict = this.exchangeCheck.Classify(message, out code);
                    }
                }

                switch (verdict)
                {
                    case ExchangeVerdict.Positive:
                    case ExchangeVerdict.Refused:
                        Response<T> reply = decode(message);
                        if (DecoderRejected(reply.Status))
                        {
                            if (verdict == ExchangeVerdict.Positive)
                            {
                                if (!decoderDecides)
                                {
                                    lock (this.exchangeCheck)
                                    {
                                        this.exchangeCheck.RejectLast();
                                    }
                                }

                                this.logger.AddDebugMessage($"Read past {Describe(message)}: {reply.Status}, collecting the {name} replies.");
                                if (afterDropped != null)
                                {
                                    await afterDropped();
                                }

                                break;
                            }

                            reply = Response.Create(ResponseStatus.Refused, default(T)!);
                        }

                        if (verdict == ExchangeVerdict.Refused)
                        {
                            this.logger.AddDebugMessage($"{name} refused, code {code:X2}.");
                        }

                        replies.Add(reply);
                        if (afterEach != null)
                        {
                            await afterEach(reply);
                        }

                        if (isLast != null && isLast(reply))
                        {
                            return ResponseStatus.Success;
                        }

                        break;

                    case ExchangeVerdict.StillWorking:
                        if (++pendings > MaxResponsePending)
                        {
                            this.logger.AddDebugMessage("Response pending limit reached; giving up the wait.");
                            return ResponseStatus.Success;
                        }

                        reads--;
                        this.logger.AddDebugMessage("Response pending (7F..78); waiting for the final response.");
                        break;

                    case ExchangeVerdict.SequenceStep:
                        break;

                    default:
                        this.logger.AddDebugMessage($"Dropped {Describe(message)}: {verdict}, collecting the {name} replies.");
                        if (afterDropped != null)
                        {
                            await afterDropped();
                        }

                        break;
                }
            }

            return ResponseStatus.Success;
        }

        /// <summary>
        /// True when the decoder could not read the message as the reply.
        /// </summary>
        private static bool DecoderRejected(ResponseStatus status)
            => status == ResponseStatus.UnexpectedResponse || status == ResponseStatus.Truncated;

        // ---- Streams, sends and the explorer's exchange (step 8) ----

        /// <summary>
        /// The most messages <see cref="ReadRow{T}"/> reads for one row, unless the caller says
        /// otherwise: as many as the logging loop read before step 8.
        /// </summary>
        public const int DefaultMaxRowReads = 4;

        // Messages the row reads dropped since the stream in flight started: other traffic, and rows
        // the decoder could not read. Touched only while holding the gate.
        private int droppedDuringStream;

        /// <summary>
        /// Start a stream, or ask for one batch of rows: send a command whose replies are rows (the
        /// Stream reply kind, VPW <c>2A</c>). The rows come out of <see cref="ReadRow{T}"/> until
        /// <see cref="StopStream"/> halts the stream or the next request ends it.
        /// </summary>
        /// <returns>False when the command could not be sent, or the wait for the gate was cancelled.</returns>
        /// <remarks>
        /// Through the gate. What is left in the queue is checked against the exchange before, as for
        /// a request. The interface's own buffer is not emptied: the raw send this replaced did not
        /// empty it. A second start, such as the second streaming rate, follows the first, and the
        /// rows of either are rows.
        /// </remarks>
        public async Task<bool> StartStream(Message request, CancellationToken cancellationToken = default)
        {
            if (!await this.TakeGate(cancellationToken))
            {
                return false;
            }

            try
            {
                this.CheckLeftovers();
                this.ReportDroppedDuringStream();
                CommandDefinition? command = this.BeginRequest(request);
                if (command != null && command.Reply != ReplyKind.Stream)
                {
                    this.logger.AddDebugMessage(
                        $"{ExchangeCheckLogPrefix}{CommandName(command)} was started as a stream, but the table gives it {command.Reply} replies.");
                }

                return await this.SendThroughCore(request);
            }
            finally
            {
                this.exchangeGate.Release();
            }
        }

        /// <summary>
        /// Take the next row of the stream in flight: the next message the exchange check takes as a
        /// reply to it that <paramref name="decode"/> can read.
        /// </summary>
        /// <param name="decode">
        /// Reads a row. A row it answers <see cref="ResponseStatus.UnexpectedResponse"/> or
        /// <see cref="ResponseStatus.Truncated"/> to is read past.
        /// </param>
        /// <param name="cancellationToken">Ends the wait with <see cref="ResponseStatus.Cancelled"/>.</param>
        /// <param name="maxReads">
        /// The most messages read for this row: refusals, rows the decoder cannot read and other
        /// traffic included.
        /// </param>
        /// <param name="refusalEnds">
        /// Given a refusal's code, true when it means no rows will come, which ends the read with
        /// <see cref="ResponseStatus.Refused"/>. Without it every refusal is read past.
        /// </param>
        /// <returns>
        /// The decoder's result for the row; <see cref="ResponseStatus.Timeout"/> when a receive
        /// window passed with nothing, or <paramref name="maxReads"/> messages were not rows;
        /// <see cref="ResponseStatus.Refused"/> for a refusal <paramref name="refusalEnds"/> says
        /// ends the stream; <see cref="ResponseStatus.Cancelled"/>.
        /// </returns>
        /// <remarks>
        /// Through the gate, one row at a time, so a request between two rows never reads a row as
        /// its reply, and a row read never takes a request's reply. A refusal is logged and read
        /// past: a PCM refuses each streaming rate it is asked for and streams anyway. Other traffic
        /// is dropped and counted, and the count is logged when the stream stops or the next one
        /// starts: a stream can run for hours. No address rule is in force, as before step 8: rows
        /// arrive between row reads, when no exchange holds a rule.
        /// </remarks>
        public async Task<Response<T>> ReadRow<T>(
            Func<Message, Response<T>> decode,
            CancellationToken cancellationToken,
            int maxReads = DefaultMaxRowReads,
            Func<byte, bool>? refusalEnds = null)
        {
            if (!await this.TakeGate(cancellationToken))
            {
                return Response.Create(ResponseStatus.Cancelled, default(T)!);
            }

            try
            {
                for (int reads = 0; reads < maxReads; reads++)
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        return Response.Create(ResponseStatus.Cancelled, default(T)!);
                    }

                    Message message = await this.device.ReceiveMessage();
                    if (message == null)
                    {
                        return Response.Create(ResponseStatus.Timeout, default(T)!);
                    }

                    ExchangeVerdict verdict;
                    byte code;
                    string name;
                    lock (this.exchangeCheck)
                    {
                        verdict = this.exchangeCheck.Classify(message, out code);
                        name = CommandName(this.exchangeCheck.Command);
                    }

                    if (verdict == ExchangeVerdict.Positive)
                    {
                        Response<T> row = decode(message);
                        if (!DecoderRejected(row.Status))
                        {
                            return row;
                        }
                    }
                    else if (verdict == ExchangeVerdict.Refused)
                    {
                        this.logger.AddDebugMessage($"{name} refused, code {code:X2}.");
                        if (refusalEnds != null && refusalEnds(code))
                        {
                            return Response.Create(ResponseStatus.Refused, default(T)!);
                        }

                        continue;
                    }

                    this.droppedDuringStream++;
                }

                return Response.Create(ResponseStatus.Timeout, default(T)!);
            }
            finally
            {
                this.exchangeGate.Release();
            }
        }

        /// <summary>
        /// Halt the stream: send the halt, which gets no reply, then empty the queue of the rows
        /// still on their way.
        /// </summary>
        /// <returns>False when the halt could not be sent.</returns>
        /// <remarks>
        /// Through the gate. With no reply to wait for, the stream stays the exchange in flight, so a
        /// row that arrives after the queue is emptied is logged by the next request as left over
        /// from the stream.
        /// </remarks>
        public async Task<bool> StopStream(Message halt)
        {
            await this.exchangeGate.WaitAsync();
            try
            {
                this.BeginRequest(halt);
                bool sent = await this.SendThroughCore(halt);
                this.device.ClearMessageQueue();
                this.ReportDroppedDuringStream();
                return sent;
            }
            finally
            {
                this.exchangeGate.Release();
            }
        }

        /// <summary>
        /// Send a command whose replies nobody reads, between exchanges: the data logger's present
        /// notification between rows.
        /// </summary>
        /// <returns>False when the command could not be sent.</returns>
        /// <remarks>
        /// Through the gate, so it never goes out in the middle of an exchange. The check still sees
        /// the command: one that gets no reply (tool present) leaves the exchange in flight as it
        /// was, so a stream's rows are still its rows.
        /// </remarks>
        public async Task<bool> Send(Message message)
        {
            await this.exchangeGate.WaitAsync();
            try
            {
                this.BeginRequest(message);
                return await this.SendThroughCore(message);
            }
            finally
            {
                this.exchangeGate.Release();
            }
        }

        /// <summary>
        /// Send bytes someone typed and hand back everything heard until a receive window with
        /// nothing: an exploring tool's exchange (VpwExplorer). Nothing is dropped; the debug log
        /// names each message the exchange check would have dropped.
        /// </summary>
        /// <param name="message">The bytes to send, header included.</param>
        /// <param name="maxReads">The most messages collected: a bound for a bus that never stops talking.</param>
        /// <returns>What was heard, in order; nothing when the send failed.</returns>
        /// <remarks>
        /// Through the gate. The command is looked up in the table by its bytes, for its reply plan
        /// and the check; one the table does not have gets the generic rule and a debug line. No
        /// address rule is set: the tool shows what the interface passes. What was left in the queue
        /// is checked and logged as before a request, rather than shown as the reply.
        /// </remarks>
        public async Task<IReadOnlyList<Message>> Raw(Message message, int maxReads = DefaultMaxCollectReads)
        {
            List<Message> heard = new List<Message>();
            await this.exchangeGate.WaitAsync();
            try
            {
                this.CheckLeftovers();
                this.BeginRequest(message);
                if (!await this.SendThroughCore(message))
                {
                    return heard;
                }

                while (heard.Count < maxReads)
                {
                    Message received = await this.device.ReceiveMessage();
                    if (received == null)
                    {
                        break;
                    }

                    heard.Add(received);
                    lock (this.exchangeCheck)
                    {
                        ExchangeVerdict verdict = this.exchangeCheck.Classify(received, out byte code);
                        if (verdict == ExchangeVerdict.Late || verdict == ExchangeVerdict.Other || verdict == ExchangeVerdict.NoExchange)
                        {
                            this.logger.AddDebugMessage(
                                $"{ExchangeCheckLogPrefix}{CommandName(this.exchangeCheck.Command)}: the table would drop {Describe(received)} ({DescribeVerdict(verdict, code)}).");
                        }
                    }
                }

                return heard;
            }
            finally
            {
                this.exchangeGate.Release();
            }
        }

        /// <summary>
        /// Wait for the gate. False when the wait was cancelled.
        /// </summary>
        private async Task<bool> TakeGate(CancellationToken cancellationToken)
        {
            try
            {
                await this.exchangeGate.WaitAsync(cancellationToken);
                return true;
            }
            catch (OperationCanceledException)
            {
                return false;
            }
        }

        /// <summary>
        /// A send from the core's own calls, holding the gate: the keep-alive first when it is due,
        /// then the message with its reply plan.
        /// </summary>
        private async Task<bool> SendThroughCore(Message message)
        {
            await this.KeepAliveIfDue();
            bool sent = await this.device.SendMessage(message, this.PlanFor(message));
            this.sentSinceKeepAlive = true;
            if (!sent)
            {
                this.logger.AddDebugMessage("Send failed.");
            }

            return sent;
        }

        private void ReportDroppedDuringStream()
        {
            if (this.droppedDuringStream > 0)
            {
                this.logger.AddDebugMessage(
                    $"Dropped {this.droppedDuringStream} message(s) during the stream: other traffic, or rows that could not be read.");
                this.droppedDuringStream = 0;
            }
        }

        /// <summary>
        /// Check what is left in the queue against the exchange before this one, and log it. A late
        /// reply to a request that timed out shows up here.
        /// </summary>
        private void CheckLeftovers()
        {
            Message[] leftovers = this.device.TakeQueued();
            lock (this.exchangeCheck)
            {
                this.FlushUnjudged();
                if (leftovers.Length == 0 || this.monitoring)
                {
                    return;
                }

                string name = CommandName(this.exchangeCheck.Command);
                int others = 0;
                foreach (Message message in leftovers)
                {
                    ExchangeVerdict verdict = this.exchangeCheck.Classify(message, out byte code);
                    if (verdict == ExchangeVerdict.Other || verdict == ExchangeVerdict.NoExchange)
                    {
                        others++;
                        continue;
                    }

                    this.logger.AddDebugMessage($"Left over from the {name} exchange: {Describe(message)} ({DescribeVerdict(verdict, code)}).");
                }

                if (others > 0)
                {
                    this.logger.AddDebugMessage($"{others} other message(s) left over from before this request.");
                }
            }
        }

        /// <summary>
        /// A request is going out through <see cref="Request{T}"/>: it becomes the exchange in flight.
        /// </summary>
        private CommandDefinition? BeginRequest(Message request)
        {
            lock (this.exchangeCheck)
            {
                Framing framing = this.ActiveFraming;
                (CommandDefinition? command, bool known) = this.exchangeCheck.Begin(framing, this.ActiveCommands, request);
                if (command != null && !known)
                {
                    this.LogUnknownCommand(framing, request);
                }

                return command;
            }
        }

        /// <inheritdoc cref="Device.LastReceiveLost"/>
        public bool LastReceiveLost => this.device.LastReceiveLost;

        /// <inheritdoc cref="Device.ClearMessageQueue"/>
        public void ClearMessageQueue() => this.device.ClearMessageQueue();

        /// <summary>
        /// Set the address rule for one exchange: which received messages belong to it. The device
        /// drops everything else as it arrives, and counts it. Dispose the returned scope when the
        /// exchange ends, however it ends.
        /// </summary>
        /// <param name="request">The request the exchange sends.</param>
        /// <param name="rule">
        /// A rule of the exchange's own, given the request: broadcast replies, or the CAN reply kinds.
        /// Null for the default: replies addressed to the tool from the module asked
        /// (<see cref="MessageFilters.RepliesFrom"/>).
        /// </param>
        /// <remarks>
        /// Scopes nest; the innermost one is in force.
        /// </remarks>
        public IDisposable ExpectRepliesTo(Message request, Func<Message, Predicate<Message>>? rule = null)
        {
            Predicate<Message> accept = rule != null ? rule(request) : MessageFilters.RepliesFrom(request);
            return this.device.FilterInbound(accept);
        }

        /// <summary>
        /// Listen for a broadcast a module sends unasked, such as the programming request of a PCM
        /// that cannot run (recovery detection). Returns the byte after the mode, or null when none
        /// came.
        /// </summary>
        /// <remarks>
        /// Through the gate, so no request's address rule is in force while it listens and it never
        /// takes a reply meant for an exchange. How to listen is the interface's
        /// (<see cref="Device.ReadBroadcastState"/>): most read one receive window, an ELM interface
        /// watches the bus in its own monitor mode, and some cannot hear the broadcast at all. The
        /// exchange in flight is unchanged, since the listen asks nothing.
        /// </remarks>
        public async Task<byte?> ReadBroadcastState(byte command)
        {
            await this.exchangeGate.WaitAsync();
            try
            {
                this.FlushUnjudged();
                return await this.device.ReadBroadcastState(command);
            }
            finally
            {
                this.exchangeGate.Release();
            }
        }

        // ---- Keep-alive ----

        // Whether the command sets have switched keep-alive on.
        private volatile bool keepAliveOn;

        // When the last keep-alive went out, on keepAliveClock; null before the first.
        private TimeSpan? lastKeepAlive;

        // True once anything else has gone out since the last keep-alive.
        private volatile bool sentSinceKeepAlive = true;

        private readonly Stopwatch keepAliveClock = Stopwatch.StartNew();

        /// <summary>
        /// How long the bus may go without a keep-alive while keep-alive is on: 2 seconds, as the
        /// tool-present notifier had it. Modules drop out of a diagnostic state after 5.
        /// </summary>
        public TimeSpan KeepAliveInterval { get; set; } = TimeSpan.FromSeconds(2);

        /// <summary>
        /// True while the command sets want the module's diagnostic state kept: from an unlock or
        /// the start of a kernel session until the kernel exits (VPW), or through a brute force (CAN).
        /// </summary>
        public bool KeepAliveOn => this.keepAliveOn;

        /// <summary>
        /// Keep the modules' diagnostic state alive: from now on a keep-alive goes out before any
        /// send through the core once <see cref="KeepAliveInterval"/> has passed since the last.
        /// </summary>
        /// <remarks>
        /// Checked as the operation talks to the core, not on a timer: see the step 6 notes in
        /// Docs/comms-layer-design.md, section 2.3. Switching to the other bus switches it off.
        /// </remarks>
        public void StartKeepAlive()
        {
            if (!this.keepAliveOn)
            {
                this.keepAliveOn = true;
                this.logger.AddDebugMessage("Keep-alive on.");
            }
        }

        /// <summary>
        /// Stop sending keep-alives on the operation's behalf.
        /// </summary>
        public void StopKeepAlive()
        {
            if (this.keepAliveOn)
            {
                this.keepAliveOn = false;
                this.logger.AddDebugMessage("Keep-alive off.");
            }
        }

        /// <summary>
        /// True when the interface sends long frames slowly: it cannot switch VPW to 4x, and it
        /// takes frames over 600 bytes. One such frame can take most of the 2 seconds, so the
        /// keep-alive goes before every send, as the tool-present notifier did for these interfaces
        /// (the ScanTool LX, MX and SX) since 2019.
        /// </summary>
        private bool SendsLongFramesSlowly
            => !this.device.Supports4X && (this.device.MaxFlashWriteSendSize > 600 || this.device.MaxReceiveSize > 600);

        /// <summary>
        /// Send the keep-alive now, due or not: VPW tool present to every module, or CAN tester
        /// present to the module asked. For the few places that need one at a set point: the VPW
        /// read kernel between blocks, after the bus is silenced, around the 4x switch.
        /// </summary>
        /// <remarks>
        /// It gets no reply (on CAN the module's reply is dropped by the next exchange's check), so
        /// it goes out with <see cref="ReplyPlan.None"/>, and an ELM interface does not wait. It goes
        /// straight to the device without the gate, as tool presents always have: the exchange
        /// callbacks that send one run while their request holds the gate.
        /// </remarks>
        public async Task<bool> SendKeepAlive()
        {
            bool vpw = this.bus == BusProtocol.VPW;
            this.logger.AddDebugMessage(vpw ? "Sending 'test device present' notification." : "Sending tester present.");
            Message message = vpw ? this.VPW.CreateTestDevicePresentNotification() : this.GMLAN.CreateTesterPresentRequest();
            this.ShadowSend(message);
            bool sent = await this.device.SendMessage(message, ReplyPlan.None);
            this.lastKeepAlive = this.keepAliveClock.Elapsed;
            this.sentSinceKeepAlive = false;
            return sent;
        }

        /// <summary>
        /// Send the keep-alive when keep-alive is on and it is due. Every send through the core does
        /// this first; a caller that must pause between the keep-alive and its next send (the VPW
        /// kernel upload) calls it before the pause.
        /// </summary>
        public Task SendKeepAliveIfDue() => this.KeepAliveIfDue();

        /// <summary>
        /// Before a send through the core: send the keep-alive first when keep-alive is on and it
        /// is due.
        /// </summary>
        private async Task KeepAliveIfDue()
        {
            if (!this.keepAliveOn || !this.sentSinceKeepAlive)
            {
                return;
            }

            TimeSpan interval = this.SendsLongFramesSlowly ? TimeSpan.Zero : this.KeepAliveInterval;
            if (this.lastKeepAlive.HasValue && this.keepAliveClock.Elapsed - this.lastKeepAlive.Value < interval)
            {
                return;
            }

            await this.SendKeepAlive();
        }

        // ---- The interface's own commands ----

        /// <inheritdoc cref="Device.Initialize"/>
        public Task<bool> Initialize() => this.device.Initialize();

        /// <inheritdoc cref="Device.SetTimeout"/>
        public Task<TimeoutScenario> SetTimeout(TimeoutScenario scenario) => this.device.SetTimeout(scenario);

        /// <inheritdoc cref="Device.SetProtocol"/>
        public async Task<bool> SetProtocol(BusProtocol protocol)
        {
            bool switched = await this.device.SetProtocol(protocol);
            if (switched)
            {
                bool changed;
                lock (this.exchangeCheck)
                {
                    changed = this.bus != protocol;
                    this.bus = protocol;
                    this.ResetShadow(this.monitoring);
                }

                // The diagnostic state belonged to the other bus.
                if (changed)
                {
                    this.StopKeepAlive();
                }
            }

            return switched;
        }

        /// <inheritdoc cref="Device.SetVPWSpeed"/>
        public Task<bool> SetVPWSpeed(VPWSpeed newSpeed) => this.device.SetVPWSpeed(newSpeed);

        /// <inheritdoc cref="Device.SetBusFilters"/>
        public Task<bool> SetBusFilters(IReadOnlyList<BusFilter> filters) => this.device.SetBusFilters(filters);

        /// <inheritdoc cref="Device.RestoreBusFilters"/>
        public Task<bool> RestoreBusFilters() => this.device.RestoreBusFilters();

        // True from a monitor's start until EndMonitor: the monitor holds the gate.
        private volatile bool monitorHoldsGate;

        /// <summary>
        /// Put the interface into monitor mode, to hear everything on <paramref name="protocol"/>
        /// (<see cref="Device.BeginMonitor"/>). The messages come out of <see cref="Listen"/>, or
        /// <see cref="ReceiveCanFrame"/> for raw CAN frames.
        /// </summary>
        /// <returns>False when the interface cannot monitor that bus.</returns>
        /// <remarks>
        /// Holds the gate until <see cref="EndMonitor"/>: a monitor has the bus to itself, so a
        /// request waits for it to end rather than running with the monitor's filters. Asking again
        /// while a monitor runs, as the VPW monitor does after a speed change put the normal filters
        /// back, sets monitor mode again without taking the gate twice.
        /// </remarks>
        public async Task<bool> BeginMonitor(BusProtocol protocol)
        {
            bool alreadyHeld = this.monitorHoldsGate;
            if (!alreadyHeld)
            {
                await this.exchangeGate.WaitAsync();
            }

            bool started = false;
            try
            {
                this.FlushUnjudged();
                started = await this.device.BeginMonitor(protocol);
                if (started)
                {
                    this.monitorHoldsGate = true;
                    this.ResetShadow(monitoring: true);
                }

                return started;
            }
            finally
            {
                if (!started && !alreadyHeld)
                {
                    this.exchangeGate.Release();
                }
            }
        }

        /// <summary>
        /// Leave monitor mode (<see cref="Device.EndMonitor"/>) and give the gate back.
        /// </summary>
        public async Task EndMonitor()
        {
            bool held = this.monitorHoldsGate;
            this.monitorHoldsGate = false;
            this.ResetShadow(monitoring: false);
            try
            {
                await this.device.EndMonitor();
            }
            finally
            {
                if (held)
                {
                    this.exchangeGate.Release();
                }
            }
        }

        /// <summary>
        /// The next message the monitor heard: everything the interface passes, unchecked, since a
        /// monitor has no exchange to check it against. Null when nothing arrived within the
        /// device's timeout, and at once when no monitor is running.
        /// </summary>
        public async Task<Message?> Listen()
        {
            if (!this.monitorHoldsGate)
            {
                return null;
            }

            return await this.device.ReceiveMessage();
        }

        /// <inheritdoc cref="Device.ReadDeviceVoltage"/>
        public Task<Response<double>> ReadDeviceVoltage() => this.device.ReadDeviceVoltage();

        // ---- Exchange check: the tables, and shadow mode on the raw path ----

        private Framing ActiveFraming => this.bus == BusProtocol.VPW ? PcmHacking.VPW.FramingRules : PcmHacking.GMLAN.FramingRules;

        private CommandTable ActiveCommands => this.bus == BusProtocol.VPW ? PcmHacking.VPW.Commands : PcmHacking.GMLAN.Commands;

        /// <summary>
        /// What the interface listens for after sending <paramref name="message"/>, from the table
        /// of the bus it goes out on. A request the table does not have is taken as one reply, as
        /// the exchange check takes it.
        /// </summary>
        public ReplyPlan PlanFor(Message message)
        {
            Framing framing = this.ActiveFraming;
            byte[] payload = framing.Payload(message);
            CommandDefinition command = (payload.Length > 0 ? this.ActiveCommands.Find(payload) : null)
                ?? CommandDefinition.Generic(payload.Length > 0 ? payload[0] : (byte)0);
            return command.PlanFor(payload, framing);
        }

        /// <summary>
        /// A request is going out: the check looks up its command. A request the table does not
        /// have is checked with the generic rule and named once in the log.
        /// </summary>
        private void ShadowSend(Message message)
        {
            lock (this.exchangeCheck)
            {
                if (this.monitoring)
                {
                    this.FlushUnjudged();
                    return;
                }

                Framing framing = this.ActiveFraming;
                (CommandDefinition? command, bool known) = this.exchangeCheck.Begin(framing, this.ActiveCommands, message);

                // Tool present and the like go out without ending the exchange in flight.
                if (command == null || command.Reply != ReplyKind.None)
                {
                    this.FlushUnjudged();
                }

                if (command != null && !known)
                {
                    this.LogUnknownCommand(framing, message);
                }
            }
        }

        private void LogUnknownCommand(Framing framing, Message message)
        {
            byte[] payload = framing.Payload(message);
            string key = framing.Bus + " " + payload.Take(2).ToArray().ToHex();
            if (this.unknownCommandsLogged.Add(key))
            {
                this.logger.AddDebugMessage($"{ExchangeCheckLogPrefix}no {framing.Bus} table entry for {Describe(message)}; checking its replies with the generic rule.");
            }
        }

        /// <summary>
        /// A message is going to a caller on the raw path: the check decides what it is, and keeps
        /// that until the caller's next receive, send or request.
        /// </summary>
        private void ShadowReceive(Message? message)
        {
            lock (this.exchangeCheck)
            {
                if (message == null || this.monitoring)
                {
                    return;
                }

                this.unjudged = message;
                this.unjudgedVerdict = this.exchangeCheck.Classify(message, out this.unjudgedCode);
                this.unjudgedCommand = this.exchangeCheck.Command;
            }
        }

        /// <summary>
        /// The caller took the last message on the raw path: it reads the device itself rather than
        /// through <see cref="Request{T}"/>. Log it when the check would have dropped it.
        /// </summary>
        private void FlushUnjudged()
        {
            lock (this.exchangeCheck)
            {
                Message? message = this.unjudged;
                if (message == null)
                {
                    return;
                }

                this.unjudged = null;
                ExchangeVerdict verdict = this.unjudgedVerdict;
                if (verdict == ExchangeVerdict.Late || verdict == ExchangeVerdict.Other || verdict == ExchangeVerdict.NoExchange)
                {
                    this.logger.AddDebugMessage(
                        $"{ExchangeCheckLogPrefix}{CommandName(this.unjudgedCommand)}: the table would drop {Describe(message)} ({DescribeVerdict(verdict, this.unjudgedCode)}); the caller read it itself.");
                }
            }
        }

        /// <summary>
        /// The exchanges in flight are over: the bus changed, or a monitor started or stopped.
        /// </summary>
        private void ResetShadow(bool monitoring)
        {
            lock (this.exchangeCheck)
            {
                this.FlushUnjudged();
                this.monitoring = monitoring;
                this.exchangeCheck.Reset();
            }
        }

        private static string CommandName(CommandDefinition? command) => command?.Name ?? "no request yet";

        private static string DescribeVerdict(ExchangeVerdict verdict, byte code)
            => verdict == ExchangeVerdict.Refused ? $"Refused (code {code:X2})" : verdict.ToString();

        /// <summary>
        /// A message in hex, cut short: a data block can run to thousands of bytes.
        /// </summary>
        private static string Describe(Message message)
        {
            byte[] bytes = message.GetBytes();
            const int shown = 12;
            return bytes.Length <= shown
                ? bytes.ToHex()
                : $"{bytes.Take(shown).ToArray().ToHex()} ... ({bytes.Length} bytes)";
        }

        /// <summary>
        /// Close the interface.
        /// </summary>
        public void Dispose()
        {
            this.device.Dispose();
        }
    }
}
