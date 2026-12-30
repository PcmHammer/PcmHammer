// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace PcmHacking
{
    /// <summary>
    /// Reads raw CAN frames off the bus. Implemented for passive monitoring; satisfied by the software
    /// ISO-TP channels (which read raw frames anyway) and by a J2534 device switched to raw CAN mode.
    /// </summary>
    public interface IRawCanMonitor
    {
        /// <summary>Block until one CAN frame arrives or the device times out; return (0, empty) on timeout.</summary>
        Task<(uint id, byte[] frame)> ReceiveCanFrame();
    }

    /// <summary>
    /// Raw CAN frame I/O a device exposes so the software ISO-TP transport can run over it. A device
    /// with native ISO-TP (OBDX HSCAN, J2534 ISO15765) does not use this; one needing software ISO-TP
    /// (AVT with framing off, SLCAN) implements it and composes an <see cref="IsoTpTransport"/>.
    /// </summary>
    public interface ICanChannel : IRawCanMonitor
    {
        /// <summary>CAN ID used when sending to the ECU (tool to ECU).</summary>
        uint TxCanId { get; }

        /// <summary>CAN ID the ECU answers on; frames with any other ID are ignored.</summary>
        uint RxCanId { get; }

        /// <summary>ISO-TP addressing for frames we transmit. Normal unless a functional/extended
        /// conversation is selected.</summary>
        IsoTpAddressing TxAddressing { get; }

        /// <summary>ISO-TP addressing for frames we receive. Separate from <see cref="TxAddressing"/>
        /// because a GMLAN extended-addressed broadcast is answered with normal addressing.</summary>
        IsoTpAddressing RxAddressing { get; }

        /// <summary>
        /// How long the transport should keep waiting for a frame on its own conversation (RxCanId)
        /// before giving up, in milliseconds. On an adapter with a hardware acceptance filter only our
        /// frames arrive; on an unfiltered one (e.g. SLCAN) the rest of the bus keeps ReceiveCanFrame
        /// returning frames, so the transport bounds the overall wait by this rather than relying on
        /// ReceiveCanFrame to report silence.
        /// </summary>
        int ReceiveTimeoutMilliseconds { get; }

        /// <summary>Send one CAN frame (up to 8 data bytes) with the given CAN ID.</summary>
        Task SendCanFrame(uint canId, byte[] framePayload);
    }

    /// <summary>
    /// Software ISO 15765-2 (ISO-TP) transport over an <see cref="ICanChannel"/>: segments and
    /// reassembles whole payloads (as Message objects) and drives the Flow Control handshake,
    /// honouring the ECU's block size and separation time. Touches only the channel and
    /// <see cref="IsoTpCodec"/>.
    /// </summary>
    public class IsoTpTransport
    {
        private readonly ICanChannel channel;
        private readonly IsoTpCodec codec = new IsoTpCodec();

        // STmin we request when an ECU streams a multi-frame message to us. 0xF1 = 100us, the ISO-TP
        // minimum: paces the ECU without measurably slowing a large read.
        private const byte ReadBlockStMin = 0xF1;

        // Bounds the wait for a Flow Control (it normally arrives on the first read).
        private const int MaxFlowControlAttempts = 100;

        // Push mode: the device's reader reads the channel and hands each frame to OnFrame, so this
        // transport never reads the channel itself. Flow Controls for a send in progress come
        // through this queue.
        private readonly bool pushed;
        private readonly AsyncQueue<byte[]> flowControls = new AsyncQueue<byte[]>(16);
        private volatile bool awaitingFlowControl;

        // Set only while a send is actually blocked on a Flow Control, which is narrower than
        // awaitingFlowControl: that one stays set while the Consecutive Frames go out.
        private volatile bool waitingForFlowControl;

        /// <summary>
        /// How long the module must be silent before a reply that is part way in, or that broke part
        /// way, counts as lost. The frames of a reply follow each other about every quarter of a
        /// millisecond, so this is far longer than any pause within one, and far shorter than the
        /// receive timeouts a caller would otherwise wait out.
        /// </summary>
        public const int DefaultLostReplyQuietMilliseconds = 250;

        private readonly int lostReplyQuietMilliseconds;
        private readonly long lostReplyQuietTicks;

        // Push mode, reader thread only: a reply broke part way (a frame went missing). The module
        // may still be sending the rest of it, so it counts as lost only once its frames stop.
        private bool brokenReply;

        // Push mode, reader thread only: when the last frame of our conversation arrived, as a
        // Stopwatch timestamp.
        private long lastFrameTimestamp;

        /// <summary>
        /// Push mode: true while this transport needs the reader to keep reading, because a send is
        /// waiting for a Flow Control, a message is part way in, or the rest of a broken one may
        /// still be coming. Read it from the reader, which owns the reassembly state.
        /// </summary>
        public bool NeedsFrames => this.waitingForFlowControl || this.codec.Assembling || this.brokenReply;

        // Where to report a message abandoned part way, if the device gave somewhere.
        private readonly Action<string>? log;

        /// <param name="pushed">
        /// True when the device runs a background reader that passes every frame to
        /// <see cref="OnFrame"/>. False for a device that is read on demand, where this transport
        /// reads the channel itself.
        /// </param>
        /// <param name="log">Debug log for a message abandoned part way. Optional.</param>
        /// <param name="lostReplyQuietMilliseconds">
        /// Push mode: the silence after which a reply that is part way in, or broke part way, is
        /// lost. See <see cref="TakeLostReply"/>.
        /// </param>
        public IsoTpTransport(
            ICanChannel channel,
            bool pushed = false,
            Action<string>? log = null,
            int lostReplyQuietMilliseconds = DefaultLostReplyQuietMilliseconds)
        {
            this.channel = channel ?? throw new ArgumentNullException(nameof(channel));
            this.pushed = pushed;
            this.log = log;
            this.lostReplyQuietMilliseconds = lostReplyQuietMilliseconds;
            this.lostReplyQuietTicks = Stopwatch.Frequency * lostReplyQuietMilliseconds / 1000;
        }

        /// <summary>
        /// Push mode: the reader calls this between reads, once it has taken everything the
        /// interface held. True, once, when a reply that is part way in, or that broke part way,
        /// has had no frame for the quiet time: the module has finished sending it, so it will never
        /// complete, and the request can go again at once instead of after the receive timeouts.
        /// </summary>
        /// <remarks>
        /// Waiting for the module to go quiet means the request is never sent again while the
        /// module is still sending the rest of a broken reply. Those frames are dropped as they
        /// arrive, because no message is being put together, and the next First Frame starts afresh.
        /// </remarks>
        public bool TakeLostReply()
        {
            if (!this.brokenReply && !this.codec.Assembling)
            {
                return false;
            }

            if (Stopwatch.GetTimestamp() - this.lastFrameTimestamp < this.lostReplyQuietTicks)
            {
                return false;
            }

            if (this.codec.Assembling)
            {
                // The last frames never came.
                (int received, int expected) = this.codec.Progress;
                this.codec.Reset();
                this.log?.Invoke($"ISO-TP: message abandoned after {received} of {expected} bytes: no frame for {this.lostReplyQuietMilliseconds} ms.");
            }

            this.brokenReply = false;
            return true;
        }

        /// <summary>
        /// Push mode: take one frame the device's reader received. Returns whether the frame is part
        /// of our conversation, and the message when this frame completes one. Sends the Flow Control
        /// a First Frame asks for, and passes a Flow Control to the send waiting for it.
        /// </summary>
        /// <remarks>
        /// Called only from the reader, so the reassembly state is never touched by two threads.
        /// </remarks>
        public async Task<(bool ours, Message? message)> OnFrame(uint id, byte[] frame)
        {
            IsoTpAddressing rxAddressing = this.channel.RxAddressing;
            if (id != this.channel.RxCanId || !IsoTpCodec.BelongsTo(frame, rxAddressing))
            {
                return (false, null);
            }

            this.lastFrameTimestamp = Stopwatch.GetTimestamp();

            IsoTpFrameType type = IsoTpCodec.FrameType(frame, rxAddressing);
            if (type == IsoTpFrameType.FlowControl)
            {
                if (this.awaitingFlowControl && frame.Length >= rxAddressing.HeaderLength + 3)
                {
                    this.flowControls.Enqueue(frame);
                }

                return (true, null);
            }

            if (type == IsoTpFrameType.FirstFrame)
            {
                await this.channel.SendCanFrame(
                    this.channel.TxCanId,
                    this.codec.MakeFlowControl(blockSize: 0, stMin: ReadBlockStMin, addressing: this.channel.TxAddressing));
            }

            if (type == IsoTpFrameType.FirstFrame || type == IsoTpFrameType.SingleFrame)
            {
                // A new message: whatever broke before it is behind us.
                this.brokenReply = false;
            }

            (int received, int expected) before = this.codec.Progress;
            int firstFrames = this.codec.FirstFramesTaken;
            byte expectedSequence = this.codec.ExpectedSequence;
            byte[]? assembled = this.codec.FeedFrame(frame, rxAddressing);
            if (before.expected > 0 && assembled == null)
            {
                byte sequence = (byte)(frame[rxAddressing.HeaderLength] & 0x0F);
                this.ReportAbandoned(before, type, firstFrames, expectedSequence, sequence);

                if (!this.codec.Assembling)
                {
                    // Broken part way, and nothing new begun: the module may still be sending the rest.
                    this.brokenReply = true;
                }
            }

            return (true, assembled != null ? new Message(assembled) : null);
        }

        /// <summary>
        /// Log a message that had begun and will now never complete: a frame came out of sequence,
        /// or another message began before it finished.
        /// </summary>
        private void ReportAbandoned(
            (int received, int expected) before, IsoTpFrameType type, int firstFramesBefore, byte expectedSequence, byte sequence)
        {
            string? cause = null;
            if (type == IsoTpFrameType.ConsecutiveFrame && !this.codec.Assembling)
            {
                // One ahead means a frame went missing; anything else, a repeat or a jumble.
                cause = $"a frame came out of sequence (expected {expectedSequence:X}, got {sequence:X})";
            }
            else if (type == IsoTpFrameType.SingleFrame && !this.codec.Assembling)
            {
                cause = "a single-frame message arrived";
            }
            else if (type == IsoTpFrameType.FirstFrame && this.codec.FirstFramesTaken != firstFramesBefore)
            {
                cause = "a new message began";
            }

            if (cause != null && this.log != null)
            {
                this.log($"ISO-TP: message abandoned after {before.received} of {before.expected} bytes: {cause}.");
            }
        }

        /// <summary>
        /// Send a full payload, segmenting into ISO-TP frames. A single-frame message goes out
        /// immediately; a multi-frame message sends the First Frame, waits for the ECU's Flow
        /// Control, then sends the Consecutive Frames paced by the requested separation time and
        /// re-waiting for Flow Control after each block. Returns false if Flow Control never
        /// arrives or the ECU aborts the transfer.
        /// </summary>
        public async Task<bool> SendMessage(Message message)
        {
            List<byte[]> frames = new List<byte[]>(this.codec.Encode(message.GetBytes(), this.channel.TxAddressing));
            if (frames.Count == 1)
            {
                await this.channel.SendCanFrame(this.channel.TxCanId, frames[0]);
                return true;
            }

            // Listen for Flow Control before the First Frame goes out: the reply can come back
            // before the send call returns.
            this.flowControls.Clear();
            this.awaitingFlowControl = this.pushed;
            try
            {
                await this.channel.SendCanFrame(this.channel.TxCanId, frames[0]);
                return await this.SendConsecutiveFrames(frames);
            }
            finally
            {
                this.awaitingFlowControl = false;
            }
        }

        /// <summary>
        /// The rest of a multi-frame send, after the First Frame: wait for Flow Control, then send the
        /// Consecutive Frames at the pace the ECU asked for.
        /// </summary>
        private async Task<bool> SendConsecutiveFrames(List<byte[]> frames)
        {
            FlowControl fc = await this.WaitForFlowControl();
            if (!fc.Ok)
            {
                return false;
            }

            // Pace Consecutive Frames at the ECU's separation time with a high-resolution spin.
            // Task.Delay's ~15 ms floor would stretch a large transfer (e.g. a kernel upload) to
            // many seconds, long enough for the ECU to abandon it.
            long ticksPerFrame = StMinTicks(fc.StMinMicros);
            long nextSendTick = Stopwatch.GetTimestamp();
            int framesInBlock = 0;

            for (int i = 1; i < frames.Count; i++)
            {
                if (ticksPerFrame > 0)
                {
                    nextSendTick += ticksPerFrame;
                    while (Stopwatch.GetTimestamp() < nextSendTick)
                    {
                        Thread.SpinWait(32);
                    }
                }

                await this.channel.SendCanFrame(this.channel.TxCanId, frames[i]);

                if (i == frames.Count - 1)
                {
                    break;
                }

                if (fc.BlockSize > 0 && ++framesInBlock >= fc.BlockSize)
                {
                    // End of this block: the ECU sends another Flow Control before we may continue.
                    fc = await this.WaitForFlowControl();
                    if (!fc.Ok)
                    {
                        return false;
                    }
                    framesInBlock = 0;
                    ticksPerFrame = StMinTicks(fc.StMinMicros);
                    nextSendTick = Stopwatch.GetTimestamp();
                }
            }

            return true;
        }

        // Safety cap on frames read without any progress on our own conversation, so a peer flooding
        // our id can't hang the receive. Far above the largest classic ISO-TP message (~586 frames);
        // it resets whenever a frame for us arrives, so a long legitimate read is never truncated.
        private const int MaxFramesWithoutProgress = 4096;

        /// <summary>
        /// Receive one whole ISO-TP message, returning it once reassembly completes or null when no
        /// frame for our conversation arrives within the timeout window. A Flow Control is sent on the
        /// First Frame so the ECU streams the rest. Frames on a different CAN ID (a transmit-echo, or
        /// any other module on an unfiltered adapter) are skipped without extending the wait, so the
        /// receive gives up promptly once our conversation falls silent even while the bus stays busy.
        /// </summary>
        public async Task<Message?> ReceiveMessage()
        {
            // Bound the overall wait by time-since-progress, not per-frame: an unfiltered adapter keeps
            // returning unrelated frames, which must not keep the receive alive indefinitely.
            int timeoutMs = this.channel.ReceiveTimeoutMilliseconds;
            Stopwatch sinceProgress = Stopwatch.StartNew();
            int framesSinceProgress = 0;

            while (sinceProgress.ElapsedMilliseconds <= timeoutMs && framesSinceProgress < MaxFramesWithoutProgress)
            {
                (uint id, byte[] frame) incoming = await this.channel.ReceiveCanFrame();
                if (incoming.frame.Length == 0)
                {
                    // Device read timed out: no (more) frames available.
                    return null;
                }

                framesSinceProgress++;

                IsoTpAddressing rxAddressing = this.channel.RxAddressing;
                if (incoming.id != this.channel.RxCanId || !IsoTpCodec.BelongsTo(incoming.frame, rxAddressing))
                {
                    // Not our conversation; keep reading but don't count it as progress, so unrelated
                    // bus traffic can't keep the wait alive.
                    continue;
                }

                // A frame for us: reset the no-progress window so a long multi-frame read isn't cut off.
                sinceProgress.Restart();
                framesSinceProgress = 0;

                if (IsoTpCodec.FrameType(incoming.frame, rxAddressing) == IsoTpFrameType.FirstFrame)
                {
                    await this.channel.SendCanFrame(
                        this.channel.TxCanId,
                        this.codec.MakeFlowControl(blockSize: 0, stMin: ReadBlockStMin, addressing: this.channel.TxAddressing));
                }

                byte[]? assembled = this.codec.FeedFrame(incoming.frame, rxAddressing);
                if (assembled != null)
                {
                    return new Message(assembled);
                }
                // Intermediate frame: keep reading until the message completes or the wait expires.
            }

            return null;
        }

        private async Task<FlowControl> WaitForFlowControl()
        {
            IsoTpAddressing rxAddressing = this.channel.RxAddressing;
            int header = rxAddressing.HeaderLength;

            if (this.pushed)
            {
                return await this.WaitForPushedFlowControl(header);
            }

            for (int attempt = 0; attempt < MaxFlowControlAttempts; attempt++)
            {
                (uint id, byte[] frame) incoming = await this.channel.ReceiveCanFrame();
                if (incoming.id != this.channel.RxCanId ||
                    incoming.frame.Length < header + 3 ||
                    !IsoTpCodec.BelongsTo(incoming.frame, rxAddressing) ||
                    IsoTpCodec.FrameType(incoming.frame, rxAddressing) != IsoTpFrameType.FlowControl)
                {
                    continue;
                }

                int flowStatus = incoming.frame[header] & 0x0F;
                if (flowStatus == 0x01)   // Wait: keep listening for ContinueToSend
                {
                    continue;
                }
                if (flowStatus == 0x02)   // Overflow / abort
                {
                    return FlowControl.Fail;
                }
                return FlowControl.ContinueToSend(incoming.frame[header + 1], DecodeStMinMicros(incoming.frame[header + 2]));
            }

            return FlowControl.Fail;
        }

        /// <summary>
        /// Push mode: wait for the reader to pass on a Flow Control. Each wait lasts the channel's
        /// receive timeout; a "wait" status from the ECU starts another one.
        /// </summary>
        private async Task<FlowControl> WaitForPushedFlowControl(int header)
        {
            this.waitingForFlowControl = true;
            try
            {
                for (int attempt = 0; attempt < MaxFlowControlAttempts; attempt++)
                {
                    (bool ok, byte[] frame) = await this.flowControls.DequeueAsync(this.channel.ReceiveTimeoutMilliseconds);
                    if (!ok)
                    {
                        return FlowControl.Fail;
                    }

                    int flowStatus = frame[header] & 0x0F;
                    if (flowStatus == 0x01)   // Wait: keep listening for ContinueToSend
                    {
                        continue;
                    }
                    if (flowStatus == 0x02)   // Overflow / abort
                    {
                        return FlowControl.Fail;
                    }
                    return FlowControl.ContinueToSend(frame[header + 1], DecodeStMinMicros(frame[header + 2]));
                }

                return FlowControl.Fail;
            }
            finally
            {
                this.waitingForFlowControl = false;
            }
        }

        private static long StMinTicks(int stMinMicros)
            => stMinMicros > 0 ? (long)(Stopwatch.Frequency * (stMinMicros / 1_000_000.0)) : 0;

        /// <summary>
        /// Decode an ISO-TP STmin byte: 0x00-0x7F is milliseconds (x1000); 0xF1-0xF9 is 100-900 microseconds.
        /// </summary>
        private static int DecodeStMinMicros(byte raw)
        {
            if (raw <= 0x7F) return raw * 1000;
            if (raw >= 0xF1 && raw <= 0xF9) return (raw - 0xF0) * 100;
            return 0;
        }

        /// <summary>Decoded Flow Control: whether to proceed, and the ECU's block size / separation time.</summary>
        private readonly struct FlowControl
        {
            public bool Ok { get; }
            public int BlockSize { get; }
            public int StMinMicros { get; }

            private FlowControl(bool ok, int blockSize, int stMinMicros)
            {
                this.Ok = ok;
                this.BlockSize = blockSize;
                this.StMinMicros = stMinMicros;
            }

            public static readonly FlowControl Fail = new FlowControl(false, 0, 0);

            public static FlowControl ContinueToSend(int blockSize, int stMinMicros)
                => new FlowControl(true, blockSize, stMinMicros);
        }
    }
}
