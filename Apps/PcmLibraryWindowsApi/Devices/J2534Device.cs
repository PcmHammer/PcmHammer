// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using J2534DotNet;
using Microsoft.Win32;
using System.Runtime.InteropServices;

namespace PcmHacking
{
    /// <summary>
    /// This class encapsulates all code that is unique to the AVT 852 interface.
    /// </summary>
    ///
    class J2534Device : Device, ICanTarget, ICanChannel
    {
        /// <summary>
        /// Configuration settings
        /// </summary>
        public int ReadTimeout = 3000;
        public int WriteTimeout = 2000;

        // A J2534 ISO15765 (CAN) WriteMsgs blocks until the whole segmented multi-frame transfer is
        // confirmed by the receiver's flow control. A multi-KB kernel/flash block on a slower device
        // (e.g. Mongoose) can take longer than the 2 s VPW WriteTimeout, which made WriteMsgs return
        // ERR_TIMEOUT even though the transfer completed and the PCM ack'd - the late ack then leaked
        // into the next exchange and looked like an unexpected response. WriteMsgs returns the instant
        // the transfer finishes, so this larger ceiling costs nothing on success; it only prevents a
        // premature false "send failed" while a large CAN block is still in flight.
        public int CanWriteTimeout = 8000;

        /// <summary>
        /// variety of properties used to id channels, fitlers and status
        /// </summary>
        private J2534_Struct J2534Port;
        public List<ulong> Filters = [];
        private int DeviceID;
        private int ChannelID;
        private ProtocolID Protocol;
        public bool IsProtocolOpen;
        public bool IsJ2534Open;

        /// <summary>
        /// Whether THIS device loaded the driver library.
        /// </summary>
        /// <remarks>
        /// Distinct from <see cref="IsLoaded"/>, which asks whether the DLL is present in the
        /// process - a process-wide fact that says nothing about who put it there. Initialize used
        /// the process-wide answer to decide instance-level teardown, so a second device on the same
        /// driver would see "loaded", find its own open flags false, and free the library out from
        /// under the first device's live connection.
        /// </remarks>
        private bool loadedByThisDevice;
        private const string PortName = "J2534";
        private const uint MessageFilter = 0x6CF010;
        public string ToolName = "";

        /// <summary>Current bus protocol; drives send/receive formatting for this device.</summary>
        private volatile BusProtocol CurrentProtocol = BusProtocol.VPW;

        /// <summary>Id of the extra pass-all filter installed while monitoring; -1 when not monitoring.</summary>
        private int monitorFilterId = -1;

        /// <summary>True while the channel is in raw CAN mode for monitoring (not ISO15765).</summary>
        private volatile bool monitoringRawCan;

        // Software ISO-TP for CAN. Some J2534 firmware (e.g. OBDX) mishandles the kernel read reply
        // (a 0x75 single frame followed by a 0x36 multi-frame block), never surfacing the reassembled
        // block. Driving ISO-TP on the PC over a raw CAN channel avoids that. Flip to false to use the
        // device's native ISO15765 instead.
        private static readonly bool UseSoftwareIsoTpForCan = true;
        private volatile bool softwareIsoTp;
        private readonly IsoTpTransport isoTp;

        // The background reader takes up to this many messages from the driver per call.
        private const int ReaderBatchSize = 32;

        // How long the reader's ReadMsgs waits for a first message. Zero, as J2534 intends: return
        // what the driver holds without waiting. Raised to ShortReaderTimeoutMilliseconds for a
        // driver that shows it reads nothing with a zero timeout; see ReadOnce.
        private const int ShortReaderTimeoutMilliseconds = 1;
        private int readerTimeoutMilliseconds = 0;

        // While monitoring raw CAN, every frame goes here, whatever its id, for ReceiveCanFrame.
        private readonly AsyncQueue<(uint id, byte[] frame)> monitoredFrames = new AsyncQueue<(uint id, byte[] frame)>(4096);

        // The last read error the reader reported, so a persistent one is logged once, not every pass.
        private J2534Err lastReaderError = J2534Err.STATUS_NOERROR;

        // CAN target addresses; default from the shared CanId constants, settable so the command
        // layer can address a different module or id.
        /// <summary>CAN ID to transmit to (tool to target).</summary>
        public uint TxCanId { get; set; } = CanId.PcmPhysicalRequest;

        /// <summary>CAN ID to accept (target to tool).</summary>
        public uint RxCanId { get; set; } = CanId.PcmPhysicalResponse;

        /// <summary>ISO-TP addressing for transmitted frames.</summary>
        public IsoTpAddressing TxAddressing { get; set; } = IsoTpAddressing.Normal;

        /// <summary>ISO-TP addressing for received frames.</summary>
        public IsoTpAddressing RxAddressing { get; set; } = IsoTpAddressing.Normal;

        /// <summary>
        /// ISO15765 extended addressing is part of the J2534 API: the address extension follows the
        /// CAN id in the message data and the transmit carries ISO15765_ADDR_TYPE.
        /// </summary>
        public bool SupportsExtendedAddressing => true;

        /// <summary>ICanChannel: how long the software ISO-TP transport waits for a frame on our id.</summary>
        public int ReceiveTimeoutMilliseconds => this.ReadTimeout;

        /// <summary>
        /// global error variable for reading/writing. (Could be done on the fly)
        /// TODO, keep record of all errors for debug
        /// </summary>
        public J2534Err OBDError;

        /// <summary>
        /// J2534 has two parts.
        /// J2534device which has the supported protocols ect as indicated by dll and registry.
        /// J2534extended which is al the actual commands and functions to be used. 
        /// </summary>
        struct J2534_Struct
        {
            public J2534 Functions;
            public J2534DotNet.J2534Device LoadedDevice;
        }

        public J2534Device(J2534DotNet.J2534Device jport, ILogger logger) : base(logger)
        {
            J2534Port = new J2534_Struct();
            J2534Port.Functions = new J2534();
            J2534Port.LoadedDevice = jport;

            // The reader hands every frame to the transport, so it never reads the driver itself.
            this.isoTp = new IsoTpTransport(this, pushed: true, log: this.Logger.AddDebugMessage);
            this.WatchForLostReplies(this.isoTp);

            // Reduced from 4096+12 for the MDI2
            this.MaxSendSize = 2048 + 12;    // J2534 Standard is 4KB
            this.MaxReceiveSize = 2048 + 12; // J2534 Standard is 4KB
            this.Supports4X = true;
            this.SupportsSingleDpidLogging = true;
            this.SupportsStreamLogging = true;
        }

