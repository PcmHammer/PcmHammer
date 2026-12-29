// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace PcmHacking
{
    /// <summary>
    /// This class encapsulates common code for ELM-derived devices, and also handles detecting the
    /// specific ELM device that is attached. After detecting the device is acts as a facade, with
    /// a device-specific class implementing device-specific functionality.
    /// </summary>
    /// <remarks>
    /// VPW only. PCM Hammer does not support ELM-based interfaces (ELM, AllPro, ScanTool) on CAN, so
    /// a request for CAN is refused and the user is told which interface to use instead.
    /// </remarks>
    public class ElmDevice : SerialDevice
    {
        /// <summary>
        /// What the user is told when the app asks for CAN, with the recommended interface linked
        /// (<see cref="DeviceCatalog.RecommendedDeviceLinks"/>).
        /// </summary>
        internal static readonly string CanNotSupportedMessage =
            "ELM, allpro and Scantool devices are not supported for CAN protocol by PCM Hammer. " +
            "The recommended device is " + DeviceCatalog.RecommendedDeviceLinks;

        /// <summary>
        /// Device type for use in the Device Picker dialog box, and for internal comparisons.
        /// </summary>
        public const string DeviceType = "ObdLink or AllPro";

        /// <summary>
        /// This will be initalized after discovering which device is actually connected at the moment.
        /// </summary>
        private ElmDeviceImplementation? implementation = null;

        /// <summary>
        /// Constructor.
        /// </summary>
        public ElmDevice(IPort port, ILogger logger) : base(port, logger)
        {
            // So far, no ELM devices support this.
            this.SupportsSingleDpidLogging = false;
        }

        /// <summary>
        /// The ScanTool waits for the count it is given, so it can take one row from a stream; the
        /// AllPro listens until the bus is quiet, which a running stream never is.
        /// </summary>
        public override bool SupportsRowFromStream => this.implementation?.TakesReplyPlans ?? false;

        // True once the user has been told this device cannot use CAN.
        private bool canRefusalReported;

        /// <summary>
        /// Select the bus the device communicates on. VPW is the only one: the device never leaves
        /// it, and a request for any other bus is refused. The first refusal tells the user why
        /// (<see cref="CanNotSupportedMessage"/>). Detection asks again at every connection poll, and
        /// the reason is only worth stating once, as <c>Vehicle.ReportUnusableBus</c> does.
        /// </summary>
        protected internal override Task<bool> SetProtocol(BusProtocol protocol)
        {
            if (protocol == BusProtocol.VPW)
            {
                return Task.FromResult(true);
            }

            if (!this.canRefusalReported)
            {
                this.canRefusalReported = true;
                this.Logger.AddUserMessageWithLinks(CanNotSupportedMessage);
            }

            return Task.FromResult(false);
        }

        /// <summary>
        /// This string is what will appear in the drop-down list in the UI.
        /// </summary>
        public override string GetDeviceType()
        {
            if (this.implementation == null)
            {
                return DeviceType;
            }

            return this.implementation.GetDeviceType();
        }

        /// <summary>
        /// Use the related classes to discover which type of device is currently connected.
        /// </summary>
        public override async Task<bool> Initialize()
        {
            try
            {
                this.Logger.AddDebugMessage("ElmDevice initialization starting.");

                SerialPortConfiguration configuration = new SerialPortConfiguration();
                configuration.BaudRate = 115200;
                configuration.Timeout = 1200;

                await this.Port.OpenAsync(configuration);
                await this.Port.DiscardBuffers();

                if (!await this.SharedInitialization())
                {
                    return false;
                }

                AllProDeviceImplementation allProDevice = new AllProDeviceImplementation(
                    message => this.Enqueue(message),
                    () => this.ReceivedMessageCount,
                    this.Port, 
                    this.Logger);

                if (await allProDevice.Initialize())
                {
                    this.implementation = allProDevice;
                }
                else
                {
                    ScanToolDeviceImplementation scanToolDevice = new ScanToolDeviceImplementation(
                        message => this.Enqueue(message),
                        () => this.ReceivedMessageCount,
                        this.Port,
                        this.Logger);

                    if (await scanToolDevice.Initialize())
                    {
                        this.implementation = scanToolDevice;
                    }
                }

                // Neither the AllPro nor the ScanTool implementation recognized the hardware.
                // Report it cleanly instead of falling through to a NullReferenceException below.
                if (this.implementation == null)
                {
                    this.Logger.AddUserMessage("No supported ELM-based device found on this port.");
                    return false;
                }

                // These are shared by all ELM-based devices.
                if (!await this.implementation.SendAndVerify("AT AL", "OK") ||               // Allow Long packets
                    !await this.implementation.SendAndVerify("AT SP2", "OK") ||              // Set Protocol 2 (VPW)
                    !await this.implementation.SendAndVerify("AT DP", "SAE J1850 VPW") ||    // Get Protocol (Verify VPW)
                    !await this.implementation.SendAndVerify("AT AR", "OK") ||               // Turn Auto Receive on (default should be on anyway)
                    !await this.implementation.SendAndVerify("AT AT0", "OK") ||              // Disable adaptive timeouts
                    !await this.implementation.SendAndVerify("AT SR " + DeviceId.Tool.ToString("X2"), "OK") || // Set receive filter to this tool ID
                    !await this.implementation.SendAndVerify("AT H1", "OK") ||               // Send headers
                    !await this.implementation.SendAndVerify("AT ST 20", "OK")               // Set timeout (will be adjusted later, too)
                    )
                {
                    return false;
                }

                this.MaxSendSize = this.implementation.MaxSendSize;
                this.MaxReceiveSize = this.implementation.MaxReceiveSize;
                this.Supports4X = this.implementation.Supports4X;
                this.SupportsStreamLogging = this.implementation.SupportsStreamLogging;
                return true;
            }
            catch (Exception exception)
            {
                this.Logger.AddUserMessage("Unable to initalize " + this.ToString());
                this.Logger.AddDebugMessage(exception.ToString());
                return false;
            }
        }

        private async Task<bool> SharedInitialization()
        {
            // This will only be used for device-independent initialization.
            ElmDeviceImplementation sharedImplementation = new ElmDeviceImplementation(null, null, this.Port, this.Logger);
            return await sharedImplementation.Initialize();
        }

        /// <summary>
        /// Set the amount of time that we'll wait for a message to arrive.
        /// </summary>
        protected internal override async Task<TimeoutScenario> SetTimeout(TimeoutScenario scenario)
        {
            if(this.implementation == null)
            {
                return TimeoutScenario.Undefined;
            }
            if (this.currentTimeoutScenario == scenario)
            {
                return this.currentTimeoutScenario;
            }

            int milliseconds = this.implementation.GetTimeoutMilliseconds(scenario, this.Speed);
            
            this.Logger.AddDebugMessage("Setting timeout for " + scenario + ", " + milliseconds.ToString() + " ms.");

            // The port timeout needs to be considerably longer than the device timeout,
            // otherwise you get "STOPPED" or "NO DATA" somewhat randomly. (I mostly saw
            // this when sending the tool-present messages, but that might be coincidence.)
            //
            // Consider increasing if STOPPED / NO DATA is still a problem. 
            this.Port.SetTimeout(milliseconds + 1000);

            // This code is so problematic that I've left it here as a warning. The app is
            // unable to receive the response to the erase command if this code is enabled.
            // 
            //if (this.implementation is ScanToolDeviceImplementation)
            //{
            //    TimeoutScenario old = this.currentTimeoutScenario;
            //    this.currentTimeoutScenario = scenario;
            //    return old;
            //}

            // I briefly tried hard-coding timeout values for the AT ST command,
            // but that's a recipe for failure. If the port timeout is shorter
            // than the device timeout, reads will consistently fail.
            await this.implementation.SetTimeoutMilliseconds(milliseconds);
            
            TimeoutScenario result = this.currentTimeoutScenario;
            this.currentTimeoutScenario = scenario;
            this.implementation.TimeoutScenario = scenario;
            return result;
        }

        /// <summary>
        /// Send a message, do not expect a response.
        /// </summary>
        protected internal override async Task<bool> SendMessage(Message message)
        {
            return await this.implementation!.SendMessage(message);
        }

        /// <summary>
        /// Send a message, with what the core expects back.
        /// </summary>
        /// <remarks>
        /// The ScanTool takes the plan as STPX <c>R:n</c>. An interface that cannot (the AllPro)
        /// listens for its whole timeout after every send, so for a send that gets no reply the
        /// timeout is cut to the minimum and put back after, as the tool-present notifier did before
        /// step 6.
        /// </remarks>
        protected internal override async Task<bool> SendMessage(Message message, ReplyPlan plan)
        {
            if (this.implementation!.TakesReplyPlans || !plan.ExpectsNoReply)
            {
                return await this.implementation.SendMessage(message, plan);
            }

            TimeoutScenario previous = await this.SetTimeout(TimeoutScenario.Minimum);
            try
            {
                return await this.implementation.SendMessage(message, plan);
            }
            finally
            {
                // Undefined means no scenario was in effect yet, so there is nothing to put back.
                if (previous != TimeoutScenario.Undefined)
                {
                    await this.SetTimeout(previous);
                }
            }
        }

        /// <summary>
        /// Try to read an incoming message from the device.
        /// </summary>
        /// <returns></returns>
        protected override async Task Receive()
        {
            await this.implementation!.Receive();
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
                this.Logger.AddDebugMessage("AllPro setting VPW 1X");
                if (!await this.implementation!.SendAndVerify("AT VPW1", "OK"))
                    return false;
            }
            else
            {
                this.Logger.AddDebugMessage("AllPro setting VPW 4X");
                if (!await this.implementation!.SendAndVerify("AT VPW4", "OK"))
                    return false;
            }

            return true;
        }

        /// <summary>
        /// Discard any messages in the recevied-message queue.
        /// </summary>
        protected internal override void ClearMessageBuffer()
        {
            this.Port.DiscardBuffers();
        }

        protected internal override Task<byte?> ReadBroadcastState(byte command)
        {
            return this.implementation?.ReadBroadcastState(command) ?? Task.FromResult<byte?>(null);
        }

        /// <summary>
        /// Install receive filters, using the one byte an ELM-based device can filter on.
        /// </summary>
        /// <remarks>
        /// These devices filter by receive address, so a set asking for one destination becomes
        /// AT SR. A set asking for more than one cannot be expressed that way, so auto-receive goes
        /// back on (AT AR) and the device delivers what the request implies - wider than asked for,
        /// which costs the caller some traffic to skip past but never hides a reply.
        /// </remarks>
        protected internal override async Task<bool> SetBusFilters(IReadOnlyList<BusFilter> filters)
        {
            if (this.implementation == null)
            {
                return false;
            }

            if (BusFilters.TryGetDestinations(filters, out IReadOnlyList<byte> destinations) &&
                destinations.Count == 1)
            {
                this.Logger.AddDebugMessage($"ELM filter: receive address {destinations[0]:X2}");
                return await this.implementation.SendAndVerify(
                    "AT SR " + destinations[0].ToString("X2"), "OK");
            }

            // Not the same as passing everything: the device decides from the request what to
            // deliver. It is the widest setting available without giving up transmitting.
            this.Logger.AddDebugMessage("ELM filter: auto receive");
            return await this.implementation.SendAndVerify("AT AR", "OK");
        }

        protected internal override Task<bool> RestoreBusFilters()
        {
            return this.SetBusFilters(BusFilters.VPW);
        }

        public override async Task<bool> CheckDeviceConnection()
        {
            string elmID = await this.implementation!.SendRequest("AT I");                // Identify (ELM)
            if (elmID != "?" || !string.IsNullOrEmpty(elmID))
            {
                return true;
            }
            return false;
        }
    }
}