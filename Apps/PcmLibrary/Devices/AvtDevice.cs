// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace PcmHacking
{
    /// <summary>
    /// This class encapsulates all code that is unique to the AVT 852 interface.
    /// </summary>
    /// 
    public class AvtDevice : SerialDevice, ICanChannel, ICanTarget
    {
        // One driver, two picker entries: the 838 is VPW-only, the 842/852 also do CAN. They are
        // distinct keys (the picker persists the key and must tell the two apart) but both create this
        // same AvtDevice, which detects the actual model on reset. DeviceType is kept as the 842/852
        // key so existing saved settings still resolve.
        public const string DeviceType = "AVT (838/842/852)";
        public const string DeviceType838 = "AVT 838";
        public short Model = 0; // 0 = unknown or 838, 842, 852

        public static readonly Message AVT_RESET                = new Message(new byte[] { 0xF1, 0xA5 });
        public static readonly Message AVT_ENTER_VPW_MODE       = new Message(new byte[] { 0xE1, 0x33 });
        public static readonly Message AVT_ENTER_CAN_MODE       = new Message(new byte[] { 0xE1, 0x99 });
        // CAN0 setup (AVT-85x manual 7.10). The acceptance-ID command is built at runtime from
        // RxCanId; these are the fixed steps. We run the firmware in raw-frame mode and do ISO-TP
        // in software (IsoTpTransport), since the firmware ISO-15765 mode only delivered the first
        // frame of a multi-frame response.
        public static readonly Message AVT_CAN0_500K            = new Message(new byte[] { 0x73, 0x0A, 0x00, 0x02 }); // CAN0 baud = 500 kbaud
        public static readonly Message AVT_CAN0_IDMASK_MODE4    = new Message(new byte[] { 0x73, 0x2B, 0x00, 0x04 }); // CAN0 ID/Mask mode 4 (16-bit IDs)
        public static readonly Message AVT_CAN0_MASK0_EXACT     = new Message(new byte[] { 0x75, 0x2C, 0x00, 0x00, 0x00, 0x00 }); // CAN0 Mask0 = must-match all bits
        // Mask bits are don't-care when set, so 07FF ignores all 11 ID bits. The 0x40 makes RTR
        // don't-care while leaving IDE must-match, so only 11-bit frames arrive. For monitoring.
        public static readonly Message AVT_CAN0_MASK0_ANY       = new Message(new byte[] { 0x75, 0x2C, 0x40, 0x00, 0x07, 0xFF }); // CAN0 Mask0 = any 11-bit ID
        public static readonly Message AVT_CAN0_ACCEPT_ANY      = new Message(new byte[] { 0x75, 0x2A, 0x00, 0x00, 0x00, 0x00 }); // CAN0 acceptance ID0 = 0
        public static readonly Message AVT_CAN0_ISO15765_OFF    = new Message(new byte[] { 0x73, 0x26, 0x00, 0x00 }); // CAN0 ISO 15765 off (raw frames)
        public static readonly Message AVT_ENABLE_CAN0          = new Message(new byte[] { 0x73, 0x11, 0x00, 0x01 }); // CAN0 normal mode
        public static readonly Message AVT_REQUEST_MODEL        = new Message(new byte[] { 0xF0 });
        public static readonly Message AVT_REQUEST_FIRMWARE     = new Message(new byte[] { 0xB0 });
        public static readonly Message AVT_DISABLE_TX_ACK       = new Message(new byte[] { 0x52, 0x40, 0x00 });
        public static readonly Message AVT_FILTER_DEST          = new Message(new byte[] { 0x52, 0x5B, DeviceId.Tool });
        public static readonly Message AVT_1X_SPEED             = new Message(new byte[] { 0xC1, 0x00 });
        public static readonly Message AVT_4X_SPEED             = new Message(new byte[] { 0xC1, 0x01 });

        // AVT reader strips the header
        public static readonly Message AVT_VPW                  = new Message(new byte[] { 0x07 });       // 91 07
        public static readonly Message AVT_852_IDLE             = new Message(new byte[] { 0x27 });       // 91 27
        public static readonly Message AVT_842_IDLE             = new Message(new byte[] { 0x12 });       // 91 12
        public static readonly Message AVT_FIRMWARE             = new Message(new byte[] { 0x04 });       // 92 04 15 (firmware 1.5)
        public static readonly Message AVT_TX_ACK               = new Message(new byte[] { 0x60 });       // 01 60
        public static readonly Message AVT_FILTER_DEST_OK       = new Message(new byte[] { 0x5B, DeviceId.Tool });// 62 5B F0
        public static readonly Message AVT_DISABLE_TX_ACK_OK    = new Message(new byte[] { 0x40, 0x00 }); // 62 40 00
        public static readonly Message AVT_BLOCK_TX_ACK         = new Message(new byte[] { 0xF3, 0x60 }); // F3 60

        /// <summary>Current bus protocol; drives the send/receive format in this class.</summary>
        /// <remarks>Volatile underneath because the background reader reads it.</remarks>
        protected BusProtocol CurrentProtocol
        {
            get => this.currentProtocol;
            private set => this.currentProtocol = value;
        }

        private volatile BusProtocol currentProtocol = BusProtocol.VPW;

        // CAN target addresses. Default to the standard OBD2 PCM IDs (from the shared CanId
        // constants), but are settable so the command layer can address a different module or ID.
        /// <summary>CAN ID to transmit on (tool to target).</summary>
        public uint TxCanId { get; set; } = CanId.PcmPhysicalRequest;

        /// <summary>CAN ID to accept (target to tool).</summary>
        public uint RxCanId { get; set; } = CanId.PcmPhysicalResponse;

        /// <summary>ISO-TP addressing for transmitted frames.</summary>
        public IsoTpAddressing TxAddressing { get; set; } = IsoTpAddressing.Normal;

        /// <summary>ISO-TP addressing for received frames.</summary>
        public IsoTpAddressing RxAddressing { get; set; } = IsoTpAddressing.Normal;

        /// <summary>Software ISO-TP builds every frame here, so any addressing can be framed.</summary>
        public bool SupportsExtendedAddressing => true;

        /// <summary>No-progress wait the ISO-TP transport applies (the same budget ReadAVTPacket uses).</summary>
        public int ReceiveTimeoutMilliseconds => this.receiveTimeoutMs;

        // Software ISO-TP over this device's raw CAN frames. The AVT firmware can do ISO-TP itself
        // (ISO-15765 mode) but only delivered the first frame of a multi-frame response, so we run
        // it in raw-frame mode and reassemble here, presenting whole payloads like every device.
        private readonly IsoTpTransport isoTp;

        // ---- Background reader ----
        //
        // Once the device is set up the reader is the only thing that reads the port. It reads in
        // bulk and splits the stream into AVT packets, which are framed the same way on VPW and CAN:
        // data packets are bus traffic and go to the message queue (through ISO-TP on CAN), and the
        // rest - the device's own replies and notifications - go to deviceReplies, where
        // ReadAVTPacket takes them.

        // Bytes read from the port that do not yet make a whole packet.
        private readonly List<byte> rxBuffer = new List<byte>();

        // When the last byte arrived, as a Stopwatch timestamp.
        private long lastByteTimestamp;

        // How long an incomplete packet waits for the rest, as the old packet read did.
        private const int PacketBodyTimeoutMilliseconds = 2000;

        // How long one pass of the reader waits for bytes before checking whether it should stop.
        private const int ReaderWaitMilliseconds = 50;

        private readonly AsyncQueue<Response<Message>> deviceReplies = new AsyncQueue<Response<Message>>(64);

        // While monitoring CAN, every frame goes here, whatever its id, for ReceiveCanFrame.
        private readonly AsyncQueue<(uint id, byte[] frame)> monitoredFrames = new AsyncQueue<(uint id, byte[] frame)>(4096);
        private volatile bool monitoring;

        // Set while a CAN configuration command waits for its acknowledgement to finish arriving.
        // The reader drops what it reads unparsed meanwhile, as the configuration code always has.
        private volatile bool drainingConfigAck;

        // One packet on the wire at a time: the reader sends Flow Control while a send may be in
        // progress, and a packet goes out in several writes.
        private readonly SemaphoreSlim writeLock = new SemaphoreSlim(1, 1);

        public AvtDevice(IPort port, ILogger logger) : base(port, logger)
        {
            this.MaxSendSize = 4096+10+2;    // packets up to 4112 but we want 4096 byte data blocks
            this.MaxReceiveSize = 4096+10+2; // with 10 byte header and 2 byte block checksum
            this.Supports4X = true;
            this.SupportsSingleDpidLogging = true;
            this.SupportsStreamLogging = true;

            // The reader hands every frame to the transport, so it never reads the port itself.
            this.isoTp = new IsoTpTransport(this, pushed: true, log: this.Logger.AddDebugMessage);
            this.WatchForLostReplies(this.isoTp);
        }

        public override string GetDeviceType()
        {
            return DeviceType;
        }

        public override async Task<bool> Initialize()
        {
            this.Logger.AddDebugMessage("Initializing " + this.ToString());

            // Initializing resets the device and reads its replies directly, so a reader from an
            // earlier initialization stops first.
            this.StopReader();
            this.rxBuffer.Clear();
            this.deviceReplies.Clear();
            this.monitoring = false;

            Response<Message> m;

            SerialPortConfiguration configuration = new SerialPortConfiguration
            {
                BaudRate = 57600 // default RS232 speed for 838, 842. ignored by the USB 852.
            };
            await this.Port.OpenAsync(configuration);
            await this.Port.DiscardBuffers();

            m = await ResetDevice();
            if (m.Status == ResponseStatus.Error)
            {
                return false;
            }

            this.Logger.AddDebugMessage("Looking for Firmware message");
            if (this.Model == 838)
            {
                await this.Port.Send(AvtDevice.AVT_REQUEST_FIRMWARE.GetBytes()); // we need to request this on 838 but the 852 sends it without being asked. 842 needs testing.
            }

            m = await this.FindResponse(AVT_FIRMWARE);
            if (m.Status == ResponseStatus.Success)
            {
                byte firmware = m.Value.GetBytes()[1];
                int major = firmware >> 4;
                int minor = firmware & 0x0F;
                this.Logger.AddUserMessage("AVT Firmware " + major + "." + minor);
            }
            else
            {
                this.Logger.AddUserMessage("Firmware not found or failed reset");
                this.Logger.AddDebugMessage("Expected " + AVT_FIRMWARE.GetBytes());
                return false;
            }

            // 838 defaults to vpw mode, so dont set it on that device.
            if (this.Model != 838)
            {
                await this.Port.Send(AvtDevice.AVT_ENTER_VPW_MODE.GetBytes());
                m = await FindResponse(AVT_VPW);
                if (m.Status == ResponseStatus.Success)
                {
                    this.Logger.AddDebugMessage("Set VPW Mode");
                }
                else
                {
                    this.Logger.AddUserMessage("Unable to set AVT device to VPW mode");
                    this.Logger.AddDebugMessage("Expected " + AvtDevice.AVT_VPW.ToString());
                    return false;
                }
            }

            await AVTSetup();

            // From here on the reader is the only thing that reads the port.
            this.StartReader();
            return true;
        }

        public async Task<Response<Message>> ResetDevice()
        {
            Response<Message> m;
            this.Logger.AddDebugMessage("Sending 'reset' message.");
            await this.WriteCommand(AvtDevice.AVT_RESET.GetBytes());
            m = await ReadAVTPacket();
            if (m.Status == ResponseStatus.Success)
            {
                switch (m.Value.GetBytes()[0])
                {
                    case 0x27:
                        this.Logger.AddUserMessage("AVT 852 Reset OK");
                        this.Model = 852;
                        break;
                    case 0x12:
                        this.Logger.AddUserMessage("AVT 842 Reset OK");
                        this.Model = 842;
                        break;
                    case 0x07:
                        this.Logger.AddUserMessage("AVT 838 Reset OK");
                        this.Model = 838;
                        this.MaxSendSize = 2048 + 10 + 2;
                        this.MaxReceiveSize = 2048 + 10 + 2;
                        break;
                    default:
                        this.Logger.AddUserMessage("Unknown and unsupported AVT device detected. Please add support and submit a patch!");
                        return Response.Create(ResponseStatus.Error, (Message)null!);
                }
            }
            else
            {
                this.Logger.AddUserMessage("AVT device not found or failed reset");
                return Response.Create(ResponseStatus.Error, (Message)null!);
            }

            return Response.Create(ResponseStatus.Success, m.Value);
        }

        /// <summary>How long ReadAVTPacket waits for the first byte of a packet, in milliseconds.</summary>
        private int receiveTimeoutMs = 1000;

        /// <summary>
        /// Set the receive timeout for the given scenario. Bounds ReadAVTPacket's first-byte wait;
        /// only the scan-probe budget (Detect) differs from the existing 1000 ms default, so normal
        /// operations are unchanged.
        /// </summary>
        protected internal override Task<TimeoutScenario> SetTimeout(TimeoutScenario scenario)
        {
            TimeoutScenario previous = this.currentTimeoutScenario;
            this.currentTimeoutScenario = scenario;
            this.receiveTimeoutMs = (scenario == TimeoutScenario.Detect) ? 500 : 1000;
            return Task.FromResult(previous);
        }

        /// <summary>
        /// This will process incoming messages for up to 500ms looking for a message
        /// </summary>
        public async Task<Response<Message>> FindResponse(Message expected)
        {
            //this.Logger.AddDebugMessage("FindResponse called");

            Stopwatch stopwatch = new Stopwatch();
            stopwatch.Start();

            while(stopwatch.ElapsedMilliseconds < 3000)
            {
                Response<Message> response = await this.ReadAVTPacket();
                if (response.Status == ResponseStatus.Success) 
                    if (Utility.CompareArraysPart(response.Value.GetBytes(), expected.GetBytes()))
                        return Response.Create(ResponseStatus.Success, (Message) response.Value);
                await Task.Delay(100);
            }

            return Response.Create(ResponseStatus.Timeout, (Message) null!);
        }

        /// <summary>
        /// Read an AVT formatted packet from the interface, and return a Response/Message
        /// </summary>
        async private Task<Response<Message>> ReadAVTPacket()
        {
            if (this.ReaderRunning)
            {
                // The reader has already split the stream: bus traffic is in the message queue, and
                // this takes the device's next reply.
                (bool ok, Response<Message> reply) = await this.deviceReplies.DequeueAsync(this.receiveTimeoutMs);
                return ok ? reply : Response.Create(ResponseStatus.Timeout, (Message)null!);
            }

            //this.Logger.AddDebugMessage("Trace: ReadAVTPacket");
            int length = 0;
            bool status = true; // do we have a status byte? (we dont for some 9x init commands)
            byte[] rx = new byte[2]; // we dont read more than 2 bytes at a time

            // Get the first packet byte.
            try
            {
                Stopwatch sw = new Stopwatch();
                sw.Start();
                while (sw.ElapsedMilliseconds < this.receiveTimeoutMs)
                {
                    if (await this.Port.GetReceiveQueueSize() > 0) { break;}
                }
                if (await this.Port.GetReceiveQueueSize() > 0)
                {
                    await this.Port.Receive(rx, 0, 1);
                }
                else
                {
                    this.Logger.AddDebugMessage("Waited 2seconds.. no data present");
                    return Response.Create(ResponseStatus.Timeout, (Message)null!);
                }
            }
            catch (Exception) // timeout exception - log no data, return error.
            {
                this.Logger.AddDebugMessage("No Data");
                return Response.Create(ResponseStatus.Timeout, (Message)null!);
            }

            // read an AVT format length
            switch (rx[0])
            {
                case 0x11:
                    await this.Port.Receive(rx, 0, 1);
                    length = rx[0];
                    break;
                case 0x12:
                    await this.Port.Receive(rx, 0, 1);
                    length = rx[0] << 8;
                    await this.Port.Receive(rx, 0, 1);
                    length += rx[0];
                    break;
                default:
                    //this.Logger.AddDebugMessage("RX: Header " + rx[0].ToString("X2"));
                    int type = rx[0] >> 4;
                    switch (type) {
                        case 0xF: // standard < 16 byte data packet (AVT 838)
                        case 0x0: // standard < 16 byte data packet (AVT 842/852)
                            length = rx[0] & 0x0F;
                            break;
                        case 0x2:
                            length = rx[0] & 0x0F;
                            status = false;
                            break;
                        case 0x3: // Invalid Command
                            length = rx[0] & 0x0F;
                            byte[] r = new byte[length];
                            await this.Port.Receive(r, 0, 1);
                            this.Logger.AddDebugMessage("AVT: invalid command. Packet that began with  " + r.ToHex() + " was rejected by the AVT");
                            return Response.Create(ResponseStatus.Error, new Message(r));
                        case 0x6: // avt filter
                            length = rx[0] & 0x0F;
                            status = false;
                            break;
                        case 0x8: // high speed notifications
                            length = rx[0] & 0x0F;
                            length--;
                            status = false;
                            break;
                        case 0x9: // init and version
                            length = rx[0] & 0x0F;
                            status = false;
                            break;
                        case 0xC: // C1 01 for 4x OK
                            length = rx[0] & 0x0F;
                            status = false;
                            break;
                        default:
                            this.Logger.AddDebugMessage("AVT: unhandled packet type " + type + ". Add support to ReadAVTPacket()");
                            status = false; // all non-zero high nibble type bytes have no status
                            break;
                    }
                    break;
            }

            // CAN receive frames carry no VPW-style status byte: the byte after the length is the
            // flags/channel byte. Never strip a status byte in CAN mode or the ID and payload shift.
            if (this.CurrentProtocol == BusProtocol.Can500k)
            {
                status = false;
            }

            // if we need to get check and discard the status byte
            if (status == true)
            {
                length--;
                await this.Port.Receive(rx, 0, 1);
                if (rx[0] != 0) this.Logger.AddDebugMessage("AVT: bad packet status: " + rx[0].ToString("X2"));
            }

            if (length <= 0) {
                this.Logger.AddDebugMessage("Not reading " + length + " byte packet");
                return Response.Create(ResponseStatus.Error, (Message)null!);
            }

            // build a complete packet
            byte[] receive = new byte[length];
            byte[] packet = new byte[length];
            int bytes;
            DateTime start = DateTime.Now;
            DateTime stop = start + TimeSpan.FromSeconds(2);
            for (int i = 0; i < length; )
            {
                if (DateTime.Now > stop) return Response.Create(ResponseStatus.Timeout, (Message)null!);
                bytes = await this.Port.Receive(receive, 0, length);
                Buffer.BlockCopy(receive, 0, packet, i, bytes);
                i += bytes;
            }
            
            //this.Logger.AddDebugMessage("Total Length=" + length + " RX: " + packet.ToHex());
            return Response.Create(ResponseStatus.Success, new Message(packet));
        }

        /// <summary>
        /// Convert a Message to an AVT formatted transmit, and send to the interface
        /// </summary>
        async private Task<Response<Message>> SendAVTPacket(Message message)
        {
            //this.Logger.AddDebugMessage("Trace: SendAVTPacket");

            byte[] txb = { 0x12 };
            int length = message.GetBytes().Length;

            await this.writeLock.WaitAsync();
            try
            {
                if (length > 0xFF)
                {
                    await this.Port.Send(txb);
                    txb[0] = unchecked((byte)(length >> 8));
                    await this.Port.Send(txb);
                    txb[0] = unchecked((byte)(length & 0xFF));
                    await this.Port.Send(txb);
                }
                else if (length > 0x0F)
                {
                    txb[0] = (byte)(0x11);
                    await this.Port.Send(txb);
                    txb[0] = unchecked((byte)(length & 0xFF));
                    await this.Port.Send(txb);
                }
                else
                {
                    txb[0] = unchecked((byte)(length & 0x0F));
                    await this.Port.Send(txb);
                }

                //this.Logger.AddDebugMessage("send: " + message.GetBytes().ToHex());
                await this.Port.Send(message.GetBytes());
                this.NotePortActivity();
            }
            finally
            {
                this.writeLock.Release();
            }

            return Response.Create(ResponseStatus.Success, message);
        }

        /// <summary>
        /// Configure AVT to return only packets targeted to the tool (Device ID F0), and disable transmit acks
        /// </summary>
        async private Task<Response<Boolean>> AVTSetup()
        {
            //this.Logger.AddDebugMessage("AVTSetup called");

            this.Logger.AddDebugMessage("Disable AVT Acks");
            await this.WriteCommand(AVT_DISABLE_TX_ACK.GetBytes());
            Response<Message> m = await this.FindResponse(AVT_DISABLE_TX_ACK_OK);
            if (m.Status == ResponseStatus.Success)
            {
                this.Logger.AddDebugMessage("AVT Acks disabled");
            }
            else
            {
                this.Logger.AddUserMessage("Could not disable ACKs");
                this.Logger.AddDebugMessage("Expected " + AVT_DISABLE_TX_ACK_OK.ToString());
                return Response.Create(ResponseStatus.Error, false);
            }

            this.Logger.AddDebugMessage("Configure AVT filter");
            await this.WriteCommand(AVT_FILTER_DEST.GetBytes());
            m = await this.FindResponse(AVT_FILTER_DEST_OK);
            if (m.Status == ResponseStatus.Success)
            {
                this.Logger.AddDebugMessage("AVT filter configured");
            }
            else
            {
                this.Logger.AddUserMessage("Could not configure AVT filter");
                this.Logger.AddDebugMessage("Expected " + AVT_FILTER_DEST_OK.ToString());
                return Response.Create(ResponseStatus.Error, false);
            }

            return Response.Create(ResponseStatus.Success, true);
        }

        /// <summary>
        /// Send a message, wait for a response, return the response.
        /// </summary>
        protected internal override async Task<bool> SendMessage(Message message)
        {
            if (this.CurrentProtocol == BusProtocol.Can500k)
            {
                // Log the whole payload once; the individual ISO-TP frames are plumbing.
                this.LogSentCan(message);
                return await this.isoTp.SendMessage(message);
            }

            this.LogSent(message);
            await SendAVTPacket(message);
            return true;
        }

        /// <summary>
        /// Only before the reader starts, which is before any CAN traffic: read one VPW packet and
        /// queue it.
        /// </summary>
        protected async override Task Receive()
        {
            Response<Message> response = await ReadAVTPacket();
            if (response.Status == ResponseStatus.Success)
            {
                this.Enqueue(response.Value);
                return;
            }

            this.Logger.AddDebugMessage("AVT: no message waiting.");
        }

        /// <inheritdoc/>
        protected override int ReaderReceiveTimeoutMilliseconds => this.receiveTimeoutMs;

        /// <summary>
        /// One pass of the background reader: take whatever bytes have arrived and handle each
        /// whole packet.
        /// </summary>
        protected override async Task ReadOnce(CancellationToken cancellationToken)
        {
            int available = await this.WaitForBytes(ReaderWaitMilliseconds, cancellationToken);
            if (available > 0)
            {
                byte[] buffer = new byte[available];
                int read = await this.Port.Receive(buffer, 0, available);
                if (read > 0)
                {
                    Interlocked.Exchange(ref this.lastByteTimestamp, Stopwatch.GetTimestamp());

                    if (this.drainingConfigAck)
                    {
                        // A CAN configuration acknowledgement is arriving: see SendCanConfig.
                        this.rxBuffer.Clear();
                        return;
                    }

                    for (int i = 0; i < read; i++)
                    {
                        this.rxBuffer.Add(buffer[i]);
                    }
                }
            }

            while (this.TryTakePacket(out byte header, out byte[] payload, out bool isData))
            {
                await this.HandlePacket(header, payload, isData);
            }

            if (this.rxBuffer.Count == 0)
            {
                return;
            }

            long sinceLastByte = Stopwatch.GetTimestamp() - Interlocked.Read(ref this.lastByteTimestamp);
            if (sinceLastByte * 1000 / Stopwatch.Frequency > PacketBodyTimeoutMilliseconds)
            {
                this.Logger.AddDebugMessage($"AVT: dropped {this.rxBuffer.Count} bytes of an incomplete packet: {this.rxBuffer.ToArray().ToHex()}");
                this.rxBuffer.Clear();
            }
            else
            {
                // A packet is part way in: the conversation is still moving.
                this.NoteProgress();
            }
        }

        /// <summary>
        /// Take one whole packet from the front of <see cref="rxBuffer"/>. Returns false until the
        /// whole packet has arrived.
        /// </summary>
        private bool TryTakePacket(out byte header, out byte[] payload, out bool isData)
        {
            header = 0;
            payload = Array.Empty<byte>();
            isData = false;

            if (this.rxBuffer.Count == 0 ||
                !this.TryDecodePacketLength(out int headerLength, out int payloadLength, out isData))
            {
                return false;
            }

            int total = headerLength + payloadLength;
            if (this.rxBuffer.Count < total)
            {
                return false;
            }

            header = this.rxBuffer[0];
            payload = new byte[payloadLength];
            this.rxBuffer.CopyTo(headerLength, payload, 0, payloadLength);
            this.rxBuffer.RemoveRange(0, total);
            return true;
        }

        /// <summary>
        /// Sort one packet: bus traffic goes to the message queue (through ISO-TP on CAN), and the
        /// device's own replies and notifications go to <see cref="deviceReplies"/>.
        /// </summary>
        private async Task HandlePacket(byte header, byte[] payload, bool isData)
        {
            if (!isData)
            {
                this.deviceReplies.Enqueue(this.DescribeDeviceReply(header, payload));
                return;
            }

            if (this.CurrentProtocol == BusProtocol.Can500k)
            {
                await this.HandleCanFrame(payload);
                return;
            }

            // VPW: the first byte is the receive status, which is zero for a clean frame.
            if (payload.Length > 0 && payload[0] != 0)
            {
                this.Logger.AddDebugMessage("AVT: bad packet status: " + payload[0].ToString("X2"));
            }

            if (payload.Length < 2)
            {
                this.Logger.AddDebugMessage("Not reading " + (payload.Length - 1) + " byte packet");
                return;
            }

            byte[] frame = new byte[payload.Length - 1];
            Buffer.BlockCopy(payload, 1, frame, 0, frame.Length);
            this.Enqueue(new Message(frame));
        }

        /// <summary>
        /// The reply ReadAVTPacket hands back for a packet that is not bus traffic, with the same
        /// log lines it has always written.
        /// </summary>
        private Response<Message> DescribeDeviceReply(byte header, byte[] payload)
        {
            int type = header >> 4;
            switch (type)
            {
                case 0x3:
                    this.Logger.AddDebugMessage("AVT: invalid command. Packet that began with  " + payload.ToHex() + " was rejected by the AVT");
                    return Response.Create(ResponseStatus.Error, new Message(payload));

                case 0x2:
                case 0x6:
                case 0x8:
                case 0x9:
                case 0xC:
                    break;

                default:
                    this.Logger.AddDebugMessage("AVT: unhandled packet type " + type + ". Add support to the AVT reader");
                    break;
            }

            if (payload.Length == 0)
            {
                this.Logger.AddDebugMessage("Not reading 0 byte packet");
                return Response.Create(ResponseStatus.Error, (Message)null!);
            }

            // Rare outside setup, and the only record of what the interface said.
            this.Logger.AddDebugMessage($"AVT: {header:X2} {payload.ToHex()}");
            return Response.Create(ResponseStatus.Success, new Message(payload));
        }

        /// <summary>
        /// One received CAN frame, as [flags|channel][id_hi][id_lo][data]: to the monitor, or to
        /// ISO-TP and then the queue.
        /// </summary>
        private async Task HandleCanFrame(byte[] payload)
        {
            if (payload.Length < 3)
            {
                // Too short to carry an id: a transmit ack, or a runt.
                this.CountDropped();
                return;
            }

            uint id = (uint)(((payload[1] << 8) | payload[2]) & 0x7FF);
            byte[] frame = new byte[payload.Length - 3];
            Buffer.BlockCopy(payload, 3, frame, 0, frame.Length);

            if (this.monitoring)
            {
                this.monitoredFrames.Enqueue((id, frame));
                return;
            }

            // The address check by CAN id happens here, frame by frame, before anything is put
            // together.
            (bool ours, Message? message) = await this.isoTp.OnFrame(id, frame);
            if (!ours)
            {
                this.CountDropped();
                return;
            }

            if (message == null)
            {
                // Part of a message, or flow control for a send: the conversation is still moving.
                this.NoteProgress();
                return;
            }

            // Report the reassembled payload once; the ISO-TP frames are hidden.
            this.Enqueue(message, this.DescribeReceivedCan);
        }

        /// <summary>
        /// Send interface command bytes as they are, one command on the wire at a time.
        /// </summary>
        private async Task WriteCommand(byte[] command)
        {
            await this.writeLock.WaitAsync();
            try
            {
                await this.Port.Send(command);
                this.NotePortActivity();
            }
            finally
            {
                this.writeLock.Release();
            }
        }
        
        /// <summary>
        /// Set the interface to low (false) or high (true) speed
        /// </summary>
        /// <remarks>
        /// The caller must also tell the PCM to switch speeds
        /// </remarks>
        protected override async Task<bool> SetVPWSpeedInternal(VPWSpeed newSpeed)
        {

            if (newSpeed == VPWSpeed.Standard)
            {
                this.Logger.AddDebugMessage("AVT setting VPW 1X");
                await this.WriteCommand(AvtDevice.AVT_1X_SPEED.GetBytes());
                await ReadAVTPacket(); // C1 00 (switched to 1x)
            }
            else
            {
                await ReadAVTPacket(); // 23 83 00 20 AVT generated response from generic PCM switch high speed command in Vehicle.cs
                this.Logger.AddDebugMessage("AVT setting VPW 4X");
                await this.WriteCommand(AvtDevice.AVT_4X_SPEED.GetBytes());
                await ReadAVTPacket(); // C1 01 (switched to 4x)
            }

            return true;
        }

        protected internal override void ClearMessageBuffer()
        {
            if (this.ReaderRunning)
            {
                // The reader owns the port and keeps it empty; discarding under it would cut a
                // packet in half. Stale device replies are what is left to clear.
                this.deviceReplies.Clear();
                return;
            }

            this.rxBuffer.Clear();
            this.Port.DiscardBuffers();
            System.Threading.Thread.Sleep(50);
        }

        // This needs testing, but in theory should work.
        protected internal override async Task<byte?> ReadBroadcastState(byte command)
        {
            this.ClearMessageQueue();
            Message incoming = await ReceiveMessage();
            return MatchBroadcast(incoming, command);
        }

        // There might be a better way to achieve this with AVT.
        public async override Task<bool> CheckDeviceConnection()
        {
            Response<Message> m = await ResetDevice();
            if (m.Status == ResponseStatus.Error)
            {
                return false;
            }
            return true;
        }

        /// <summary>VPW and CAN 500k can both be monitored on this device.</summary>
        public override IReadOnlyList<BusProtocol> MonitorableProtocols { get; } = new[] { BusProtocol.VPW, BusProtocol.Can500k };

        /// <summary>
        /// Begin monitoring. The destination filter set at startup only passes frames addressed to
        /// the tool, so a passive monitor would see its own conversation rather than the bus.
        /// </summary>
        protected internal override async Task<bool> BeginMonitor(BusProtocol protocol)
        {
            if (!await this.SetProtocol(protocol))
            {
                return false;
            }

            if (protocol == BusProtocol.VPW)
            {
                await this.SetBusFilters(BusFilters.All);
            }
            else if (protocol == BusProtocol.Can500k)
            {
                // CAN filters by acceptance id rather than by a header byte, so the common filter
                // API has nothing to say here: open the acceptance mask instead.
                //
                // Mask first. An acceptance id of zero against the exact-match mask still in place
                // accepts nothing at all, so the other order leaves the device deaf in between -
                // and permanently so if anything interrupts the pair.
                await SendCanConfig(AVT_CAN0_MASK0_ANY.GetBytes(), "CAN0 mask0 any 11-bit id");
                await SendCanConfig(AVT_CAN0_ACCEPT_ANY.GetBytes(), "CAN0 accept any id");

                // From here every frame goes to ReceiveCanFrame rather than ISO-TP.
                this.monitoredFrames.Clear();
                this.monitoring = true;
            }

            return true;
        }

        protected internal override async Task EndMonitor()
        {
            this.monitoring = false;
            this.monitoredFrames.Clear();

            if (this.CurrentProtocol == BusProtocol.VPW)
            {
                await this.RestoreBusFilters();
            }
            else if (this.CurrentProtocol == BusProtocol.Can500k)
            {
                await SendCanConfig(BuildAcceptIdCommand(this.RxCanId), $"CAN0 accept ID {this.RxCanId:X3}");
                await SendCanConfig(AVT_CAN0_MASK0_EXACT.GetBytes(), "CAN0 mask0 exact-match");
            }
        }

        /// <summary>
        /// Install receive filters, using the destination match byte (AVT-85x manual 11.3).
        /// </summary>
        /// <remarks>
        /// The firmware matches on one destination byte, where zero means don't care. So a set
        /// naming a single destination becomes that byte, and anything wider clears the filter and
        /// lets the software sort out the extra traffic.
        ///
        /// There is a source match byte alongside it (5C), AND'ed with this one. Nothing here sets
        /// it, so it stays at its don't-care default.
        /// </remarks>
        protected internal override async Task<bool> SetBusFilters(IReadOnlyList<BusFilter> filters)
        {
            // Null once disposed, and this runs on paths that can outlive the window closing.
            if (this.CurrentProtocol != BusProtocol.VPW || this.Port == null)
            {
                return false;
            }

            byte destination = 0x00;
            if (BusFilters.TryGetDestinations(filters, out IReadOnlyList<byte> destinations) &&
                destinations.Count == 1)
            {
                destination = destinations[0];
            }

            await this.WriteCommand(new byte[] { 0x52, 0x5B, destination });

            Response<Message> confirmation =
                await this.FindResponse(new Message(new byte[] { 0x5B, destination }));

            if (confirmation.Status != ResponseStatus.Success)
            {
                this.Logger.AddDebugMessage($"AVT filter: {destination:X2} was not accepted.");
                return false;
            }

            this.Logger.AddDebugMessage(destination == 0x00
                ? "AVT filter: off, so all traffic is delivered"
                : $"AVT filter: destination {destination:X2}");

            return true;
        }

        protected internal override Task<bool> RestoreBusFilters()
        {
            return this.CurrentProtocol == BusProtocol.VPW
                ? this.SetBusFilters(BusFilters.VPW)
                : Task.FromResult(true);
        }

        /// <summary>
        /// What the user is told when the app asks an AVT 838 for CAN, with the recommended interface
        /// linked (<see cref="DeviceCatalog.RecommendedDeviceLinks"/>).
        /// </summary>
        internal static readonly string Avt838CanNotSupportedMessage =
            "The AVT 838 is VPW only and cannot be used with CAN-bus PCMs. For CAN, use an AVT 842 or 852, " +
            "or the recommended device, " + DeviceCatalog.RecommendedDeviceLinks;

        // True once the user has been told this AVT 838 cannot use CAN.
        private bool canRefusalReported;

        /// <summary>
        /// Select the bus protocol the device communicates on. For CAN the AVT enters CAN mode and
        /// is configured for 500 kbaud raw frames; software ISO-TP (IsoTpTransport) does the
        /// segmentation and reassembly.
        /// </summary>
        protected internal override async Task<bool> SetProtocol(BusProtocol protocol)
        {
            if (protocol == this.CurrentProtocol)
            {
                return true;
            }

            if (protocol == BusProtocol.Can500k)
            {
                // The 838 is VPW-only hardware; only the 842 and 852 have a CAN transceiver. Fail with
                // a clear reason rather than sending a CAN command the 838 cannot honour and relying on
                // it to reject it. Detection asks again at every connection poll, so the reason is
                // given once, as the ELM's is.
                if (this.Model == 838)
                {
                    if (!this.canRefusalReported)
                    {
                        this.canRefusalReported = true;
                        this.Logger.AddUserMessageWithLinks(Avt838CanNotSupportedMessage);
                    }

                    return false;
                }

                if (this.ReaderRunning)
                {
                    this.deviceReplies.Clear();
                }
                else
                {
                    await this.Port.DiscardBuffers();
                }

                await this.WriteCommand(AVT_ENTER_CAN_MODE.GetBytes());
                Response<Message> m = await ReadAVTPacket();
                if (m.Status != ResponseStatus.Success)
                {
                    this.Logger.AddUserMessage("AVT: unable to enter CAN mode.");
                    return false;
                }

                this.CurrentProtocol = BusProtocol.Can500k;

                // The config-command acknowledgements (8x ...) don't match the VPW packet shapes
                // ReadAVTPacket parses, so SendCanConfig drains them rather than parsing.
                await SendCanConfig(AVT_CAN0_500K.GetBytes(),            "CAN0 500 kbaud");
                await SendCanConfig(AVT_CAN0_IDMASK_MODE4.GetBytes(),    "CAN0 ID/Mask mode 4");
                await SendCanConfig(BuildAcceptIdCommand(this.RxCanId),  $"CAN0 accept ID {this.RxCanId:X3}");
                await SendCanConfig(AVT_CAN0_MASK0_EXACT.GetBytes(),     "CAN0 mask0 exact-match");
                await SendCanConfig(AVT_CAN0_ISO15765_OFF.GetBytes(),    "CAN0 ISO 15765 off (raw frames)");
                await SendCanConfig(AVT_ENABLE_CAN0.GetBytes(),          "CAN0 enable");

                this.Supports4X = false;
                this.Logger.AddDebugMessage($"AVT CAN0 ready: 500k, tx {this.TxCanId:X3}, rx {this.RxCanId:X3}, software ISO-TP.");
                return true;
            }

            if (protocol == BusProtocol.VPW)
            {
                if (this.Model != 838)
                {
                    await this.WriteCommand(AVT_ENTER_VPW_MODE.GetBytes());
                    Response<Message> m = await FindResponse(AVT_VPW);
                    if (m.Status != ResponseStatus.Success)
                    {
                        this.Logger.AddUserMessage("AVT: unable to re-enter VPW mode.");
                        return false;
                    }
                }

                // Restore the VPW flag before AVTSetup so its packet reads use VPW framing.
                this.CurrentProtocol = BusProtocol.VPW;
                await AVTSetup();
                this.Supports4X = true;
                return true;
            }

            return false;
        }

        /// <summary>
        /// Build the AVT "set CAN0 acceptance ID0" command (75 2A 00 00 idHi idLo) for an 11-bit ID,
        /// right-justified in 16 bits (e.g. 0x7E8 -> 07 E8).
        /// </summary>
        private static byte[] BuildAcceptIdCommand(uint canId)
        {
            ushort id = (ushort)(canId & 0x7FF);
            return new byte[] { 0x75, 0x2A, 0x00, 0x00, (byte)(id >> 8), (byte)id };
        }

        /// <summary>
        /// Send an AVT CAN configuration command and drain its acknowledgement (an 8x echo that
        /// doesn't fit the VPW packet shapes ReadAVTPacket parses), consuming bytes until the line
        /// goes quiet so the receive stream stays aligned.
        /// </summary>
        private async Task SendCanConfig(byte[] command, string description)
        {
            // Null once the device has been disposed - closing the window during a configuration
            // sequence, for instance, which is long enough to be interrupted.
            IPort port = this.Port;
            if (port == null)
            {
                return;
            }

            if (this.ReaderRunning)
            {
                // The reader drops what it reads until the line has been quiet as long as below.
                this.drainingConfigAck = true;
                try
                {
                    Interlocked.Exchange(ref this.lastByteTimestamp, Stopwatch.GetTimestamp());
                    await this.WriteCommand(command);

                    Stopwatch drain = Stopwatch.StartNew();
                    while (drain.ElapsedMilliseconds < 1000)
                    {
                        long quiet = Stopwatch.GetTimestamp() - Interlocked.Read(ref this.lastByteTimestamp);
                        if (quiet * 1000 / Stopwatch.Frequency >= 150)
                        {
                            break;
                        }

                        await Task.Delay(10);
                    }
                }
                finally
                {
                    this.drainingConfigAck = false;
                }

                this.Logger.AddDebugMessage("AVT CAN config: " + description);
                return;
            }

            await port.Send(command);

            byte[] scratch = new byte[1];
            Stopwatch idle = Stopwatch.StartNew();
            Stopwatch total = Stopwatch.StartNew();

            // Bounded on the gap since the last byte and on the whole drain. Waiting for the line
            // to go quiet is enough while configuring a bus nobody is listening to yet, but this
            // also runs when monitoring is switched off, with frames still arriving - and then the
            // line never goes quiet and the idle timer restarts for ever.
            while (idle.ElapsedMilliseconds < 150 && total.ElapsedMilliseconds < 1000)
            {
                if (await port.GetReceiveQueueSize() > 0)
                {
                    await port.Receive(scratch, 0, 1);
                    idle.Restart();
                }
            }

            this.Logger.AddDebugMessage("AVT CAN config: " + description);
        }

        /// <summary>
        /// Transmit one raw CAN frame via the AVT. Command content is [channel][id_hi][id_lo][data];
        /// channel 0x00 selects CAN0 raw-frame mode. SendAVTPacket prepends the AVT length prefix.
        /// </summary>
        public async Task SendCanFrame(uint canId, byte[] framePayload)
        {
            byte[] packet = new byte[3 + framePayload.Length];
            packet[0] = 0x00;
            packet[1] = (byte)(canId >> 8);
            packet[2] = (byte)canId;
            Buffer.BlockCopy(framePayload, 0, packet, 3, framePayload.Length);
            await SendAVTPacket(new Message(packet));
        }

        /// <summary>
        /// Take one raw CAN frame while monitoring. Receive format (timestamps off) is
        /// [flags|channel][id_hi][id_lo][data]. Returns (0, empty) on timeout.
        /// </summary>
        /// <remarks>
        /// The background reader splits the stream and, while monitoring, queues every frame here.
        /// ISO-TP does not call this: the reader hands frames to it directly.
        /// </remarks>
        public async Task<(uint id, byte[] frame)> ReceiveCanFrame()
        {
            if (!this.ReaderRunning)
            {
                // CAN is only reachable through SetProtocol, after initialization starts the reader.
                return (0u, Array.Empty<byte>());
            }

            (bool ok, (uint id, byte[] frame) received) = await this.monitoredFrames.DequeueAsync(this.receiveTimeoutMs);
            return ok ? received : (0u, Array.Empty<byte>());
        }

        /// <summary>
        /// Decode the AVT length prefix at the front of <see cref="rxBuffer"/>, using the framing
        /// rules ReadAVTPacket uses. Reports the header byte count, the payload byte count, and
        /// whether the packet is bus traffic. In CAN mode a data packet is
        /// [flags|channel][id_hi][id_lo][data]; on VPW it is a status byte and the frame. Returns
        /// false when too few bytes are buffered to know the full length.
        /// </summary>
        private bool TryDecodePacketLength(out int headerLength, out int payloadLength, out bool isData)
        {
            headerLength = 0;
            payloadLength = 0;
            isData = false;

            byte first = this.rxBuffer[0];
            switch (first)
            {
                case 0x11: // length in the next byte
                    if (this.rxBuffer.Count < 2) return false;
                    headerLength = 2;
                    payloadLength = this.rxBuffer[1];
                    isData = true;
                    return true;

                case 0x12: // length in the next two bytes
                    if (this.rxBuffer.Count < 3) return false;
                    headerLength = 3;
                    payloadLength = (this.rxBuffer[1] << 8) | this.rxBuffer[2];
                    isData = true;
                    return true;

                default:
                    int type = first >> 4;
                    int low = first & 0x0F;
                    headerLength = 1;
                    switch (type)
                    {
                        case 0x0: // standard short data packet (842/852)
                        case 0xF: // standard short data packet (838)
                            payloadLength = low;
                            isData = true;
                            break;

                        case 0x8: // high-speed notification: the low nibble counts one extra
                            payloadLength = low - 1;
                            break;

                        default: // 0x2/0x3/0x6/0x9/0xC acks and notifications
                            payloadLength = low;
                            break;
                    }

                    if (payloadLength < 0) payloadLength = 0;
                    return true;
            }
        }
    }
}