        protected override void Dispose(bool disposing)
        {
            // Only when disposed properly. Closing the tool calls into the vendor's J2534 DLL, and
            // on the finalizer thread that happens during process teardown, when the DLL may already
            // be unloaded - the call then comes back as an AccessViolationException, which is a
            // corrupted-state exception that no catch block here can stop. A device the process is
            // abandoning anyway is released by Windows when it exits, so there is nothing to lose by
            // leaving it; a device disposed while the app keeps running is still closed properly.
            if (!disposing)
            {
                return;
            }

            // The reader calls into the driver, so it stops before the driver is closed and unloaded.
            this.StopReader();

            if (this.IsJ2534Open)
            {
                // Unloads the library on its way out.
                this.DisconnectTool();
            }
            else if (this.loadedByThisDevice)
            {
                // The driver was loaded but the tool was never opened, or has been closed already.
                this.CloseLibrary();
            }
        }

        /// <summary>
        /// The driver's name and how it is reached, as a serial device says "on COM5":
        /// "OBDX Pro GT on J2534".
        /// </summary>
        public override string ToString()
        {
            string deviceName = this.J2534Port.LoadedDevice?.Name ?? string.Empty;
            if (deviceName.Length == 0)
            {
                return "J2534 Device";
            }

            // A driver whose name already says J2534 (PCMHacking SLCAN J2534) needs no "on J2534".
            return deviceName.IndexOf(PortName, StringComparison.OrdinalIgnoreCase) >= 0
                ? deviceName
                : deviceName + " on " + PortName;
        }

        public override string GetDeviceType()
        {
            return PortName;
        }

        // This needs to return Task<bool> for consistency with the Device base class.
        // However it doesn't do anything asynchronous, so to make the code more readable
        // it just wraps a private method that does the real work and returns a bool.
        public override async Task<bool> Initialize()
        {
            // Initializing again closes the tool and unloads the driver, which the reader must not be
            // calling into while it happens.
            this.StopReader();

            try
            {
                bool initialized = await Task.FromResult(this.InitializeInternal());
                if (initialized)
                {
                    // From here on the reader is the only thing that reads the driver.
                    this.StartReader();
                }

                return initialized;
            }
            catch (NullReferenceException)
            {
                return false;
            }
        }

        // This returns 'bool' for the sake of readability. That bool needs to be
        // wrapped in a Task object for the public Initialize method.
        private bool InitializeInternal()
        {
            Filters = new List<ulong>();

            this.Logger.AddUserMessage("Initializing " + this.ToString());

            Response<J2534Err> m; // hold returned messages for processing
            Response<bool> m2;
            Response<double> volts;

            // Check J2534 API
            //this.Logger.AddDebugMessage(J2534Port.Functions.ToString());

            // Tear down only what this device set up. Asking whether the DLL is in the process would
            // make a second device on the same driver dismantle the first one's connection.
            if (this.loadedByThisDevice)
            {
                // Only disconnect protocol if it was actually opened - a failed previous
                // init may have left IsLoaded true but never reached ConnectToProtocol.
                if (IsProtocolOpen)
                {
                    try
                    {
                        m = DisconnectFromProtocol();
                    }
                    catch
                    {
                        CloseLibrary();
                        IsJ2534Open = false;
                        return false;
                    }
                    if (m.Status != ResponseStatus.Success)
                    {
                        this.Logger.AddUserMessage("Error disconnecting from protocol.");
                        return false;
                    }
                    this.Logger.AddDebugMessage("Successfully disconnected from protocol.");
                }

                // Only disconnect tool if it was actually opened.
                if (IsJ2534Open)
                {
                    m = DisconnectTool();
                    if (m.Status != ResponseStatus.Success)
                    {
                        this.Logger.AddUserMessage("Error disconnecting from tool.");
                        return false;
                    }
                    this.Logger.AddDebugMessage("Successfully disconnected from tool.");
                }
                else
                {
                    // DLL is loaded but tool was never opened - just unload the DLL.
                    CloseLibrary();
                }
            }

            // Connect to requested DLL
            m2 = LoadLibrary(J2534Port.LoadedDevice);
            if (m2.Status != ResponseStatus.Success)
            {
                // The path is worth showing: a driver registered only for the other bitness is
                // listed but cannot be loaded, and the Program Files tree it sits in says which.
                this.Logger.AddUserMessage("Unable to load the J2534 DLL: " + J2534Port.LoadedDevice.FunctionLibrary);
                return false;
            }

            this.loadedByThisDevice = true;
            this.Logger.AddUserMessage("Loaded DLL");

            // Connect to scantool
            m = ConnectTool();
            if (m.Status != ResponseStatus.Success)
            {
                this.Logger.AddUserMessage("Unable to connect to the device.");
                return false;
            }

            this.Logger.AddUserMessage("Connected to the device.");

            // Optional.. read API,firmware version ect here

            // Read voltage
            volts = ReadVoltage();
            if (volts.Status != ResponseStatus.Success)
            {
                this.Logger.AddDebugMessage("Unable to read battery voltage.");
            }
            else
            {
                this.Logger.AddUserMessage("Battery Voltage is: " + volts.Value.ToString());
            }

            // Start on VPW, which is what most of these PCMs use. A CAN-only interface has no VPW
            // channel to open, so start it on CAN instead of failing initialization outright;
            // SetProtocol moves either kind of device to the bus an operation needs.
            if (!this.J2534Port.LoadedDevice.IsJ1850VPWSupported)
            {
                this.Logger.AddUserMessage("This device does not support VPW. Initializing on CAN.");
                return SetProtocolInternal(BusProtocol.Can500k);
            }

            // Set Protocol
            m = ConnectToProtocol(ProtocolID.J1850VPW, BaudRate.J1850VPW_10400, ConnectFlag.NONE);
            if (m.Status != ResponseStatus.Success)
            {
                this.Logger.AddUserMessage("Failed to set protocol, J2534 error code: 0x" + m.Value.ToString("X"));
                return false;
            }
            this.Logger.AddDebugMessage("Protocol Set");

            // Set filter
            m = SetFilter(0xFEFFFF, J2534Device.MessageFilter, 0, TxFlag.NONE, FilterType.PASS_FILTER);
            if (m.Status != ResponseStatus.Success)
            {
                this.Logger.AddUserMessage("Failed to set filter, J2534 error code: 0x" + m.Value.ToString("X2"));
                return false;
            }

            this.Logger.AddDebugMessage("Device initialization complete.");

            return true;
        }

