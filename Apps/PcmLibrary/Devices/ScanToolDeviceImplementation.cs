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
    /// This class encapsulates all code that is unique to the ScanTool MX interface.
    /// </summary>
    /// <remarks>
    /// VPW only. PCM Hammer does not support ELM-based interfaces on CAN, so this driver has no CAN
    /// path; <see cref="ElmDevice.SetProtocol"/> refuses CAN and names the recommended interface.
    /// </remarks>
    public class ScanToolDeviceImplementation : ElmDeviceImplementation
    {
        /// <summary>
        /// Device type for use in the Device Picker dialog box, and for internal comparisons.
        /// </summary>
        public const string DeviceType = "ObdLink ScanTool";
        
        /// <summary>
        /// Constructor.
        /// </summary>
        public ScanToolDeviceImplementation(
            Action<Message> enqueue,
            Func<int> getRecievedMessageCount,
            IPort port, 
            ILogger logger) : 
            base(enqueue, getRecievedMessageCount, port, logger)
        {
            // Both of these numbers could be slightly larger, but round numbers are easier to work with,
            // and these are only used with the Scantool SX interface anyhow. If we detect an AllPro
            // adapter we'll overwrite these values, see the Initialize method below.

            // Please keep the left side easy to read in hex. Then add 12 bytes for VPW overhead.
            // The STPX approach to sending messages should work with larger buffers, but when I tried
            // with my SX, it didn't work. That might only work with the MX (bluetooth version).
            this.MaxSendSize = 192 + 12;

            // The ScanTool SX will download 512kb in roughly 30 minutes at 500 bytes per read.
            // ScanTool reliability suffers at 508 bytes or more, so we're going with a number
            // that's round in base 10 rather than in base 2.
            this.MaxReceiveSize = 500 + 12;

            // This would need a firmware upgrade at the very least, and likely isn't even possible 
            // with current hardware.
            this.Supports4X = false;

            // In theory we could use ATMA or STMA to monitor the bus and read data log streams.
            // In practice I couldn't get that to work. See SetTimeout & SetTimeoutMilliseconds.
            this.SupportsStreamLogging = false;
        }

        /// <summary>
        /// This string is what will appear in the drop-down list in the UI.
        /// </summary>
        public override string GetDeviceType()
        {
            return DeviceType;
        }

        /// <summary>
        /// Confirm that we're actually connected to the right device, and initialize it.
        /// </summary>
        public override async Task<bool> Initialize()
        {
            this.Logger.AddDebugMessage("Determining whether " + this.ToString() + " is connected.");
            
            try
            {
                string stID = await this.SendRequest("ST I");                 // Identify (ScanTool.net)
                if (stID == "?" || string.IsNullOrEmpty(stID))
                {
                    this.Logger.AddDebugMessage("This is not a ScanTool device.");
                    return false;
                }

                this.Logger.AddUserMessage("ScanTool device ID: " + stID);

                // The following table was provided by ScanTool.net Support - ticket #33419
                // Device                     Max Msg Size    Max Tested Baudrate
                // STN1110                    2k              2 Mbps *
                // STN1130 (OBDLink SX)       2k              2 Mbps *
                // STN1150 (OBDLink MX v1)    2k              N/A
                // STN1151 (OBDLink MX v2)    2k              N/A
                // STN1155 (OBDLink LX)       2k              N/A
                // STN1170                    2k              2 Mbps *
                // STN2100                    4k              2 Mbps
                // STN2120                    4k              2 Mbps
                // STN2230 (OBDLink EX)       4k              N/A
                // STN2255 (OBDLink MX+ v3?)  4k              N/A
                // STB2256 (OBDLink MX+ v4?)  4k              N/A
                //
                // * With character echo off (ATE 0), 1 Mbps with character echo on (ATE 1)

                this.MaxSendSize = 1024 + 12;
                this.MaxReceiveSize = 1024 + 12;

                // Setting timeout to a large value. Since we use STPX commands,
                // the device will stop listening when it receives the expected
                // number of responses, rather than waiting for the timeout.
                this.Logger.AddDebugMessage(await this.SendRequest("STPTO 1000"));

            }
            catch (Exception exception)
            {
                this.Logger.AddDebugMessage("Unable to initalize " + this.ToString());
                this.Logger.AddDebugMessage(exception.ToString());
                return false;
            }

            return true;
        }

        /// <summary>
        /// Get the time required for the given scenario.
        /// </summary>
        public override int GetTimeoutMilliseconds(TimeoutScenario scenario, VPWSpeed speed)
        {
            int milliseconds;

            if (speed == VPWSpeed.Standard)
            {
                switch (scenario)
                {
                    case TimeoutScenario.Minimum:
                        milliseconds = 0;
                        break;

                    case TimeoutScenario.ReadProperty:
                        milliseconds = 25;
                        break;

                    case TimeoutScenario.Detect:
                        // Short, fixed probe timeout so an empty bus is ruled out quickly during a scan.
                        milliseconds = 500;
                        break;

                    case TimeoutScenario.ReadCrc:
                        milliseconds = 4000;
                        break;

                    case TimeoutScenario.ReadMemoryBlock:
                        milliseconds = 250;
                        break;

                    case TimeoutScenario.EraseMemoryBlock:
                        milliseconds = 7000;
                        break;

                    case TimeoutScenario.WriteMemoryBlock:
                        // A real flash write replies only after the kernel's Vpp settle and programming
                        // (~0.3s on a BlackBox); a late reply is lost once STPTO expires. STPX returns as
                        // soon as the reply arrives, so this only bounds a failure.
                        milliseconds = 1200;
                        break;

                    case TimeoutScenario.SendKernel:
                        milliseconds = 50;
                        break;

                    case TimeoutScenario.DataLogging1:
                        milliseconds = 25;
                        break;

                    case TimeoutScenario.DataLogging2:
                        milliseconds = 40;
                        break;

                    case TimeoutScenario.DataLogging3:
                        milliseconds = 60;
                        break;

                    case TimeoutScenario.DataLogging4:
                        milliseconds = 80;
                        break;

                    case TimeoutScenario.DataLoggingStreaming:
                        // This is hacky, but the code path is not supported anyway.
                        // I had hoped to use ATMA or STMA to monitor the bus and log
                        // data, but that hasn't worked.  Also see SetTimeoutMilliseconds.
                        milliseconds = -1;
                        break;

                    case TimeoutScenario.Maximum:
                        return 1020;

                    default:
                        throw new NotImplementedException("Unknown timeout scenario " + scenario);
                }
            }
            else
            {
                throw new NotImplementedException("Since when did ScanTool devices support 4x?");
            }

            return milliseconds;
        }

        /// <summary>
        /// Set the timeout to the device. If this is set too low, the device
        /// will return 'No Data'. The ST Equivalent timeout command doesn't have
        /// the same 1020 millisecond limit since it takes an integer milliseconds
        /// as a paramter.
        /// </summary>
        public override async Task<bool> SetTimeoutMilliseconds(int milliseconds)
        {
            if (milliseconds == -1)
            {
                // This doesn't actually work yet, but I think it should be possible.
                // To test this code path, change this value in the constructor:
                // this.SupportsStreamLogging = false;
                return await this.SendAndVerify("STMA", "");
            }
            else
            {
                return await this.SendAndVerify("STPTO " + milliseconds, "OK");
            }           
        }

        /// <summary>
        /// The STN can be told how many replies to wait for (STPX <c>R:n</c>).
        /// </summary>
        public override bool TakesReplyPlans => true;

        /// <summary>
        /// Send a message without a plan from the core: wait for one reply.
        /// </summary>
        public override Task<bool> SendMessage(Message message)
        {
            return this.SendMessage(message, ReplyPlan.Count(1));
        }

        /// <summary>
        /// Send a message and collect its replies.
        /// </summary>
        /// <remarks>
        /// This initially used standard ELM commands, however the ScanTool family
        /// of devices supports an "STPX" command that simplifies things a lot.
        /// Timeout adjustements are no longer needed, and longer packets are supported.
        ///
        /// The STN hears the bus only while an STPX runs, so it is told what to listen for: the
        /// reply plan from the command table, as <c>R:n</c>, or no count to listen until the bus is
        /// quiet.
        /// </remarks>
        public override async Task<bool> SendMessage(Message message, ReplyPlan plan)
        {
            byte[] messageBytes = message.GetBytes();

            StringBuilder builder = new StringBuilder();
            builder.Append("STPX H:");
            builder.Append(messageBytes[0].ToString("X2"));
            builder.Append(messageBytes[1].ToString("X2"));
            builder.Append(messageBytes[2].ToString("X2"));

            if (plan.Replies.HasValue)
            {
                builder.AppendFormat(", R:{0}", plan.Replies.Value);
            }

            bool noReply = plan.ExpectsNoReply;

            if (messageBytes.Length < 200)
            {
                // Short messages can be sent with a single write to the ScanTool.
                builder.Append(", D:");
                for(int index = 3; index < messageBytes.Length; index++)
                {
                    builder.Append(messageBytes[index].ToString("X2"));
                }

                string dataResponse = await this.SendRequest(builder.ToString());
                if (!this.ProcessResponse(dataResponse, "STPX with data", allowEmpty: noReply))
                {
                    if (dataResponse == string.Empty || dataResponse == "STOPPED" || dataResponse == "?")
                    {
                        // These will happen if the bus is quiet, for example right after uploading the kernel.
                        // They are traced during the SendRequest code. No need to repeat that message.
                    }
                    else
                    {
                        this.Logger.AddUserMessage("Unexpected response to STPX with data: " + dataResponse);
                    }
                    return false;
                }
            }
            else
            {
                // Long messages need to be sent in two steps: first the STPX command, then the data payload.
                builder.Append(", L:");
                int dataLength = messageBytes.Length - 3;
                builder.Append(dataLength.ToString());

                string header = builder.ToString();
                for (int attempt = 1; attempt <= 5; attempt++)
                {
                    string headerResponse = await this.SendRequest(header);
                    if (headerResponse != "DATA")
                    {
                        this.Logger.AddUserMessage("Unexpected response to STPX header: " + headerResponse);
                        continue;
                    }

                    break;
                }

                builder = new StringBuilder();
                for (int index = 3; index < messageBytes.Length; index++)
                {
                    builder.Append(messageBytes[index].ToString("X2"));
                }

                string data = builder.ToString();
                string dataResponse = await this.SendRequest(data);

                if (!this.ProcessResponse(dataResponse, "STPX payload", noReply))
                {
                    this.Logger.AddUserMessage("Unexpected response to STPX payload: " + dataResponse);
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// Borrowed from the AllPro class just for testing. Should be removed after STPX is working.
        /// </summary>
        private void ParseMessage(byte[] messageBytes, out string header, out string payload)
        {
            // The incoming byte array needs to separated into header and payload portions,
            // which are sent separately.
            string hexRequest = messageBytes.ToHex();
            header = hexRequest.Substring(0, 9);
            payload = hexRequest.Substring(9);
        }

        /// <summary>
        /// Try to read an incoming message from the device.
        /// </summary>
        public override async Task Receive()
        {
            try
            {
                string response = await this.ReadELMLine();
                this.ProcessResponse(response, "receive");

                if (this.getRecievedMessageCount!() == 0)
                {
                   // await this.ReceiveViaMonitorMode();
                }
            }
            catch (TimeoutException)
            {
                this.Logger.AddDebugMessage("Timeout during receive.");
                // await this.ReceiveViaMonitorMode();
            }
        }

        public override async Task<byte?> ReadBroadcastState(byte command)
        {
            await this.SendNoReply("STM");
            await Task.Delay(400);
            await this.SendNoReply("\r");
            string monitorResponse;
            try
            {
                monitorResponse = await this.ReadELMLine();
            }
            catch (TimeoutException)
            {
                this.Logger.AddDebugMessage("Timeout waiting for STM response.");
                return null;
            }
            this.Logger.AddDebugMessage("Response to STM: " + monitorResponse);
            return FindBroadcastState(monitorResponse, command);
        }

        /// <summary>
        /// This doesn't actually work yet, but I like the idea...
        /// </summary>
        private async Task ReceiveViaMonitorMode()
        {
            try
            {
                string monitorResponse = await this.SendRequest("AT MA");
                this.Logger.AddDebugMessage("Response to AT MA 1: " + monitorResponse);

                if (monitorResponse != ">?")
                {
                    string response = await this.ReadELMLine();
                    this.ProcessResponse(monitorResponse, "receive via monitor");
                }
            }
            catch(TimeoutException)
            {
                this.Logger.AddDebugMessage("Timeout during receive via monitor mode.");
            }
            finally
            { 
                string stopMonitorResponse = await this.SendRequest("AT MA");
                this.Logger.AddDebugMessage("Response to AT MA 2: " + stopMonitorResponse);
            }
        }
    }
}
