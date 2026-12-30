// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace PcmHacking
{
    /// <summary>
    /// From the application's perspective, this class is the API to the vehicle.
    /// </summary>
    /// <remarks>
    /// Methods in this class are high-level operations like "get the VIN," or "read the contents of the EEPROM."
    /// </remarks>
    public partial class Vehicle : IDisposable
    {
        /// <summary>
        /// How many times we should attempt to send a message before giving up.
        /// </summary>
        public const int MaxSendAttempts = 10;

        /// <summary>
        /// How many times we should attempt to receive a message before giving up.
        /// </summary>
        /// <remarks>
        /// 10 is too small for the case when we get a bunch of "chatter 
        /// suppressed" messages right before trying to upload the kernel.
        /// Might be worth making this a parameter to the retry loops since
        /// in most cases when only need about 5.
        /// </remarks>
        public const int MaxReceiveAttempts = 5;

        /// <summary>
        /// How long to wait for a PCM security time-delay lockout (response 0x37) to clear before
        /// re-requesting a seed during an unlock. Sized to cover one ~10s forced-delay window plus a
        /// small margin.
        /// </summary>
        private static readonly TimeSpan SecurityDelayLockout = TimeSpan.FromSeconds(11);

        /// <summary>
        /// Wall-clock ceiling on a single unlock, covering all of its nested retries. Sized for three
        /// seed/key rounds including one <see cref="SecurityDelayLockout"/> wait, plus slack.
        /// </summary>
        private static readonly TimeSpan UnlockTimeBudget = TimeSpan.FromSeconds(32);

        public CancellationTokenSource ShutdownSignalSource = new CancellationTokenSource(); // Use this as a trigger to say we are ready to dispose the underlying device.

        /// <summary>
        /// The protocol core: the only way to the device.
        /// </summary>
        private Protocol protocol;

        /// <summary>
        /// Builds and parses VPW messages. The core's own, so it shares the core's target.
        /// </summary>
        private readonly VPW vpw;

        /// <summary>
        /// This is how we send user-friendly status messages and developer-oriented debug messages to the UI.
        /// </summary>
        private ILogger logger;

        private readonly string _basePath;

        /// <summary>
        /// Gets a string that describes the device this instance is using.
        /// </summary>
        public string DeviceDescription
        {
            get
            {
                return this.protocol.DeviceDescription;
            }
        }

        public int DeviceMaxFlashWriteSendSize
        {
            get
            {
                return this.protocol.MaxFlashWriteSendSize;
            }
        }

        public int DeviceMaxReceiveSize
        {
            get
            {
                return this.protocol.MaxReceiveSize;
            }
        }

        public bool Supports4X
        {
            get => this.protocol.Supports4X;
        }

        /// <summary>Buses the current device can passively monitor.</summary>
        public IReadOnlyList<BusProtocol> MonitorableProtocols => this.protocol.MonitorableProtocols;

        /// <summary>Create a bus monitor over the current device.</summary>
        public BusMonitor CreateBusMonitor() => new BusMonitor(this.protocol, this.logger);

        public bool Enable4xReadWrite
        {
            set
            {
                this.protocol.Enable4xReadWrite = value;
            }

            get => this.protocol.Enable4xReadWrite;
        }

        public Int32 UserDefinedKey
        {
            get; set;
        } = -1;

        /// <summary>
        /// Supplies the unlock key for a PCM with external 40-bit security (e.g. E92): given the
        /// seed the PCM returned, return the key bytes (or null to abort). The host sets this to a
        /// prompt (CLI stdin, GUI dialog). Null means no interactive key entry is available.
        /// </summary>
        public SecurityKeyProvider? SecurityKeyProvider { get; set; }

        /// <summary>
        /// Silences Kernel ID reporting
        /// </summary>
        /// <remarks>
        /// See note Vehicle.Kernel PCMExecute(...)
        /// </remarks>
        public bool ReportKernelID
        {
            get; set;
        } = true;

        /// <summary>
        /// Constructor.
        /// </summary>
        /// <remarks>
        /// Tool presents are the protocol core's job since step 6 of Docs/comms-layer-design.md:
        /// the vehicle switches keep-alive on and off (<see cref="StartKeepAlive"/>), and the core
        /// sends them.
        /// </remarks>
        public Vehicle(
            Protocol protocol,
            ILogger logger,
            string basePath)
        {
            this.protocol = protocol;
            this.vpw = protocol.VPW;
            this.logger = logger;
            _basePath = basePath;
        }

        /// <summary>
        /// Finalizer.
        /// </summary>
        ~Vehicle()
        {
            _ = this.Dispose(false);
        }

        /// <summary>
        /// Implements IDisposable.Dispose.
        /// </summary>
        public void Dispose()
        {
            _ = this.Dispose(true);
            GC.SuppressFinalize(this);
        }

        /// <summary>
        /// Part of the Dispose pattern.
        /// </summary>
        protected async Task Dispose(bool isDisposing)
        {
            if (ShutdownSignalSource.IsCancellationRequested) // Prevent the disposal of the Vehicle class from disposing the device. This can then be held by ConnectionService to be passed back in.
            { 
                this.protocol.Dispose();
                this.protocol = null!;
            }
        }

        /// <summary>
        /// Re-initialize the device.
        /// </summary>
        public async Task<bool> ResetConnection()
        {
            Task<bool> task = this.protocol.Initialize();
            bool completedWithoutTimeout = await task.AwaitWithTimeout(TimeSpan.FromSeconds(10));
            if (!completedWithoutTimeout)
            {
                // Initialize() is still running (e.g. a defunct port that opens but never answers).
                // Do NOT read task.Result here: on an incomplete Task that blocks the caller until
                // the task finishes, and because Initialize()'s continuations resume on the calling
                // (often UI) thread, that block deadlocks the whole app. Report failure and leave the
                // orphaned task to unwind on its own. The caller disposes the device/port afterwards.
                return false;
            }

            return task.Result;
        }

        /// <summary>
        /// Keep the modules on the bus in their diagnostic state until the kernel exits: the core
        /// sends a tool present whenever one is due (<see cref="Protocol.StartKeepAlive"/>).
        /// </summary>
        public void StartKeepAlive() => this.protocol.StartKeepAlive();

        /// <summary>
        /// Send a tool present now, due or not. The VPW read kernel needs one between blocks, and
        /// a few steps send one at a set point.
        /// </summary>
        public Task SendToolPresent() => this.protocol.SendKeepAlive();

        /// <summary>
        /// Change the device's timeout.
        /// </summary>
        public async Task<TimeoutScenario> SetDeviceTimeout(TimeoutScenario scenario)
        {
            return await this.protocol.SetTimeout(scenario);
        }

        /// <summary>
        /// Clear the device's incoming-message queue.
        /// </summary>
        public void ClearDeviceMessageQueue()
        {
            this.protocol.ClearMessageQueue();
        }

        /// <summary>
        /// Send one request and wait for its reply (<see cref="Protocol.Request{T}"/>), with a tool
        /// present after each empty receive window so a slow module stays in its session, unless
        /// <paramref name="keepAlive"/> is false. For the kernel sessions and verifier, which hold the
        /// vehicle rather than the protocol.
        /// </summary>
        internal Task<Response<T>> Request<T>(
            Message request,
            Func<Message, Response<T>> decode,
            CancellationToken cancellationToken,
            int maxTimeouts = Protocol.DefaultMaxTimeouts,
            int sends = Protocol.MaxSends,
            bool clearInterface = true,
            bool keepAlive = true)
        {
            return this.protocol.Request(
                request,
                decode,
                cancellationToken,
                maxTimeouts,
                keepAliveWhileWaiting: keepAlive,
                sends: sends,
                clearInterface: clearInterface);
        }

        /// <summary>
        /// Open an inbound message-filter scope for a request/response exchange driven
        /// through this Vehicle (e.g. the VPW kernel read/verify loops, which don't hold a
        /// direct Device reference). While the returned scope is held, bus traffic that
        /// isn't a reply to the given request is dropped; dispose it when the exchange is
        /// done. Mirrors how a request filters its own exchange.
        /// </summary>
        public IDisposable FilterRepliesTo(Message request)
        {
            return this.protocol.ExpectRepliesTo(request);
        }

        /// <summary>
        /// Send bytes someone typed and return everything heard until the bus is quiet, for an
        /// exploring tool (<see cref="Protocol.Raw"/>).
        /// </summary>
        public Task<IReadOnlyList<Message>> SendRaw(Message message)
        {
            return this.protocol.Raw(message);
        }


        // TODO (message filtering, 1c): verify recovery-mode detection still works with
        // inbound filtering active. These listens have no preceding request to derive a
        // filter from and take the core's gate (step 8), so no request's address rule is in
        // force while they listen — but confirm on hardware that an unsolicited recovery
        // broadcast is still seen once the filter feature is in use.
        /// <summary>How long to keep listening for a programming request before giving up on a bus.</summary>
        private static readonly TimeSpan ProgrammingRequestListenTime = TimeSpan.FromSeconds(1.5);

        /// <summary>
        /// Listen for the programming request a PCM sends when it cannot run, on each bus this device
        /// can use, and leave the device on the bus that answered - a PCM that is asking to be
        /// programmed is by definition reachable on the bus we heard it on, so that is where the
        /// recovery continues.
        /// </summary>
        /// <param name="preferred">
        /// The bus to try first and to fall back to. Nothing heard does NOT mean the PCM is healthy:
        /// several interfaces cannot see the request at all, so the caller carries on regardless.
        /// </param>
        public async Task<ProgrammingRequest?> FindProgrammingRequest(BusProtocol preferred, CancellationToken cancellationToken)
        {
            foreach (BusProtocol bus in Buses(preferred))
            {
                if (cancellationToken.IsCancellationRequested || !await this.protocol.SetProtocol(bus))
                {
                    continue;
                }

                this.SetTarget(Target.Pcm);

                // The request repeats every few hundred milliseconds, and one receive can easily land
                // between two of them, so listen across several before deciding a bus is silent.
                DateTime deadline = DateTime.Now + ProgrammingRequestListenTime;
                do
                {
                    byte? state = await this.protocol.ReadBroadcastState(Mode.ReportProgrammedState);
                    if (state.HasValue)
                    {
                        return new ProgrammingRequest(bus, state.Value);
                    }
                }
                while (DateTime.Now < deadline && !cancellationToken.IsCancellationRequested);
            }

            // Nothing answered, so leave the device where the caller expects it.
            if (await this.protocol.SetProtocol(preferred))
            {
                this.SetTarget(Target.Pcm);
            }

            return null;
        }

        /// <summary>The preferred bus first, then the others, so a hit on the expected one is quickest.</summary>
        private static IEnumerable<BusProtocol> Buses(BusProtocol preferred)
        {
            yield return preferred;
            foreach (BusProtocol bus in new[] { BusProtocol.VPW, BusProtocol.Can500k })
            {
                if (bus != preferred)
                {
                    yield return bus;
                }
            }
        }


        /// <summary>
        /// Unlock the PCM by requesting a 'seed' and then sending the corresponding 'key' value.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The token is honoured at the top of every retry loop and during the security time-delay
        /// wait, and is required rather than optional so it cannot be omitted by accident.
        /// </para>
        /// <para>
        /// Retries are bounded by <see cref="UnlockTimeBudget"/> (wall clock) rather than by the
        /// nested attempt counts alone. The per-receive timeout is computed per device and protocol
        /// (a few hundred ms to several seconds), so the counts alone gave wildly different real
        /// durations - on a slow J2534 link the full budget of three unlock attempts x three seed
        /// requests x five receive timeouts ran for minutes. One deadline covers every loop and
        /// keeps the retry structure simple.
        /// </para>
        /// </remarks>
        public async Task<bool> UnlockEcu(int keyAlgorithm, CancellationToken cancellationToken)
        {
            // Security access lasts only while tool presents keep coming, until the kernel exits.
            this.protocol.StartKeepAlive();
            await this.protocol.SetTimeout(TimeoutScenario.ReadProperty);

            // Enough for three seed/key rounds including one security time-delay lockout
            // (SecurityDelayLockout is 11s), plus slack for the message exchanges around them.
            Stopwatch unlockClock = Stopwatch.StartNew();
            bool BudgetSpent()
            {
                if (unlockClock.Elapsed < UnlockTimeBudget)
                {
                    return false;
                }

                logger.AddUserMessage(
                    $"Giving up on unlock after {unlockClock.Elapsed.TotalSeconds:F0} seconds; the PCM is not responding as expected.");
                return true;
            }

            Message seedRequest = this.vpw.CreateSeedRequest();

            // The seed reply: 67 01 and the seed, or 67 01 37 when the PCM is already unlocked or a
            // delay is running. The exchange check has already dropped everything that is not a
            // 67 01 or a refusal of the seed request.
            Response<(bool delayOrUnlocked, UInt16 seed)> DecodeSeed(Message message)
            {
                byte[] bytes = message.GetBytes();
                if (this.vpw.IsSecurityDelayActive(bytes))
                {
                    return Response.Create(ResponseStatus.Success, (true, (UInt16)0));
                }

                if (bytes.Length < 7)
                {
                    return Response.Create(ResponseStatus.Truncated, (false, (UInt16)0));
                }

                Response<UInt16> parsed = this.vpw.ParseSeed(bytes);
                return parsed.Status == ResponseStatus.Success
                    ? Response.Create(ResponseStatus.Success, (false, parsed.Value))
                    : Response.Create(ResponseStatus.UnexpectedResponse, (false, (UInt16)0));
            }

            // The key reply: 67 02 and a status byte. A refusal, or a frame too short to carry the
            // status, is not one.
            Response<byte[]> DecodeKey(Message message)
            {
                byte[] bytes = message.GetBytes();
                return bytes.Length >= 6 && bytes[3] == (Mode.Seed + Mode.Response) && bytes[4] == Submode.SendKey
                    ? Response.Create(ResponseStatus.Success, bytes)
                    : Response.Create(ResponseStatus.UnexpectedResponse, Array.Empty<byte>());
            }

            // The PCM permits a couple of key attempts and then forces a time delay before each
            // further attempt. A wrong key or an outright denial will never succeed, so we fail fast on
            // those; "too many attempts / time delay not expired" is recoverable, but the PCM requires
            // us to wait and start the whole exchange over from a fresh seed. Bound how many times we
            // start over so a permanently locked PCM still reports failure.
            const int MaxUnlockAttempts = 3;

            // Disambiguates the 67 01 37 seed response below; must persist across unlock attempts.
            bool keyAttempted = false;

            for (int unlockAttempt = 1; unlockAttempt <= MaxUnlockAttempts; unlockAttempt++)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    logger.AddUserMessage("Unlock cancelled.");
                    return false;
                }

                if (BudgetSpent())
                {
                    return false;
                }

                logger.AddDebugMessage("Sending seed request.");

                bool seedReceived = false;
                UInt16 seedValue = 0;
                bool lockoutRetried = false;

                // (Re)send the seed request and listen for the answer: resend if the PCM doesn't
                // reply, and use tool-present pings to keep slow PCMs (e.g. the Black Box) awake while
                // we wait, instead of giving up on the first timeout. A one-off security time-delay
                // lockout is also ridden out here (wait + retry once). Allow a little more margin than
                // a plain request's one resend, but not so much that a genuinely dead bus takes a long
                // time to report failure. Each round is one request, so the time budget is checked
                // between them.
                const int MaxSeedRequests = 3;
                for (int sendAttempt = 1; (sendAttempt <= MaxSeedRequests) && !seedReceived; sendAttempt++)
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        logger.AddUserMessage("Unlock cancelled.");
                        return false;
                    }

                    if (BudgetSpent())
                    {
                        return false;
                    }

                    Response<(bool delayOrUnlocked, UInt16 seed)> seedResponse = await this.protocol.Request(
                        seedRequest,
                        DecodeSeed,
                        cancellationToken,
                        maxTimeouts: MaxReceiveAttempts,
                        keepAliveWhileWaiting: true,
                        sends: 1);

                    if (seedResponse.Status == ResponseStatus.Cancelled)
                    {
                        logger.AddUserMessage("Unlock cancelled.");
                        return false;
                    }

                    if (seedResponse.Status != ResponseStatus.Success)
                    {
                        logger.AddDebugMessage($"No seed in reply to seed request #{sendAttempt} ({seedResponse.Status}).");
                        continue;
                    }

                    bool lockoutDetected = false;

                    // 67 01 37 means both "already unlocked" and "seed refused, delay still
                    // active" - same bytes, only context tells them apart. A delay can only exist
                    // after a rejected key, so before any key this is "already unlocked". A truly
                    // locked first request is still caught later when upload permission is refused.
                    // TODO: This works, but does not sound right. Investigate more deeply and update
                    // comment and/or logic.
                    if (seedResponse.Value.delayOrUnlocked)
                    {
                        if (!keyAttempted)
                        {
                            logger.AddUserMessage("PCM is already unlocked.");
                            return true;
                        }

                        lockoutDetected = true;
                    }
                    else
                    {
                        seedValue = seedResponse.Value.seed;
                        seedReceived = true;
                        break;
                    }

                    if (lockoutDetected)
                    {
                        if (lockoutRetried)
                        {
                            logger.AddUserMessage("PCM is still in a security time-delay lockout; unable to unlock.");
                            return false;
                        }

                        // Normal: the PCM rate-limits security access and is counting down a forced delay.
                        // Wait it out and re-request the seed once so the unlock can still succeed. (Note:
                        // probing security during the power-on lockout can leave some PCMs refusing the
                        // kernel upload for the rest of the power cycle - that case is handled where the
                        // upload-permission request is rejected, not here.) Don't charge this against the
                        // send-attempt budget.
                        lockoutRetried = true;
                        sendAttempt--;
                        logger.AddUserMessage("PCM is in a security time-delay lockout. Waiting to retry.");
                        try
                        {
                            await Task.Delay(SecurityDelayLockout, cancellationToken);
                        }
                        catch (OperationCanceledException)
                        {
                            logger.AddUserMessage("Unlock cancelled.");
                            return false;
                        }
                    }

                    // No usable seed this round: the loop resends, and the request checks and clears
                    // anything stale first.
                }

                if (!seedReceived)
                {
                    logger.AddUserMessage("No seed reponse received, PCM not communicating.");
                    return false;
                }

                // If the seed is a common occurance of corrupted security data, and the user is not attempting to use a custom key, provide a useful suggestion
                if (((seedValue == 0x0000) || (seedValue == 0xFFFF)) && (UserDefinedKey == -1))
                {
                    logger.AddUserMessage($"***NOTICE**** Seed is 0x{seedValue.ToString("X4")}, if this process fails, try setting a user defined key of 0x{seedValue.ToString("X4")}");
                }

                // if we have a user defined key the user might be trying to recover from a corrupted param block
                // so we still let it though
                if ((seedValue == 0x0000) && (UserDefinedKey == -1))
                {
                    logger.AddUserMessage("PCM Unlock not required");
                    return true;
                }

                UInt16 key;
                if (UserDefinedKey == -1)
                {
                    key = KeyAlgorithm.GetKey(keyAlgorithm, seedValue);
                }
                else
                {
                    logger.AddUserMessage($"User Defined Key: 0x{UserDefinedKey.ToString("X4")}");
                    key = (UInt16)UserDefinedKey;
                }

                logger.AddDebugMessage("Sending unlock request (" + seedValue.ToString("X4") + ", " + key.ToString("X4") + ")");
                keyAttempted = true;
                Message unlockRequest = this.vpw.CreateUnlockRequest(key);

                if (BudgetSpent())
                {
                    return false;
                }

                // Sent once, never again by the request: a key goes out only with a fresh seed.
                Response<byte[]> keyResponse = await this.protocol.Request(
                    unlockRequest,
                    DecodeKey,
                    cancellationToken,
                    maxTimeouts: MaxReceiveAttempts - 1,
                    sends: 1);

                if (keyResponse.Status == ResponseStatus.Cancelled)
                {
                    logger.AddUserMessage("Unlock cancelled.");
                    return false;
                }

                bool retryAfterDelay = false;
                if (keyResponse.Status == ResponseStatus.Success)
                {
                    byte[] unlockBytes = keyResponse.Value;
                    Response<bool> result = this.vpw.ParseUnlockResponse(unlockBytes, out string errorMessage);
                    if (errorMessage == null)
                    {
                        return result.Value;
                    }

                    logger.AddUserMessage(errorMessage);
                    byte unlockCode = unlockBytes[5];

                    // A wrong key (0x35) or an outright denial (0x33) will never unlock - stop now.
                    if (unlockCode == 0x35 || unlockCode == 0x33)
                    {
                        return false;
                    }

                    // Too many attempts (0x36) or time-delay-not-expired (0x37): the key was not
                    // evaluated. Wait the forced delay and start the exchange over with a fresh seed.
                    retryAfterDelay = unlockCode == 0x36 || unlockCode == 0x37;
                }
                else
                {
                    logger.AddDebugMessage($"No status in reply to the unlock request ({keyResponse.Status}).");
                }

                // No clean answer: nothing came, the link mangled the reply (e.g. a reply fragmented
                // over Bluetooth, which the exchange check drops), the PCM refused the request, or it
                // sent a status we do not know. None of these is a security decision, so re-run the
                // whole exchange with a fresh seed and key immediately - no forced security delay -
                // rather than giving up. This is what makes the re-unlock recover a flaky unlock over
                // Bluetooth. Before step 5 a reply that never came at all ended the unlock here; the
                // check cannot tell that from a mangled one, which the core drops.
                if (!retryAfterDelay && unlockAttempt < MaxUnlockAttempts)
                {
                    logger.AddUserMessage("Unlock reply was missing or incomplete; retrying with a fresh seed.");
                    continue;
                }

                if (!retryAfterDelay || unlockAttempt >= MaxUnlockAttempts)
                {
                    break;
                }

                logger.AddUserMessage("PCM is enforcing a security time delay. Waiting to retry.");
                try
                {
                    await Task.Delay(SecurityDelayLockout, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    logger.AddUserMessage("Unlock cancelled.");
                    return false;
                }
            }

            logger.AddUserMessage("Unable to process unlock response.");
            return false;
        }

        /// <summary>
        /// Try to send a message, retrying if necessary.
        /// </summary
        private async Task<bool> TrySendMessage(Message message, string description, int maxAttempts = MaxSendAttempts)
        {
            for (int attempt = 1; attempt <= maxAttempts; attempt++)
            {
                if (await this.protocol.SendMessage(message))
                {
                    return true;
                }

                logger.AddDebugMessage("Unable to send " + description + " message. Attempt #" + attempt.ToString());
            }

            return false;
        }

        /// <summary>
        /// Send a block to a running kernel or the PCM's loader once, and wait for its ack. True when
        /// it was acked.
        /// </summary>
        /// <remarks>
        /// The caller owns the retries. A refusal ends the wait, as it did before step 5. The
        /// interface's buffer is not emptied first.
        /// </remarks>
        private async Task<bool> SendAndWaitForSuccess(Message request, Func<Message, Response<bool>> decode, CancellationToken cancellationToken)
        {
            Response<bool> response = await this.protocol.Request(
                request,
                decode,
                cancellationToken,
                maxTimeouts: MaxReceiveAttempts,
                keepAliveWhileWaiting: true,
                sends: 1,
                clearInterface: false);

            logger.AddDebugMessage("Upload block: " + response.Status);
            return response.Status == ResponseStatus.Success && response.Value;
        }

        /// <summary>
        /// Send and receive a read-memory request.
        /// </summary>
        /// <remarks>
        /// Sent once: the kernel reader retries a block itself, and tells the user when it does. The
        /// interface's buffer is not emptied first, as before step 5. A checksum failure ends the
        /// request at once (it used to wait out the receive attempts), so the retry comes sooner.
        /// </remarks>
        public async Task<Response<byte[]>> ReadMemory(
            Func<Message> messageFactory,
            Func<Message, Response<byte[]>> messageParser,
            CancellationToken cancellationToken)
        {
            Response<byte[]> response = await this.protocol.Request(
                messageFactory(),
                messageParser,
                cancellationToken,
                maxTimeouts: MaxReceiveAttempts,
                sends: 1,
                clearInterface: false);

            return response.Status == ResponseStatus.Success
                ? response
                : Response.Create<byte[]>(response.Status, new byte[0]);
        }
       
        public async Task<Response<int>> BeginCrankRelearn()
        {
            Message request = this.vpw.CreateCrankRelearnRequest();
            if (!await this.TrySendMessage(request, "Crank relearn request"))
            {
                logger.AddDebugMessage("Unable to send crank relearn request.");
                return Response.Create(ResponseStatus.Error, 0);
            }

            return Response.Create(ResponseStatus.Success, 1);
        }
    }
}