        /// <summary>
        /// Set the receive timeout for the given scenario. Previously a no-op, which left every
        /// J2534 ReadMsgs blocking for the full 3000 ms even when probing - far too slow for a
        /// multi-bus scan. Now the scan-probe budget (Detect) is honored; all other scenarios keep
        /// the existing 3000 ms so normal operations are unchanged.
        /// </summary>
        protected override Task<TimeoutScenario> SetTimeout(TimeoutScenario scenario)
        {
            TimeoutScenario previous = this.currentTimeoutScenario;
            this.currentTimeoutScenario = scenario;
            switch (scenario)
            {
                case TimeoutScenario.Detect:
                    // Fast empty-bus ruling during a multi-bus scan.
                    this.ReadTimeout = 500;
                    break;

                case TimeoutScenario.EraseMemoryBlock:
                    // A flash sector erase runs for seconds and the kernel only emits its
                    // responsePending keepalive every few seconds. The read window must be longer than
                    // that interval so the pending lands inside one Receive() and the wait is extended
                    // (see Device.ReceiveMessage) instead of timing out between keepalives.
                    this.ReadTimeout = 8000;
                    break;

                default:
                    // All other scenarios keep the original 3000 ms so normal operations are unchanged.
                    this.ReadTimeout = 3000;
                    break;
            }
            return Task.FromResult(previous);
        }

        /// <summary>
        /// This will process incoming messages for up to 500ms looking for a message
        /// </summary>
        public async Task<Response<Message>> FindResponse(Message expected)
        {
            //this.Logger.AddDebugMessage("FindResponse called");
            for (int iterations = 0; iterations < 5; iterations++)
            {
                Message response = await this.ReceiveMessage();
                if (Utility.CompareArraysPart(response.GetBytes(), expected.GetBytes()))
                {
                    return Response.Create(ResponseStatus.Success, response);
                }
                await Task.Delay(100);
            }

            return Response.Create(ResponseStatus.Timeout, (Message)null!);
        }

        /// <summary>
        /// Nothing to read on demand: once the tool is initialized the background reader queues
        /// every message as it arrives.
        /// </summary>
        protected override Task Receive()
        {
            return Task.CompletedTask;
        }

        /// <inheritdoc/>
        protected override int ReaderReceiveTimeoutMilliseconds => this.ReadTimeout;

        /// <summary>
        /// True while something is waiting for bus traffic: a receive, a raw CAN monitor, or software
        /// ISO-TP part way through a message, waiting for a Flow Control, or waiting for the rest of
        /// a broken message to stop arriving.
        /// </summary>
        /// <remarks>
        /// The J2534 adapter buffers what arrives, so unlike a serial interface it does not need
        /// emptying continuously. And every PassThru call is made under one lock, because the
        /// standard does not promise that a DLL can be called from two threads at once. A read can
        /// take tens of milliseconds even with a zero timeout (about 62 ms on the OBDX Pro GT), so a
        /// reader that read all the time would make every send wait for the lock.
        /// </remarks>
        private bool TrafficWanted =>
            this.ReceiveWaiting ||
            this.monitoringRawCan ||
            (this.softwareIsoTp && this.isoTp.NeedsFrames);

