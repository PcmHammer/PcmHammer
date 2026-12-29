// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace PcmHacking
{
    /// <summary>
    /// What the code was doing when a timeout happened.
    /// </summary>
    public enum TimeoutScenario
    {
        Undefined = 0,
        Minimum,
        ReadProperty,
        ReadCrc,
        SendKernel,
        ReadMemoryBlock,
        EraseMemoryBlock,
        WriteMemoryBlock,
        DataLogging1,
        DataLogging2,
        DataLogging3,
        DataLogging4,
        DataLoggingStreaming,

        /// <summary>
        /// Short, fixed receive timeout (~500 ms) for probing whether a module is present on a
        /// bus during a scan. Long enough for a real ECU to answer, short enough that an empty
        /// bus is ruled out quickly. Devices must honor this so a multi-bus scan stays fast.
        /// </summary>
        Detect,

        Maximum,
    }

    /// <summary>
    /// Physical bus protocol the device communicates on.
    /// </summary>
    public enum BusProtocol
    {
        /// <summary>J1850 VPW (10.4 kbps standard, 41.6 kbps 4X).</summary>
        VPW,

        /// <summary>CAN at 500 kbaud on the standard OBD2 pins (ISO 15765-4).</summary>
        Can500k,
    }

    /// <summary>
    /// VPW can operate at two speeds. It is generally in standard (low speed) mode, but can switch to 4X (high speed).
    /// </summary>
    /// <remarks>
    /// High speed is better whend reading the entire contents of the PCM.
    /// Transitions to high speed must be negotiated, and any module that doesn't
    /// want to switch can force the bus to stay at standard speed. Annoying.
    /// </remarks>
    public enum VPWSpeed
    {
        /// <summary>
        /// 10.4 kpbs. This is the standard VPW speed.
        /// </summary>
        Standard,

        /// <summary>
        /// 41.2 kbps. This is the high VPW speed.
        /// </summary>
        FourX,
    }

    /// <summary>
    /// The Interface classes are responsible for commanding a hardware
    /// interface to send and receive VPW messages.
    /// 
    /// They use the IPort interface to communicate with the hardware.
    /// TODO: Move the IPort stuff into the SerialDevice class, since J2534 devices don't need it.
    /// </summary>
    /// <remarks>
    /// Since step 7 of Docs/comms-layer-design.md, what talks to the bus or sets the interface up for
    /// an exchange is <c>protected internal</c>: sending, receiving, the queue, the inbound filter,
    /// the timeout, the bus, the speed, monitor mode, the hardware filters and the interface's
    /// voltage. Only the protocol core (<see cref="Protocol"/>) calls them, and an application reaches
    /// them through it. What manages the interface's lifetime stays public: creating it,
    /// <see cref="Initialize"/>, <see cref="CheckDeviceConnection"/>, <see cref="Dispose()"/>, its
    /// name and its capabilities. A driver in another assembly (J2534) overrides these members as
    /// <c>protected</c>; the unit tests, a friend assembly, as <c>protected internal</c>.
    /// </remarks>
    public abstract class Device : IDisposable
    {
        /// <summary>
        /// Max transmit size.
        /// </summary>
        private int maxSendSize;

        /// <summary>
        /// Queue of messages received from the bus. Every access holds the queue's own lock, so a
        /// reader thread can fill it while the protocol core empties it.
        /// </summary>
        private readonly Queue<Message> queue = new Queue<Message>();

        /// <summary>
        /// Backing field for <see cref="DroppedMessageCount"/>, updated atomically.
        /// </summary>
        private long droppedMessageCount;

        /// <summary>
        /// Optional predicate deciding which received messages are "on-conversation"
        /// for the request/response exchange currently in progress. Null (the default,
        /// outside of a request) means accept every message, preserving legacy behavior.
        /// </summary>
        /// <remarks>
        /// Installed and removed via <see cref="FilterInbound"/> so that the filter's
        /// lifetime is exactly the exchange that set it: when the owning code stops
        /// trying (success, error, retry exhaustion, cancellation, or an exception) the
        /// scope is disposed and the filter is gone. A failed or aborted operation can
        /// never leave a stale filter behind to block the next one.
        /// </remarks>
        private volatile Predicate<Message>? inboundFilter;

        /// <summary>
        /// For the AllPro, we need to tell the interface how long to listen for incoming messages.
        /// For other devices this is not so critical, however I suspect it might still be useful to set serial-port timeouts.
        /// </summary>
        protected TimeoutScenario currentTimeoutScenario = TimeoutScenario.Undefined;

        /// <summary>
        /// Provides access to the Results and Debug panes.
        /// </summary>
        protected ILogger Logger { get; private set; }

        /// <summary>
        /// Maximum size of sent messages.
        /// </summary>
        /// <remarks>
        /// This is protected, not public, because consumers should use MaxKernelSendSize or MaxFlashWriteSendSize.
        /// </remarks>
        protected int MaxSendSize
        {
            get
            {
                return this.maxSendSize;
            }

            set
            {
                this.maxSendSize = value;
            }
        }

        /// <summary>
        /// Maximum packet size when sending the kernel.
        /// </summary>
        /// <remarks>
        /// For the P04 PCM, the kernel must be sent in a single message,
        /// so the constraint that we use for flash writing needs to be 
        /// ignored for that request.
        /// </remarks>
        public int MaxKernelSendSize
        {
            get
            {
                return this.maxSendSize;
            }
        }

        /// <summary>
        /// Maximum packet size when writing to flash memory.
        /// </summary>
        /// <remarks>
        /// This is smaller than the device's actual max send size, for 3 reasons:
        /// 1) P01/P59 kernels will currently crash with large writes.
        /// 2) Large packets are increasingly susceptible to noise corruption on the VPW bus.
        /// 3) Even on a clean VPW bus, the speed increases negligibly above 2kb.
        /// </remarks>
        public int MaxFlashWriteSendSize
        {
            get
            {
                return Math.Min(1024 + 12, this.maxSendSize);
            }
        }

        /// <summary>
        /// Maximum size of received messages.
        /// </summary>
        public int MaxReceiveSize { get; protected set; }

        /// <summary>
        /// Largest CAN payload (a single GMLAN/ISO-TP message) this device can transmit when uploading
        /// a kernel block. J2534 has no way to report a device's real buffer size, and known devices
        /// differ (e.g. some adapters cap at 2 KiB), so this defaults to a safe 2 KiB - a small kernel
        /// still uploads in one or two blocks. A device known to handle more can override it upward, and
        /// an interface with a smaller CAN buffer overrides it downward. Kept separate from
        /// <see cref="MaxSendSize"/>, which some devices set conservatively for other reasons (e.g. VPW /
        /// specific adapters) and does not reflect the real CAN ISO-TP capacity.
        /// </summary>
        public virtual int MaxCanKernelBlockSize => 2048;

        /// <summary>
        /// Indicates whether or not the device supports 4X speed.
        /// </summary>
        public bool Supports4X { get; protected set; }

        /// <summary>
        /// Physical buses this device can passively monitor (sniff all traffic). VPW by default;
        /// CAN-capable devices override to add Can500k. An empty list means no monitoring at all.
        /// </summary>
        public virtual IReadOnlyList<BusProtocol> MonitorableProtocols { get; } = new[] { BusProtocol.VPW };

        /// <summary>
        /// Battery voltage measured by the interface itself, if it can. Independent of the bus, so it
        /// works where the VPW voltage PID does not - on CAN, and while a kernel is running.
        /// Devices that cannot measure it return an error, which is the default.
        /// </summary>
        protected internal virtual Task<Response<double>> ReadDeviceVoltage()
        {
            return Task.FromResult(Response.Create(ResponseStatus.Refused, 0.0));
        }

        /// <summary>
        /// Indicates whether or no the device supports logging just one DPID.
        /// </summary>
        /// <remarks>
        /// ELM devices generally need at least two DPIDs to work. Apparently if
        /// there is only one DPID, it comes back from the PCM before the device 
        /// is ready to listen. So the device times out, and logging is broken.
        /// </remarks>
        public bool SupportsSingleDpidLogging { get; protected set; }

        /// <summary>
        /// Indicates whether or not the device supports stream data logging.
        /// </summary>
        /// <remarks>
        /// The default approach to logging uses one message from the app to request
        /// one row of data from the PCM.
        /// 
        /// The stream approach causes the PCM to send a continuous stream of data 
        /// after the inital "start logging" request, which allows it to send 
        /// 25%-50% more rows per second.
        /// </remarks>
        public bool SupportsStreamLogging { get; protected set; }

        /// <summary>
        /// Whether the device can take one row from a stream and stop listening there: how the slow
        /// logger logs a PCM that has no one-row request (the P08).
        /// </summary>
        /// <remarks>
        /// True for an interface that hears everything, and for one told how many replies to wait
        /// for (the ScanTool). An ELM that cannot be told (the AllPro) listens until the bus is
        /// quiet, which a running stream never is.
        /// </remarks>
        public virtual bool SupportsRowFromStream => true;

        /// <summary>
        /// Number of messages recevied so far.
        /// </summary>
        public int ReceivedMessageCount => this.CountQueued();

        /// <summary>
        /// Count of received messages dropped by an active inbound filter. Useful as a
        /// diagnostic of how much off-conversation bus traffic is being rejected
        /// (expected to be 0 on a quiet bench, non-zero in-car).
        /// </summary>
        public long DroppedMessageCount => Interlocked.Read(ref this.droppedMessageCount);

        /// <summary>
        /// Gets the number of messages waiting in the receive queue.
        /// </summary>
        /// <remarks>
        /// Probably only useful for debug messages.
        /// </remarks>
        protected int QueueSize => this.CountQueued();

        /// <summary>
        /// The number of messages waiting in the receive queue, read under the queue's lock.
        /// </summary>
        private int CountQueued()
        {
            lock (this.queue)
            {
                return this.queue.Count;
            }
        }

        /// <summary>
        /// Current speed of the VPW bus.
        /// </summary>
        protected VPWSpeed Speed { get; private set; }

        /// <summary>
        /// Enable Disable VPW 4x.
        /// </summary>
        public bool Enable4xReadWrite { get; set; }

        /// <summary>
        /// Constructor.
        /// </summary>
        public Device(ILogger logger)
        {
            this.Logger = logger;

            // These default values can be overwritten in derived classes.
            this.MaxSendSize = 100;
            this.MaxReceiveSize = 100;
            this.Supports4X = false;
            this.Speed = VPWSpeed.Standard;
        }

        /// <summary>
        /// Finalizer (invoked during garbage collection).
        /// </summary>
        ~Device()
        {
            this.Dispose(false);
        }

        /// <summary>
        /// Clean up anything allocated by this instane.
        /// </summary>
        public virtual void Dispose()
        {
            this.Dispose(true);
            GC.SuppressFinalize(this);
        }

        /// <summary>
        /// Make the device ready to communicate with the VPW bus.
        /// </summary>
        public abstract Task<bool> Initialize();

        /// <summary>
        /// Set the timeout period to wait for responses to incoming messages.
        /// </summary>
        protected internal abstract Task<TimeoutScenario> SetTimeout(TimeoutScenario scenario);

        /// <summary>
        /// Listen for a message the PCM sends unprompted, addressed to the tool. Used to catch the
        /// recovery prompt, where the PCM asks to be programmed.
        /// </summary>
        /// <returns>
        /// The byte following the command, or null when nothing was heard. That byte is the payload
        /// the caller is after, so "heard nothing" has to be distinct from "heard, value zero".
        /// </returns>
        protected internal abstract Task<byte?> ReadBroadcastState(byte command);

        /// <summary>
        /// Match a received frame against the broadcast this caller is listening for, returning the
        /// byte that follows the command. Shared by the devices that hand back parsed messages.
        /// </summary>
        protected static byte? MatchBroadcast(Message incoming, byte command)
        {
            byte[] received = incoming?.GetBytes() ?? Array.Empty<byte>();
            if (received.Length < 5
                || received[0] != Priority.Physical0
                || received[1] != DeviceId.Tool
                || received[2] != DeviceId.Pcm
                || received[3] != command)
            {
                return null;
            }

            return received[4];
        }

        public abstract string GetDeviceType();

        /// <summary>
        /// Use this as a check to see if the device is connected okay.
        /// </summary>
        /// <returns></returns>
        public abstract Task<bool> CheckDeviceConnection();

        /// <summary>
        /// Send a message.
        /// </summary>
        protected internal abstract Task<bool> SendMessage(Message message);

        /// <summary>
        /// Send a message, with what the core expects back. The core sends this way.
        /// </summary>
        /// <remarks>
        /// Only an interface that hears the bus just while one of its own commands runs needs the
        /// plan (the ScanTool's STPX takes it as <c>R:n</c>); the rest read all the time and send as
        /// <see cref="SendMessage(Message)"/> does.
        /// </remarks>
        protected internal virtual Task<bool> SendMessage(Message message, ReplyPlan plan) => this.SendMessage(message);

        /// <summary>
        /// Removes any messages that might be waiting in the incoming-message queue. Also clears the buffer.
        /// </summary>
        protected internal void ClearMessageQueue()
        {
            lock (this.queue)
            {
                this.queue.Clear();
                this.replyLost = false;
            }

            ClearMessageBuffer();
        }

        /// <summary>
        /// Take every message waiting in the queue, without reading the interface, and forget a reply
        /// lost part way. The protocol core checks what is left over from one exchange before it
        /// starts the next.
        /// </summary>
        internal Message[] TakeQueued()
        {
            lock (this.queue)
            {
                Message[] waiting = this.queue.ToArray();
                this.queue.Clear();
                this.replyLost = false;
                return waiting;
            }
        }

        /// <summary>
        /// Clears Serial port buffer or J2534 api buffer
        /// </summary>
        protected internal abstract void ClearMessageBuffer();


        /// <summary>
        /// Take the next received message, reading the interface first if none is waiting. Null
        /// when nothing arrived within the timeout.
        /// </summary>
        /// <remarks>
        /// Every message is returned as it is. Replies that mean "still working" (7F xx 78) are the
        /// protocol core's to recognise, in <see cref="Protocol.ReceiveMessage"/>.
        /// </remarks>
        protected internal async Task<Message> ReceiveMessage()
        {
            this.LastReceiveLost = false;
            if (this.readerTask != null)
            {
                return await this.WaitForQueuedMessage().ConfigureAwait(false);
            }

            if (this.CountQueued() == 0)
            {
                await this.Receive();
            }

            lock (this.queue)
            {
                return this.queue.Count > 0 ? this.queue.Dequeue() : null!;
            }
        }

        // ---- Background reader ----------------------------------------------------------------
        //
        // A driver that runs a reader starts it once the interface is ready to carry bus traffic and
        // stops it before closing the port. While it runs, the reader is what reads the interface:
        // it decodes each packet as it arrives, puts it through the address check and queues it, so
        // the interface's own buffer never fills. ReceiveMessage then only waits on the queue.

        /// <summary>
        /// Wakes a receive that is waiting for the reader to queue a message.
        /// </summary>
        private readonly AsyncSignal queuedSignal = new AsyncSignal();

        /// <summary>
        /// The reader loop, while one is running.
        /// </summary>
        private Task? readerTask;

        /// <summary>
        /// Stops the reader loop.
        /// </summary>
        private CancellationTokenSource? readerCancellation;

        /// <summary>
        /// When the reader last made progress on the conversation, as a Stopwatch timestamp: a frame
        /// of a message still being put together. A receive keeps waiting while this moves, so a long
        /// multi-frame reply is not cut off by the receive timeout.
        /// </summary>
        private long lastProgressTimestamp;

        /// <summary>
        /// Set when the reader stopped on an error. Receives then end at once instead of waiting out
        /// their timeouts.
        /// </summary>
        private volatile bool readerFaulted;

        /// <summary>
        /// Set by the reader when a reply was lost part way; taken by the next receive, which then
        /// ends at once. Changed only under the queue lock.
        /// </summary>
        private bool replyLost;

        /// <summary>
        /// The CAN transport the reader asks about lost replies after each pass, if the driver
        /// registered one.
        /// </summary>
        private IsoTpTransport? lostReplyWatch;

        /// <summary>
        /// True when the last <see cref="ReceiveMessage"/> returned null because a reply was lost
        /// part way, not because nothing arrived. The request can then be sent again at once. Only
        /// CAN replies put together from several frames can be lost this way, so it is never set
        /// on VPW.
        /// </summary>
        protected internal bool LastReceiveLost { get; private set; }

        /// <summary>
        /// True while a background reader is emptying the interface.
        /// </summary>
        protected bool ReaderRunning => this.readerTask != null;

        /// <summary>
        /// Have the reader ask this transport, after each pass, whether a reply was lost part way,
        /// and end the waiting receive at once when one was. For drivers whose reader passes CAN
        /// frames to <see cref="IsoTpTransport.OnFrame"/>.
        /// </summary>
        protected void WatchForLostReplies(IsoTpTransport transport)
        {
            this.lostReplyWatch = transport;
        }

        /// <summary>
        /// A reply was lost part way: end the waiting receive now rather than at its timeout.
        /// </summary>
        private void ReportReplyLost()
        {
            lock (this.queue)
            {
                this.replyLost = true;
            }

            this.queuedSignal.Set();
        }

        /// <summary>
        /// How many receives are waiting for the reader to queue a message. Changed only under the
        /// queue lock, together with the dequeue, so a receive that has just taken its message is
        /// never seen as still waiting on an empty queue.
        /// </summary>
        private int receivesWaiting;

        /// <summary>
        /// True while a receive is waiting and nothing is queued for it: a reader that pays for
        /// every check of its interface reads only then.
        /// </summary>
        protected bool ReceiveWaiting
        {
            get
            {
                lock (this.queue)
                {
                    return this.receivesWaiting > 0 && this.queue.Count == 0;
                }
            }
        }

        /// <summary>
        /// Read and decode whatever the interface has, queuing bus messages with
        /// <see cref="Enqueue"/>. The reader loop calls this over and over; it returns after a short
        /// wait when nothing arrives, so the loop notices when it is stopped. Only drivers that start
        /// a reader implement it.
        /// </summary>
        protected virtual Task ReadOnce(CancellationToken cancellationToken)
        {
            throw new NotSupportedException(this.GetDeviceType() + " has no background reader.");
        }

        /// <summary>
        /// How long a receive waits for the reader to queue a message. Drivers with a reader return
        /// the wait for their current timeout scenario.
        /// </summary>
        protected virtual int ReaderReceiveTimeoutMilliseconds => 1000;

        /// <summary>
        /// Start the background reader. Does nothing if it is already running.
        /// </summary>
        protected void StartReader()
        {
            if (this.readerTask != null)
            {
                return;
            }

            this.readerFaulted = false;
            CancellationTokenSource cancellation = new CancellationTokenSource();
            this.readerCancellation = cancellation;
            this.readerTask = Task.Run(() => this.RunReader(cancellation.Token));
            this.Logger.AddDebugMessage("Background reader started.");
        }

        /// <summary>
        /// Stop the background reader and wait briefly for it to finish its current read.
        /// </summary>
        protected void StopReader()
        {
            Task? task = this.readerTask;
            CancellationTokenSource? cancellation = this.readerCancellation;
            this.readerTask = null;
            this.readerCancellation = null;
            if (task == null || cancellation == null)
            {
                return;
            }

            cancellation.Cancel();
            try
            {
                task.Wait(TimeSpan.FromSeconds(2));
            }
            catch (AggregateException)
            {
                // The loop reports its own errors.
            }

            this.queuedSignal.Set();
            this.Logger.AddDebugMessage("Background reader stopped.");
        }

        /// <summary>
        /// How long after traffic on the interface a reply is still expected soon. Within it, the
        /// reader checks the interface continuously, as the drivers' own receive loops do, so the
        /// start of a reply is seen at once. After it, the reader sleeps between checks so an idle
        /// interface costs nothing.
        /// </summary>
        private const int ExpectingReplyMilliseconds = 500;

        /// <summary>
        /// When traffic last moved on the interface, either way, as a Stopwatch timestamp.
        /// </summary>
        private long lastPortActivity;

        /// <summary>
        /// Note that something was just sent or received, so a reply may follow.
        /// </summary>
        protected void NotePortActivity()
        {
            Interlocked.Exchange(ref this.lastPortActivity, Stopwatch.GetTimestamp());
        }

        /// <summary>
        /// Wait a moment before the reader checks the interface again: just a yield while a reply is
        /// expected, otherwise a millisecond's sleep.
        /// </summary>
        protected Task PauseBeforeNextCheck(CancellationToken cancellationToken)
        {
            long sinceActivity = (Stopwatch.GetTimestamp() - Interlocked.Read(ref this.lastPortActivity)) * 1000 / Stopwatch.Frequency;
            if (sinceActivity < ExpectingReplyMilliseconds)
            {
                Thread.Yield();
                return Task.CompletedTask;
            }

            return Task.Delay(1, cancellationToken);
        }

        /// <summary>
        /// Note that the reader received part of a message for the conversation.
        /// </summary>
        protected void NoteProgress()
        {
            Interlocked.Exchange(ref this.lastProgressTimestamp, Stopwatch.GetTimestamp());
        }

        /// <summary>
        /// Count a packet the reader dropped before it became a message, for example a CAN frame
        /// on another module's id.
        /// </summary>
        protected void CountDropped()
        {
            Interlocked.Increment(ref this.droppedMessageCount);
        }

        private async Task RunReader(CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    await this.ReadOnce(cancellationToken).ConfigureAwait(false);

                    // Asked after the pass, when the interface has been emptied, so a reply whose
                    // frames are only waiting to be read is never taken for a lost one.
                    if (this.lostReplyWatch != null && this.lostReplyWatch.TakeLostReply())
                    {
                        this.ReportReplyLost();
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception exception)
                {
                    this.Logger.AddDebugMessage("Background reader failed: " + exception.Message);
                    this.readerFaulted = true;
                    this.queuedSignal.Set();
                    return;
                }
            }
        }

        /// <summary>
        /// Take the next queued message, waiting for the reader to queue one. Null when nothing
        /// arrived within the receive timeout, counted from the last progress on the conversation.
        /// </summary>
        /// <remarks>
        /// The reader checks each message against the address rule in force when it arrives. A
        /// message can wait in the queue past the end of that exchange, so it is checked again
        /// against the rule in force when it is taken, as it was when messages were read only on
        /// demand.
        /// </remarks>
        private async Task<Message> WaitForQueuedMessage()
        {
            int timeout = this.ReaderReceiveTimeoutMilliseconds;
            long start = Stopwatch.GetTimestamp();
            bool waiting = false;
            try
            {
                while (true)
                {
                    Message? next = null;
                    bool lost = false;
                    lock (this.queue)
                    {
                        if (this.queue.Count > 0)
                        {
                            next = this.queue.Dequeue();
                            if (waiting)
                            {
                                this.receivesWaiting--;
                                waiting = false;
                            }
                        }
                        else if (this.replyLost)
                        {
                            this.replyLost = false;
                            lost = true;
                        }
                        else if (!waiting)
                        {
                            this.receivesWaiting++;
                            waiting = true;
                        }
                    }

                    if (lost)
                    {
                        this.LastReceiveLost = true;
                        return null!;
                    }

                    if (next != null)
                    {
                        Predicate<Message>? filter = this.inboundFilter;
                        if (filter == null || filter(next))
                        {
                            return next;
                        }

                        Interlocked.Increment(ref this.droppedMessageCount);
                        continue;
                    }

                    if (this.readerFaulted)
                    {
                        return null!;
                    }

                    long since = Math.Max(start, Interlocked.Read(ref this.lastProgressTimestamp));
                    long elapsed = (Stopwatch.GetTimestamp() - since) * 1000 / Stopwatch.Frequency;
                    long remaining = timeout - elapsed;
                    if (remaining <= 0)
                    {
                        return null!;
                    }

                    await this.queuedSignal.WaitAsync((int)remaining).ConfigureAwait(false);
                }
            }
            finally
            {
                if (waiting)
                {
                    lock (this.queue)
                    {
                        this.receivesWaiting--;
                    }
                }
            }
        }

        /// <summary>
        /// Set the device's VPW data rate.
        /// </summary>
        protected internal async Task<bool> SetVPWSpeed(VPWSpeed newSpeed)
        {
            if (this.Speed == newSpeed)
            {
                return true;
            }

            if (((newSpeed == VPWSpeed.FourX) && !this.Enable4xReadWrite) || (!await this.SetVPWSpeedInternal(newSpeed)))
            {
                return false;
            }

            this.Speed = newSpeed;
            return true;
        }

        /// <summary>
        /// Select the physical bus the device should communicate on. The default supports VPW
        /// only; a CAN-capable device overrides this to also accept <see cref="BusProtocol.Can500k"/>,
        /// choosing native or software ISO-TP per device.
        /// </summary>
        protected internal virtual Task<bool> SetProtocol(BusProtocol protocol)
        {
            return Task.FromResult(protocol == BusProtocol.VPW);
        }

        /// <summary>
        /// Put the device into passive monitor mode on the given bus: pass all traffic, not just the
        /// tool/PCM conversation. The default just selects the protocol (enough for devices that always
        /// pass everything); a device with a hardware acceptance filter widens it here.
        /// </summary>
        protected internal virtual Task<bool> BeginMonitor(BusProtocol protocol)
        {
            return this.SetProtocol(protocol);
        }

        /// <summary>Undo <see cref="BeginMonitor"/> and restore normal filtering. Default does nothing.</summary>
        protected internal virtual Task EndMonitor()
        {
            return Task.CompletedTask;
        }

        /// <summary>
        /// Set the interface to low (false) or high (true) speed
        /// </summary>
        protected abstract Task<bool> SetVPWSpeedInternal(VPWSpeed newSpeed);

        /// <summary>
        /// Clean up anything that this instance has allocated.
        /// </summary>
        protected abstract void Dispose(bool disposing);

        /// <summary>
        /// Install an inbound message filter for the duration of one request/response
        /// exchange. While active, received messages that the predicate rejects are
        /// dropped (and counted) instead of being queued. Disposing the returned scope
        /// removes the filter and restores any previously-active one.
        /// </summary>
        /// <remarks>
        /// The intended owner is the request/response primitive (<see cref="Protocol.Request{T}"/>): it opens
        /// the scope around its send/receive loop with a <c>using</c>, so the filter is
        /// active exactly while that exchange is still trying and is guaranteed to be
        /// released on every exit path. Nesting is supported; the innermost (most recent)
        /// scope is the active one.
        /// </remarks>
        protected internal InboundFilterScope FilterInbound(Predicate<Message> accept)
        {
            return new InboundFilterScope(this, accept);
        }

        /// <summary>
        /// Install these receive filters, replacing whatever is there.
        /// </summary>
        /// <remarks>
        /// The application asks in the same terms whatever the interface is. One that filters in
        /// hardware installs them; one that cannot already delivers everything and needs to do
        /// nothing, so the same code works either way.
        ///
        /// Meant to be set for an operation and put back with <see cref="RestoreBusFilters"/>: the
        /// filters the rest of the app runs with are deliberately narrow, and widening them for good
        /// would put a lot of traffic nobody asked for through the logging loop.
        /// </remarks>
        protected internal virtual Task<bool> SetBusFilters(IReadOnlyList<BusFilter> filters) => Task.FromResult(true);

        /// <summary>
        /// Put the receive filters back to what the current bus normally uses.
        /// </summary>
        protected internal virtual Task<bool> RestoreBusFilters() => Task.FromResult(true);

        /// <summary>
        /// Add a received message to the queue, unless an active inbound filter rejects it.
        /// Returns true if the message was queued, false if it was dropped by the filter.
        /// </summary>
        /// <param name="logReceived">
        /// When true (the default) an "RX:" line is written to the debug stream. Each received
        /// message is logged here, once, and drivers write no "RX:" line of their own. CAN devices
        /// pass a describer to the other overload instead, so the line carries the CAN id.
        /// </param>
        protected bool Enqueue(Message message, bool logReceived = true)
        {
            return this.Enqueue(message, logReceived ? DescribeReceived : null);
        }

        /// <summary>
        /// Add a received message to the queue, unless an active inbound filter rejects it, and log
        /// the line <paramref name="describe"/> gives for it.
        /// </summary>
        /// <remarks>
        /// The line is written before the message is queued, so it always comes before anything the
        /// application logs once it has the message, even when a reader thread queues it.
        /// </remarks>
        protected bool Enqueue(Message message, Func<Message, string>? describe)
        {
            Predicate<Message>? filter = this.inboundFilter;
            if (filter != null && !filter(message))
            {
                // Off-conversation bus traffic: count it (see DroppedMessageCount) but don't
                // log each one — in-car that would be extremely chatty.
                Interlocked.Increment(ref this.droppedMessageCount);
                return false;
            }

            lock (this.queue)
            {
                if (describe != null)
                {
                    this.Logger.AddDebugMessage(describe(message));
                }
                this.queue.Enqueue(message);

                // A message that came after a lost reply is the newer news.
                this.replyLost = false;
            }

            this.queuedSignal.Set();
            return true;
        }

        private static string DescribeReceived(Message message)
        {
            return "RX: " + message.ToString();
        }

        // The debug stream's forms for a message (Docs/logging.md): "TX: " or "RX: ", then on CAN the
        // CAN id (and an address extension, if any), then the bytes. Every driver logs through these,
        // so a log from one interface reads like a log from any other.

        /// <summary>
        /// The RX describer for a CAN device, to pass to <see cref="Enqueue(Message, Func{Message, string})"/>:
        /// the CAN id the device receives on (and the address extension, when the conversation is
        /// extended-addressed), then the payload.
        /// </summary>
        protected string DescribeReceivedCan(Message message)
        {
            return this is ICanTarget target
                ? "RX: " + DescribeCanAddress(target.RxCanId, target.RxAddressing) + " " + message.ToString()
                : DescribeReceived(message);
        }

        /// <summary>
        /// Log a VPW message as it goes to the interface. Once per message, at the send point.
        /// </summary>
        protected void LogSent(Message message)
        {
            this.Logger.AddDebugMessage("TX: " + message.ToString());
        }

        /// <summary>
        /// Log a CAN message as it goes to the interface: the CAN id the device sends to (and the
        /// address extension, when the conversation is extended-addressed), then the whole payload.
        /// Once per message, at the send point, before the interface or ISO-TP splits it into frames.
        /// </summary>
        protected void LogSentCan(Message message)
        {
            if (this is ICanTarget target)
            {
                this.Logger.AddDebugMessage("TX: " + DescribeCanAddress(target.TxCanId, target.TxAddressing) + " " + message.ToString());
            }
            else
            {
                this.LogSent(message);
            }
        }

        private static string DescribeCanAddress(uint canId, IsoTpAddressing addressing)
        {
            return addressing.IsExtended
                ? canId.ToString("X3") + " " + addressing.AddressExtension.ToString("X2")
                : canId.ToString("X3");
        }

        /// <summary>
        /// Disposable scope that keeps an inbound filter installed on a Device for the
        /// lifetime of one request/response exchange. Created via
        /// <see cref="Device.FilterInbound"/>; disposing restores the prior filter.
        /// </summary>
        public sealed class InboundFilterScope : IDisposable
        {
            private readonly Device device;
            private readonly Predicate<Message>? previous;
            private bool disposed;

            internal InboundFilterScope(Device device, Predicate<Message> accept)
            {
                this.device = device;
                this.previous = device.inboundFilter;   // remember for restore (nesting)
                device.inboundFilter = accept;           // innermost scope wins
            }

            public void Dispose()
            {
                if (this.disposed)
                {
                    return;
                }

                this.disposed = true;
                this.device.inboundFilter = this.previous;
            }
        }

        /// <summary>
        /// List for an incoming message of the VPW bus.
        /// </summary>
        protected abstract Task Receive();

        /// <summary>
        /// This is no longer used, but is being kept for now since the comments
        /// shed some light on the differences between AllPro and Scantool LX 
        /// (probably not SX) interfaces.
        /// </summary>
        protected int GetVPWTimeoutMilliseconds(TimeoutScenario scenario)
        {
            int packetSize;

            switch (scenario)
            {
                case TimeoutScenario.ReadProperty:
                    // Approximate number of bytes in a get-VIN or get-OSID response.
                    packetSize = 50;
                    break;

                case TimeoutScenario.ReadCrc:
                    // These packets are actually only 15 bytes, but the ReadProperty timeout wasn't
                    // enough for the AllPro at 4x. Still not sure why. So this is a bit of a hack.
                    // TODO: Figure out why the AllPro needs a hack to receive CRC values at 4x.
                    packetSize = 1000;
                    break;

                case TimeoutScenario.ReadMemoryBlock:
                    // Adding 20 bytes to account for the 'read request accepted' 
                    // message that comes before the read payload.
                    packetSize = 20 + this.MaxReceiveSize;

                    // Not sure why this is necessary, but AllPro 2k reads won't work without it.
                    // packetSize = (int) (packetSize * 1.1);
                    packetSize = (int) (packetSize * 2.5);
                    break;

                case TimeoutScenario.SendKernel:
                    packetSize = this.MaxKernelSendSize + 20;
                    break;

                // Not tuned manually yet.
                case TimeoutScenario.DataLogging1:
                    packetSize = 30;
                    break;

                // This one was tuned by hand to avoid timeouts with STPX, and it work well for the AllPro too.
                case TimeoutScenario.DataLogging2:
                    packetSize = 47;
                    break;

                // 64 works for the LX, but the AllPro needs 70.
                case TimeoutScenario.DataLogging3:
                    packetSize = 70;
                    break;

                // TODO: Tune.
                case TimeoutScenario.DataLogging4:
                    packetSize = 90;
                    break;

                // TODO: Tune.
                case TimeoutScenario.DataLoggingStreaming:
                    packetSize = 0;
                    break;

                case TimeoutScenario.Maximum:
                    return 0xFF * 4; 

                default:
                    throw new NotImplementedException("Unknown timeout scenario " + scenario);
            }

            int bitsPerByte = 9; // 8N1 serial
            double bitsPerSecond = this.Speed == VPWSpeed.Standard ? 10.4 : 41.6;
            double milliseconds = (packetSize * bitsPerByte) / bitsPerSecond;

            // Add 10% just in case.
            return (int)(milliseconds * 1.1);
        }

        /// <summary>
        /// Estimate timeouts. The code above seems to do a pretty good job, but this is easier to experiment with.
        /// </summary>
        protected int __GetVPWTimeoutMilliseconds(TimeoutScenario scenario)
        {
            switch (scenario)
            {
                case TimeoutScenario.ReadProperty:
                    return 100;

                case TimeoutScenario.ReadMemoryBlock:
                    return 2500;

                case TimeoutScenario.SendKernel:
                    return 1000;

                default:
                    throw new NotImplementedException("Unknown timeout scenario " + scenario);
            }
        }
    }
}