        /// <summary>
        /// One pass of the background reader: take whatever messages the driver holds, without
        /// waiting (or barely, for a driver that needs it), and handle each one.
        /// </summary>
        protected override async Task ReadOnce(CancellationToken cancellationToken)
        {
            if (!this.IsProtocolOpen)
            {
                // Between channels: nothing to read until the next one opens.
                await Task.Delay(10, cancellationToken).ConfigureAwait(false);
                return;
            }

            if (!this.TrafficWanted)
            {
                // Nothing is waiting for traffic: the adapter holds it until something is. A read
                // can take tens of milliseconds and holds the DLL for all of it, so reading now
                // would only hold up the next send.
                await this.PauseBeforeNextCheck(cancellationToken).ConfigureAwait(false);
                return;
            }

            List<PassThruMsg> received = new List<PassThruMsg>();
            int count = ReaderBatchSize;
            int timeout = this.readerTimeoutMilliseconds;
            J2534Err result = J2534Port.Functions.ReadMsgs(this.ChannelID, ref received, ref count, timeout);
            if (timeout == 0 && result == J2534Err.ERR_TIMEOUT)
            {
                // With nothing to return, a zero-timeout read should answer ERR_BUFFER_EMPTY. A
                // driver that answers ERR_TIMEOUT may check its deadline before it reads, and then
                // never returns a message with a zero timeout. Give it a short wait instead, which
                // it ends as soon as a message arrives.
                this.readerTimeoutMilliseconds = ShortReaderTimeoutMilliseconds;
                this.Logger.AddDebugMessage(
                    $"The J2534 driver answered a zero-timeout read with {result}; reading with a {ShortReaderTimeoutMilliseconds} ms timeout from now on.");
            }

            this.ReportReaderResult(result);

            if (received.Count == 0)
            {
                await this.PauseBeforeNextCheck(cancellationToken).ConfigureAwait(false);
                return;
            }

            this.NotePortActivity();
            foreach (PassThruMsg message in received)
            {
                await this.HandleReceived(message).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Log a read error once when it starts, rather than on every pass while it lasts. An empty
        /// buffer is not an error.
        /// </summary>
        private void ReportReaderResult(J2534Err result)
        {
            if (result == J2534Err.ERR_BUFFER_EMPTY || result == J2534Err.ERR_TIMEOUT)
            {
                result = J2534Err.STATUS_NOERROR;
            }

            if (result == this.lastReaderError)
            {
                return;
            }

            this.lastReaderError = result;
            if (result == J2534Err.ERR_BUFFER_OVERFLOW)
            {
                this.Logger.AddDebugMessage("J2534 receive buffer overflowed; messages were lost.");
            }
            else if (result != J2534Err.STATUS_NOERROR)
            {
                this.Logger.AddDebugMessage("ReadMsgs OBDError: " + result);
            }
        }

        /// <summary>
        /// Sort one message from the driver: a raw CAN frame goes to the monitor, or to ISO-TP and
        /// then the queue; anything else goes to the queue as a message. Transmit echoes are dropped.
        /// </summary>
        private async Task HandleReceived(PassThruMsg received)
        {
            if ((int)received.RxStatus == (((int)RxStatus.NONE) + ((int)RxStatus.TX_MSG_TYPE)) || (received.RxStatus == RxStatus.START_OF_MESSAGE))
            {
                // Transmit echo / start-of-message marker, not a response.
                return;
            }

            byte[] data = received.Data;
            if (this.CurrentProtocol == BusProtocol.Can500k && (this.monitoringRawCan || this.softwareIsoTp))
            {
                // A raw CAN frame: the 4-byte id, then the payload.
                if (data == null || data.Length < 4)
                {
                    return;
                }

                uint id = ((uint)data[0] << 24) | ((uint)data[1] << 16) | ((uint)data[2] << 8) | data[3];
                byte[] payload = new byte[data.Length - 4];
                Array.Copy(data, 4, payload, 0, payload.Length);

                if (this.monitoringRawCan)
                {
                    this.monitoredFrames.Enqueue((id, payload));
                    return;
                }

                // The address check by CAN id, frame by frame, before anything is put together. The
                // channel's pass filter should already have kept other ids out.
                (bool ours, Message? message) = await this.isoTp.OnFrame(id, payload).ConfigureAwait(false);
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
                return;
            }

            if (this.CurrentProtocol == BusProtocol.Can500k)
            {
                // ISO15765 frames are prefixed with the 4-byte CAN ID, and on an extended-addressed
                // conversation by the address extension as well.
                int prefixLength = 4 + this.RxAddressing.HeaderLength;
                if (data.Length <= prefixLength)
                {
                    // Header-only CAN frame: the transmit echo / TxDone with no UDS payload (some
                    // J2534 stacks surface it without the TX_MSG_TYPE flag). Not a response.
                    return;
                }

                // Strip the prefix so the upper layers see the bare UDS payload (J2534 already
                // reassembled any multi-frame message).
                byte[] stripped = new byte[data.Length - prefixLength];
                Array.Copy(data, prefixLength, stripped, 0, stripped.Length);
                this.Enqueue(new Message(stripped, (ulong)received.Timestamp, 0), this.DescribeReceivedCan);
                return;
            }

            this.Enqueue(new Message(data, (ulong)received.Timestamp, 0));
        }

        /// <summary>
        /// Convert a Message to an J2534 formatted transmit, and send to the interface
        /// </summary>
        private Response<J2534Err> SendNetworkMessage(Message message, TxFlag Flags, int writeTimeout)
        {
            //this.Logger.AddDebugMessage("Trace: Send Network Packet");

            PassThruMsg TempMsg = new PassThruMsg(Protocol, Flags, message.GetBytes());

            int NumMsgs = 1;

            OBDError = J2534Port.Functions.WriteMsgs((int)ChannelID, ref TempMsg, ref NumMsgs, writeTimeout);
            this.NotePortActivity();
            if (OBDError != J2534Err.STATUS_NOERROR)
            {
                // Debug messages here...check why failed..
                return Response.Create(ResponseStatus.Error, OBDError);
            }
            return Response.Create(ResponseStatus.Success, OBDError);
        }

        /// <summary>
        /// Send a message, wait for a response, return the response.
        /// </summary>
        protected override Task<bool> SendMessage(Message message)
        {
            //this.Logger.AddDebugMessage("Send request called");
            Response<J2534Err> MyError;

            if (this.CurrentProtocol == BusProtocol.Can500k && this.softwareIsoTp)
            {
                // Software ISO-TP: the transport segments the payload and calls SendCanFrame per frame,
                // pacing Consecutive Frames by the flow control's STmin.
                this.LogSentCan(message);
                return this.isoTp.SendMessage(message);
            }

            if (this.CurrentProtocol == BusProtocol.Can500k)
            {
                // Prepend the 4-byte destination CAN ID; J2534 ISO15765 adds the ISO-TP framing. An
                // extended-addressed conversation puts the address extension between the id and the
                // payload, and flags the transmit so the driver frames it that way.
                byte[] uds = message.GetBytes();
                IsoTpAddressing addressing = this.TxAddressing;
                int extension = addressing.HeaderLength;
                byte[] data = new byte[4 + extension + uds.Length];
                byte[] idBytes = CanIdToBytes(this.TxCanId);
                Array.Copy(idBytes, 0, data, 0, 4);
                if (addressing.IsExtended)
                {
                    data[4] = addressing.AddressExtension;
                }
                Array.Copy(uds, 0, data, 4 + extension, uds.Length);

                TxFlag canFlags = TxFlag.ISO15765_FRAME_PAD;
                if (addressing.IsExtended)
                {
                    canFlags |= TxFlag.ISO15765_ADDR_TYPE;
                }

                this.LogSentCan(message);

                // ISO15765 send blocks until the segmented transfer completes; give large CAN blocks
                // enough headroom (see CanWriteTimeout) so a slow device is not falsely failed.
                MyError = SendNetworkMessage(new Message(data), canFlags, this.CanWriteTimeout);
            }
            else
            {
                this.LogSent(message);
                MyError = SendNetworkMessage(message, TxFlag.NONE, this.WriteTimeout);
            }

            if (MyError.Status != ResponseStatus.Success)
            {
                return Task.FromResult(false);
            }

            return Task.FromResult(true);
        }

        /// <summary>
        /// Load in dll
        /// </summary>
        private Response<bool> LoadLibrary(J2534DotNet.J2534Device TempDevice)
        {
            ToolName = TempDevice.Name;
            J2534Port.LoadedDevice = TempDevice;
            if (J2534Port.Functions.LoadLibrary(J2534Port.LoadedDevice))
            {
                return Response.Create(ResponseStatus.Success, true);
            }
            else
            {
                return Response.Create(ResponseStatus.Error, false);
            }
        }

        /// <summary>
        /// Unload dll
        /// </summary>
        private Response<bool> CloseLibrary()
        {
            // Cleared here rather than at each call site, so every path out leaves this device's
            // record of what it loaded accurate.
            this.loadedByThisDevice = false;

            if (J2534Port.Functions.FreeLibrary())
            {
                return Response.Create(ResponseStatus.Success, true);
            }
            else
            {
                return Response.Create(ResponseStatus.Error, false);
            }
        }

        /// <summary>
        /// Connects to physical scantool
        /// </summary>
        private Response<J2534Err> ConnectTool()
        {
            DeviceID = 0;
            ChannelID = 0;
            Filters.Clear();
            OBDError = 0;
            OBDError = J2534Port.Functions.Open(ref DeviceID);
            if (OBDError != J2534Err.STATUS_NOERROR)
            {
                IsJ2534Open = false;
                return Response.Create(ResponseStatus.Error, OBDError);
            }
            else
            {
                IsJ2534Open = true;
                return Response.Create(ResponseStatus.Success, OBDError);
            }
        }

        /// <summary>
        /// Disconnects from physical scantool
        /// </summary>
        private Response<J2534Err> DisconnectTool()
        {
            try
            {
                OBDError = J2534Port.Functions.Close((int)DeviceID);
            }
            catch
            {
                IsJ2534Open = false;
                CloseLibrary();
                return Response.Create(ResponseStatus.Success, OBDError);
            }
            if (OBDError != J2534Err.STATUS_NOERROR)
            {
                // Big problems, do something here
            }
            IsJ2534Open = false;
            CloseLibrary();
            return Response.Create(ResponseStatus.Success, OBDError);
        }

        /// <summary>
        /// Keep record if DLL has been loaded
        /// </summary>
        public bool IsLoaded
        {
            get
            {
                try
                {

                    Process proc = Process.GetCurrentProcess();
                    foreach (ProcessModule dll in proc.Modules)
                    {
                        if (dll.FileName == J2534Port.LoadedDevice.FunctionLibrary)
                        {
                            return true;
                        }
                    }
                }
                catch (Exception ex)
                {
                    this.Logger.AddDebugMessage(ex.Message);

                }
                return false;
            }
        }

        /// <summary>
        /// Connect to selected protocol
        /// Must provide protocol, speed, connection flags, recommended optional is pins
        /// </summary>
        private Response<J2534Err> ConnectToProtocol(ProtocolID ReqProtocol, BaudRate Speed, ConnectFlag ConnectFlags)
        {
            OBDError = J2534Port.Functions.Connect(DeviceID, ReqProtocol, ConnectFlags, Speed, ref ChannelID);
            if (OBDError != J2534Err.STATUS_NOERROR)
            {
                return Response.Create(ResponseStatus.Error, OBDError);
            }
            Protocol = ReqProtocol;
            IsProtocolOpen = true;
            return Response.Create(ResponseStatus.Success, OBDError);
        }

        /// <summary>
        /// Disconnect from protocol
        /// </summary>
        private Response<J2534Err> DisconnectFromProtocol()
        {
            if (!IsProtocolOpen)
            {
                return Response.Create(ResponseStatus.Success, J2534Err.STATUS_NOERROR);
            }
            OBDError = J2534Port.Functions.Disconnect((int)ChannelID);
            if (OBDError != J2534Err.STATUS_NOERROR)
            {
                return Response.Create(ResponseStatus.Error, OBDError);
            }
            IsProtocolOpen = false;
            return Response.Create(ResponseStatus.Success, OBDError);
        }

        /// <summary>
        /// Select the bus protocol the device communicates on. Reconnects the J2534 channel to
        /// J1850VPW or ISO15765 (500k CAN) and installs the matching filter. ISO15765 makes the
        /// device handle ISO-TP segmentation, reassembly and flow control internally (native
        /// ISO-TP, like the OBDX), so no software transport is used. No async work, so this wraps
        /// a synchronous helper for readability.
        /// </summary>
        protected override Task<bool> SetProtocol(BusProtocol protocol)
        {
            try
            {
                return Task.FromResult(SetProtocolInternal(protocol));
            }
            catch (Exception ex)
            {
                this.Logger.AddDebugMessage("J2534 SetProtocol error: " + ex.Message);
                return Task.FromResult(false);
            }
        }

        /// <summary>
        /// Whether the installed driver declares a channel for this bus. The VPW/CAN mapping is shared
        /// with the device picker (see <see cref="J2534DeviceDescriptor.SupportedBuses"/>) so the label
        /// and what the device will actually open cannot drift.
        /// </summary>
        private bool SupportsProtocol(BusProtocol protocol) =>
            J2534DeviceDescriptor.SupportedBuses(this.J2534Port.LoadedDevice).Contains(protocol);

        private bool SetProtocolInternal(BusProtocol protocol)
        {
            // The open channel has to match, not just the recorded protocol: a failed switch (asking
            // a VPW-only interface for CAN, say) disconnects the old channel before finding out it
            // cannot open the new one, which would otherwise leave this claiming to be on a bus whose
            // channel is closed.
            if (protocol == this.CurrentProtocol && this.IsProtocolOpen)
            {
                return true;
            }

            // The driver declares its channels in the registry, so a bus it does not have is refused
            // here rather than by disconnecting the working channel and then failing to open the new
            // one.
            if (!this.SupportsProtocol(protocol))
            {
                return false;
            }

            if (protocol == BusProtocol.Can500k)
            {
                DisconnectFromProtocol();
                Filters.Clear();

                if (UseSoftwareIsoTpForCan)
                {
                    // Software ISO-TP: open a raw CAN channel and let IsoTpTransport do the framing and
                    // flow control on the PC. A PASS filter for the response id keeps only our frames.
                    Response<J2534Err> rc = ConnectToProtocol(ProtocolID.CAN, BaudRate.CAN, ConnectFlag.NONE);
                    if (rc.Status != ResponseStatus.Success)
                    {
                        this.Logger.AddUserMessage("J2534: failed to open raw CAN channel, error 0x" + rc.Value.ToString("X"));
                        return false;
                    }

                    Response<J2534Err> rf = SetCanReceiveFilter();
                    if (rf.Status != ResponseStatus.Success)
                    {
                        this.Logger.AddDebugMessage("J2534: CAN receive filter warning 0x" + rf.Value.ToString("X") + " (may still work).");
                    }

                    this.softwareIsoTp = true;
                    this.Supports4X = false;
                    this.CurrentProtocol = BusProtocol.Can500k;
                    this.Logger.AddDebugMessage($"J2534 CAN ready: 500k software ISO-TP (raw CAN), tx {this.TxCanId:X3}, rx {this.RxCanId:X3}.");
                    return true;
                }

                Response<J2534Err> c = ConnectToProtocol(ProtocolID.ISO15765, BaudRate.ISO15765, ConnectFlag.NONE);
                if (c.Status != ResponseStatus.Success)
                {
                    this.Logger.AddUserMessage("J2534: failed to open ISO15765 (CAN) channel, error 0x" + c.Value.ToString("X"));
                    return false;
                }

                // A flow-control filter lets J2534 auto-handle multi-frame ISO-TP and send FC frames.
                Response<J2534Err> f = SetCanFlowControlFilter();
                if (f.Status != ResponseStatus.Success)
                {
                    this.Logger.AddDebugMessage("J2534: CAN flow-control filter warning 0x" + f.Value.ToString("X") + " (may still work).");
                }

                this.softwareIsoTp = false;
                this.Supports4X = false;
                this.CurrentProtocol = BusProtocol.Can500k;
                this.Logger.AddDebugMessage($"J2534 CAN ready: 500k ISO15765, tx {this.TxCanId:X3}, rx {this.RxCanId:X3}.");
                return true;
            }

            if (protocol == BusProtocol.VPW)
            {
                DisconnectFromProtocol();
                Filters.Clear();

                Response<J2534Err> c = ConnectToProtocol(ProtocolID.J1850VPW, BaudRate.J1850VPW_10400, ConnectFlag.NONE);
                if (c.Status != ResponseStatus.Success)
                {
                    this.Logger.AddUserMessage("J2534: failed to re-open J1850VPW channel, error 0x" + c.Value.ToString("X"));
                    return false;
                }

                SetFilter(0xFEFFFF, J2534Device.MessageFilter, 0, TxFlag.NONE, FilterType.PASS_FILTER);

                this.Supports4X = true;
                this.CurrentProtocol = BusProtocol.VPW;
                this.Logger.AddDebugMessage("J2534 VPW mode restored.");
                return true;
            }

            return false;
        }

        /// <summary>VPW and CAN 500k can both be monitored on this device.</summary>
        public override IReadOnlyList<BusProtocol> MonitorableProtocols { get; } = new[] { BusProtocol.VPW, BusProtocol.Can500k };

        /// <summary>
        /// Begin monitoring. For VPW the init filter only passes the tool/PCM conversation, so install
        /// a pass-all (mask 0) instead. For CAN the operational mode is ISO15765 (reassembled, single
        /// id); switch to raw CAN at 500k with a pass-all filter so every id - including 101 and the
        /// request side - is seen as raw frames. Filters are cleared first because some channels have
        /// only one filter slot.
        /// </summary>
        protected override async Task<bool> BeginMonitor(BusProtocol protocol)
        {
            if (protocol == BusProtocol.Can500k)
            {
                return this.BeginRawCanMonitor();
            }

            if (!await this.SetProtocol(protocol))
            {
                return false;
            }

            if (protocol == BusProtocol.VPW)
            {
                this.StopAllFilters();
                Response<J2534Err> f = SetFilter(0x000000, 0x000000, 0, TxFlag.NONE, FilterType.PASS_FILTER);
                if (f.Status == ResponseStatus.Success)
                {
                    this.monitorFilterId = (int)Filters[Filters.Count - 1];
                }
                else
                {
                    this.Logger.AddDebugMessage("Bus monitor: pass-all filter failed, error 0x" + f.Value.ToString("X"));
                }
            }

            return true;
        }

        protected override Task EndMonitor()
        {
            if (this.monitoringRawCan)
            {
                // Restore the operational CAN channel for later read/write, matching the ISO-TP mode.
                this.monitoringRawCan = false;
                this.monitoredFrames.Clear();
                DisconnectFromProtocol();
                Filters.Clear();
                if (UseSoftwareIsoTpForCan)
                {
                    ConnectToProtocol(ProtocolID.CAN, BaudRate.CAN, ConnectFlag.NONE);
                    SetCanReceiveFilter();
                    this.softwareIsoTp = true;
                }
                else
                {
                    ConnectToProtocol(ProtocolID.ISO15765, BaudRate.ISO15765, ConnectFlag.NONE);
                    SetCanFlowControlFilter();
                    this.softwareIsoTp = false;
                }
            }
            else if (this.monitorFilterId >= 0)
            {
                this.monitorFilterId = -1;
                // Drop the pass-all and restore the normal tool/PCM filter for later operations.
                this.StopAllFilters();
                SetFilter(0xFEFFFF, J2534Device.MessageFilter, 0, TxFlag.NONE, FilterType.PASS_FILTER);
            }

            return Task.CompletedTask;
        }

        /// <summary>Open a raw CAN channel at 500k with a pass-all filter for monitoring.</summary>
        private bool BeginRawCanMonitor()
        {
            DisconnectFromProtocol();
            Filters.Clear();

            Response<J2534Err> c = ConnectToProtocol(ProtocolID.CAN, BaudRate.CAN, ConnectFlag.NONE);
            if (c.Status != ResponseStatus.Success)
            {
                this.Logger.AddUserMessage("J2534: failed to open raw CAN channel, error 0x" + c.Value.ToString("X"));
                return false;
            }

            Response<J2534Err> f = SetCanPassAllFilter();
            if (f.Status != ResponseStatus.Success)
            {
                this.Logger.AddDebugMessage("J2534 raw CAN pass-all filter failed, error 0x" + f.Value.ToString("X"));
            }

            this.Supports4X = false;
            this.monitoredFrames.Clear();
            this.monitoringRawCan = true;
            this.CurrentProtocol = BusProtocol.Can500k;
            this.Logger.AddDebugMessage("J2534 raw CAN monitor: 500k, pass-all.");
            return true;
        }

        /// <summary>Install a pass-all (mask 0) PASS filter on the raw CAN channel.</summary>
        private Response<J2534Err> SetCanPassAllFilter()
        {
            byte[] mask    = CanIdToBytes(0x00000000);
            byte[] pattern = CanIdToBytes(0x00000000);

            PassThruMsg maskMsg    = new PassThruMsg(ProtocolID.CAN, TxFlag.NONE, mask);
            PassThruMsg patternMsg = new PassThruMsg(ProtocolID.CAN, TxFlag.NONE, pattern);
            int filterId = 0;

            OBDError = J2534Port.Functions.StartMsgFilter(ChannelID, FilterType.PASS_FILTER,
                ref maskMsg, ref patternMsg, ref filterId);
            if (OBDError != J2534Err.STATUS_NOERROR)
            {
                return Response.Create(ResponseStatus.Error, OBDError);
            }

            Filters.Add((ulong)filterId);
            return Response.Create(ResponseStatus.Success, OBDError);
        }

        /// <summary>
        /// IRawCanMonitor: read one raw CAN frame (id + payload) in raw CAN monitor mode. Skips TX echo
        /// and keeps short frames (a 101 broadcast carries only a few bytes). (0, empty) on timeout.
        /// </summary>
        public async Task<(uint id, byte[] frame)> ReceiveCanFrame()
        {
            if (this.ReaderRunning)
            {
                // The reader owns the driver; while monitoring it queues every frame here.
                (bool ok, (uint id, byte[] frame) received) = await this.monitoredFrames.DequeueAsync(this.ReadTimeout);
                return ok ? received : (0u, Array.Empty<byte>());
            }

            return await this.ReadCanFrameDirectly();
        }

        /// <summary>
        /// Read one raw CAN frame from the driver, for when no reader is running.
        /// </summary>
        private Task<(uint id, byte[] frame)> ReadCanFrameDirectly()
        {
            List<PassThruMsg> rxMsgs = new List<PassThruMsg>();
            Stopwatch sw = Stopwatch.StartNew();

            while (sw.ElapsedMilliseconds <= (long)ReadTimeout)
            {
                int numMessages = 1;
                OBDError = J2534Port.Functions.ReadMsgs((int)ChannelID, ref rxMsgs, ref numMessages, ReadTimeout);
                if (OBDError != J2534Err.STATUS_NOERROR)
                {
                    return Task.FromResult((0u, Array.Empty<byte>()));
                }

                PassThruMsg msg = rxMsgs.Last();
                if ((int)msg.RxStatus == (((int)RxStatus.NONE) + ((int)RxStatus.TX_MSG_TYPE)) || (msg.RxStatus == RxStatus.START_OF_MESSAGE))
                {
                    continue;
                }

                byte[] data = msg.Data;
                if (data == null || data.Length < 4)
                {
                    continue;
                }

                uint id = ((uint)data[0] << 24) | ((uint)data[1] << 16) | ((uint)data[2] << 8) | data[3];
                byte[] payload = new byte[data.Length - 4];
                Array.Copy(data, 4, payload, 0, payload.Length);
                return Task.FromResult((id, payload));
            }

            return Task.FromResult((0u, Array.Empty<byte>()));
        }

        /// <summary>
        /// ICanChannel: send one raw CAN frame ([4-byte id][payload]) on the raw CAN channel. Used by
        /// the software ISO-TP transport; with a raw CAN channel the bytes go out verbatim.
        /// </summary>
        public Task SendCanFrame(uint canId, byte[] framePayload)
        {
            byte[] withId = new byte[4 + framePayload.Length];
            byte[] idBytes = CanIdToBytes(canId);
            Array.Copy(idBytes, 0, withId, 0, 4);
            Array.Copy(framePayload, 0, withId, 4, framePayload.Length);

            PassThruMsg msg = new PassThruMsg(ProtocolID.CAN, TxFlag.NONE, withId);
            int numMsgs = 1;
            OBDError = J2534Port.Functions.WriteMsgs((int)ChannelID, ref msg, ref numMsgs, this.WriteTimeout);
            this.NotePortActivity();
            return Task.CompletedTask;
        }

        /// <summary>PASS filter on the raw CAN channel that passes only the target's response id.</summary>
        private Response<J2534Err> SetCanReceiveFilter()
        {
            byte[] mask    = CanIdToBytes(0xFFFFFFFF);
            byte[] pattern = CanIdToBytes(this.RxCanId);

            PassThruMsg maskMsg    = new PassThruMsg(ProtocolID.CAN, TxFlag.NONE, mask);
            PassThruMsg patternMsg = new PassThruMsg(ProtocolID.CAN, TxFlag.NONE, pattern);
            int filterId = 0;

            OBDError = J2534Port.Functions.StartMsgFilter(ChannelID, FilterType.PASS_FILTER,
                ref maskMsg, ref patternMsg, ref filterId);
            if (OBDError != J2534Err.STATUS_NOERROR)
            {
                return Response.Create(ResponseStatus.Error, OBDError);
            }

            Filters.Add((ulong)filterId);
            return Response.Create(ResponseStatus.Success, OBDError);
        }

        /// <summary>Stop and forget every installed message filter.</summary>
        private void StopAllFilters()
        {
            foreach (ulong filterId in Filters)
            {
                J2534Port.Functions.StopMsgFilter((int)ChannelID, (int)filterId);
            }

            Filters.Clear();
        }

        /// <summary>
        /// Install an ISO15765 flow-control filter: pass frames with the ECU response id (RxCanId)
        /// and auto-send flow control using the request id (TxCanId).
        /// </summary>
        private Response<J2534Err> SetCanFlowControlFilter()
        {
            byte[] mask    = CanIdToBytes(0xFFFFFFFF);
            byte[] pattern = CanIdToBytes(this.RxCanId);
            byte[] fc      = CanIdToBytes(this.TxCanId);

            PassThruMsg maskMsg    = new PassThruMsg(ProtocolID.ISO15765, TxFlag.NONE, mask);
            PassThruMsg patternMsg = new PassThruMsg(ProtocolID.ISO15765, TxFlag.NONE, pattern);
            PassThruMsg fcMsg      = new PassThruMsg(ProtocolID.ISO15765, TxFlag.NONE, fc);
            int filterId = 0;

            OBDError = J2534Port.Functions.StartMsgFilter(ChannelID, FilterType.FLOW_CONTROL_FILTER,
                ref maskMsg, ref patternMsg, ref fcMsg, ref filterId);
            if (OBDError != J2534Err.STATUS_NOERROR)
            {
                return Response.Create(ResponseStatus.Error, OBDError);
            }

            Filters.Add((ulong)filterId);
            return Response.Create(ResponseStatus.Success, OBDError);
        }

        private static byte[] CanIdToBytes(uint id) => new byte[]
        {
            (byte)(id >> 24), (byte)(id >> 16), (byte)(id >> 8), (byte)id
        };

        /// <summary>
        /// Battery voltage from the interface, which works on any bus.
        /// </summary>
        protected override Task<Response<double>> ReadDeviceVoltage()
        {
            return Task.FromResult(this.ReadVoltage());
        }

        /// <summary>
        /// Read battery voltage
        /// </summary>
        public Response<double> ReadVoltage()
        {
            double Volts = 0;
            int VoltsAsInt = 0;
            OBDError = J2534Port.Functions.ReadBatteryVoltage((int)DeviceID, ref VoltsAsInt);
            if (OBDError != J2534Err.STATUS_NOERROR)
            {
                return Response.Create(ResponseStatus.Error, Volts);
            }
            else
            {
                Volts = VoltsAsInt / 1000.0;
                return Response.Create(ResponseStatus.Success, Volts);
            }
        }

        /// <summary>
        /// Install the application's receive filters in hardware, replacing whatever is there.
        /// </summary>
        protected override Task<bool> SetBusFilters(IReadOnlyList<BusFilter> filters)
        {
            if (filters == null || filters.Count == 0)
            {
                return Task.FromResult(true);
            }

            this.StopAllFilters();

            bool installed = true;
            foreach (BusFilter filter in filters)
            {
                Response<J2534Err> result = this.SetFilter(
                    filter.Mask, filter.Pattern, 0, TxFlag.NONE, FilterType.PASS_FILTER);

                if (result.Status == ResponseStatus.Success)
                {
                    this.Logger.AddDebugMessage("J2534 filter: " + filter);
                }
                else
                {
                    installed = false;
                    this.Logger.AddDebugMessage(
                        $"J2534 filter failed ({filter}), error 0x{result.Value:X}");
                }
            }

            return Task.FromResult(installed);
        }

        /// <summary>
        /// Put the filters back to what this bus normally uses.
        /// </summary>
        protected override Task<bool> RestoreBusFilters()
        {
            if (this.CurrentProtocol != BusProtocol.VPW || this.monitoringRawCan)
            {
                // CAN filtering is set up with the channel; nothing here changes it.
                return Task.FromResult(true);
            }

            return this.SetBusFilters(BusFilters.VPW);
        }

        private Response<J2534Err> SetFilter(UInt32 Mask, UInt32 Pattern, UInt32 FlowControl, TxFlag txflag, FilterType Filtertype)
        {
            PassThruMsg maskMsg = new PassThruMsg(Protocol, txflag, new Byte[] { (byte)(0xFF & (Mask >> 16)), (byte)(0xFF & (Mask >> 8)), (byte)(0xFF & Mask) });
            PassThruMsg patternMsg = new PassThruMsg(Protocol, txflag, new Byte[] { (byte)(0xFF & (Pattern >> 16)), (byte)(0xFF & (Pattern >> 8)), (byte)(0xFF & Pattern) });
            int tempfilter = 0;
            OBDError = J2534Port.Functions.StartMsgFilter(ChannelID, Filtertype, ref maskMsg, ref patternMsg, ref tempfilter);

            if (OBDError != J2534Err.STATUS_NOERROR)
            {
                return Response.Create(ResponseStatus.Error, OBDError);
            }
            Filters.Add((ulong)tempfilter);
            return Response.Create(ResponseStatus.Success, OBDError);
        }

        /// <summary>
        /// Set the interface to low (false) or high (true) speed
        /// </summary>
        /// <remarks>
        /// The caller must also tell the PCM to switch speeds
        /// </remarks>
        protected override Task<bool> SetVPWSpeedInternal(VPWSpeed newSpeed)
        {
            if (newSpeed == VPWSpeed.Standard)
            {
                this.Logger.AddDebugMessage("J2534 setting VPW 1X");
                // Disconnect from current protocol
                DisconnectFromProtocol();

                // Connect at new speed
                ConnectToProtocol(ProtocolID.J1850VPW, BaudRate.J1850VPW_10400, ConnectFlag.NONE);

                // Set Filter
                SetFilter(0xFEFFFF, J2534Device.MessageFilter, 0, TxFlag.NONE, FilterType.PASS_FILTER);
                //if (m.Status != ResponseStatus.Success)
                //{
                //    this.Logger.AddDebugMessage("Failed to set filter, J2534 error code: 0x" + m.Value.ToString("X2"));
                //    return false;
                //}


            }
            else
            {
                this.Logger.AddDebugMessage("J2534 setting VPW 4X");
                // Disconnect from current protocol
                DisconnectFromProtocol();

                // Connect at new speed
                ConnectToProtocol(ProtocolID.J1850VPW, BaudRate.J1850VPW_41600, ConnectFlag.NONE);

                // Set Filter
                SetFilter(0xFEFFFF, J2534Device.MessageFilter, 0, TxFlag.NONE, FilterType.PASS_FILTER);

            }

            return Task.FromResult(true);
        }

        protected override void ClearMessageBuffer()
        {
            J2534Port.Functions.ClearRxBuffer((int)DeviceID);
            J2534Port.Functions.ClearTxBuffer((int)DeviceID);
        }

        protected override async Task<byte?> ReadBroadcastState(byte command)
        {
            int readTimeoutBackup = this.ReadTimeout;
            this.ReadTimeout = 200; // Shorten timeout for this check since we expect a response immediately if the command is broadcasting
            try
            {
                Message incoming = await ReceiveMessage();
                return MatchBroadcast(incoming, command);
            }
            catch
            {
                return null;
            }
            finally
            {
                this.ReadTimeout = readTimeoutBackup; // Restore original timeout
            }
        }

        public async override Task<bool> CheckDeviceConnection()
        {
            try
            {
                // Awaited, not .Result: blocking on the initialize deadlocks when the caller has a
                // synchronization context, which the Uno connection poll does.
                if (await Initialize())
                {
                    return true;
                }
            }
            catch
            {
                return false;
            }

            return false;
        }
    }
}
