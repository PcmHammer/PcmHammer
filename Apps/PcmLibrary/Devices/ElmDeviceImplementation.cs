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
    /// This class encapsulates code that is shared by AllProDevice and ScanToolDevice.
    /// </summary>
    public class ElmDeviceImplementation
    {
        protected IPort Port { get; private set; }

        protected ILogger Logger { get; private set; }

        public int MaxSendSize { get; protected set; }

        public int MaxReceiveSize { get; protected set; }

        public bool Supports4X { get; protected set; }

        public bool SupportsStreamLogging { get; protected set; }

        public TimeoutScenario TimeoutScenario { get; set; }

        protected readonly Action<Message>? enqueue;

        protected readonly Func<int>? getRecievedMessageCount;

        /// <summary>
        /// Constructor.
        /// </summary>
        public ElmDeviceImplementation(
            Action<Message>? enqueue,
            Func<int>? getRecievedMessageCount,
            IPort port,
            ILogger logger)
        {
            this.enqueue = enqueue;
            this.getRecievedMessageCount = getRecievedMessageCount;
            this.Port = port;
            this.Logger = logger;

            // These are only relevant for device initialization.
            // After that, configuration from the derived classes will be used instead.
            this.MaxReceiveSize = 200;
            this.MaxSendSize = 200;
            this.Supports4X = false;
        }

        /// <summary>
        /// This string is what will appear in the drop-down list in the UI.
        /// </summary>
        public virtual string GetDeviceType()
        {
            throw new NotImplementedException("This is only implemented by derived classes.");
        }

        /// <summary>
        /// Confirm that we're actually connected to the right device, and initialize it.
        /// </summary>
        public virtual async Task<bool> Initialize()
        {
            // This is common across all ELM-based devices.
            // Send a cr/lf to prevent the ATZ failing.
            await this.SendRequest("");

            // Reset
            string response = await this.SendRequest("AT Z");
            this.Logger.AddDebugMessage(response);

            if(string.IsNullOrWhiteSpace(response))
            {
                this.Logger.AddDebugMessage($"No device found on {this.Port.ToString()}");
                return false;
            }

            this.Logger.AddDebugMessage(await this.SendRequest("AT E0")); // disable echo
            this.Logger.AddDebugMessage(await this.SendRequest("AT S0")); // no spaces on responses

            string voltage = await this.SendRequest("AT RV");             // Get Voltage
            this.Logger.AddUserMessage("Voltage: " + voltage);

            // First we check for known-bad ELM clones.
            string elmID = await this.SendRequest("AT I");                // Identify (ELM)
            if (elmID != "?")
            {
                this.Logger.AddUserMessage("Elm ID: " + elmID);
                if (elmID.Contains("ELM327 v1.5"))
                {
                    // TODO: Add a URL to a web page with a list of supported devices.
                    // No such web page exists yet, but I'm sure we'll create one some day...
                    this.Logger.AddUserMessage("ERROR: This OBD2 interface is not supported.");
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// Get the time required for the given scenario.
        /// </summary>
        public virtual int GetTimeoutMilliseconds(TimeoutScenario scenario, VPWSpeed speed)
        {
            // This base class is only instantiated for device-independent initialization.
            return 250;
        }

        /// <summary>
        /// Set the timeout to the device. If this is set too low, the device
        /// will return 'No Data'. ELM327 is limited to 1020 milliseconds maximum.
        /// </summary>
        public virtual async Task<bool> SetTimeoutMilliseconds(int milliseconds)
        {
           int parameter = Math.Min(Math.Max(1, (milliseconds / 4)), 255);
           string value = parameter.ToString("X2");
           return await this.SendAndVerify("AT ST " + value, "OK");
        }

        /// <summary>
        /// Send a message, do not expect a response.
        /// </summary>
        public virtual Task<bool> SendMessage(Message message)
        {
            throw new NotImplementedException("This is only implemented by derived classes.");
        }

        /// <summary>
        /// True when the interface can be told how many replies to wait for, so a send that gets
        /// no reply returns at once: the ScanTool's STPX.
        /// </summary>
        public virtual bool TakesReplyPlans => false;

        /// <summary>
        /// Send a message, with what the core expects back. An interface that cannot use the plan
        /// sends as <see cref="SendMessage(Message)"/> does.
        /// </summary>
        public virtual Task<bool> SendMessage(Message message, ReplyPlan plan) => this.SendMessage(message);

        /// <summary>
        /// Try to read an incoming message from the device.
        /// </summary>
        public virtual Task Receive()
        {
            throw new NotImplementedException("This is only implemented by derived classes.");
        }

        public virtual Task<byte?> ReadBroadcastState(byte command)
        {
            throw new NotImplementedException("This is only implemented by derived classes.");
        }

        /// <summary>
        /// Find a header+command in a monitor-mode dump and return the byte that follows it. Null when
        /// the header is absent, or present with nothing after it.
        /// </summary>
        protected static byte? FindBroadcastState(string monitorResponse, byte command)
        {
            string header = $"{Priority.Physical0:X2}{DeviceId.Tool:X2}{DeviceId.Pcm:X2}{command:X2}";
            int index = monitorResponse.IndexOf(header, StringComparison.OrdinalIgnoreCase);
            if (index < 0)
            {
                return null;
            }

            // Monitor output may or may not space out the bytes, so take the next two hex digits
            // wherever they fall rather than assuming a fixed offset.
            var digits = new StringBuilder(2);
            for (int i = index + header.Length; i < monitorResponse.Length && digits.Length < 2; i++)
            {
                char c = monitorResponse[i];
                if (Uri.IsHexDigit(c))
                {
                    digits.Append(c);
                }
                else if (c != ' ')
                {
                    break;
                }
            }

            return digits.Length == 2
                ? Convert.ToByte(digits.ToString(), 16)
                : (byte?)null;
        }
        /// <summary>
        /// Send a request in string form, wait for a response (for init)
        /// </summary>
        /// <remarks>
        /// The API for this method (sending a string, returning a string) matches
        /// the way that we need to communicate with ELM and STN devices for setup
        /// </remarks>
        public async Task<string> SendRequest(string request)
        {
            this.Logger.AddDebugMessage("TX: " + request);
            
            try
            {
                await this.Port.Send(Encoding.ASCII.GetBytes(request + " \r"));
                string response = await ReadELMLine();
                return response;
            }
            catch (TimeoutException)
            {
                return string.Empty;
            }
        }

        public async Task SendNoReply(string message)
        {
            try
            {
                await this.Port.Send(Encoding.ASCII.GetBytes(message + " \r"));
            }
            catch {
                throw new IOException("Failed to send message: " + message);
            }
        }

        /// <summary>
        /// Send a command to the device, confirm that we got the response we expect. 
        /// </summary>
        /// <remarks>
        /// This is primarily for use in the Initialize method, where we're talking to the 
        /// interface device rather than the PCM.
        /// </remarks>
        public async Task<bool> SendAndVerify(string message, string expectedResponse)
        {
            string actualResponse = await this.SendRequest(message);

            if (string.Equals(actualResponse, expectedResponse))
            {
                this.Logger.AddDebugMessage(actualResponse);
                return true;
            }

            this.Logger.AddDebugMessage("Did not recieve expected response. Received \"" + actualResponse + "\" expected \"" + expectedResponse + "\"");
            return false;
        }

        /// <summary>
        /// Reads and filters a line from the device, returns it as a string
        /// </summary>
        /// <remarks>
        /// Strips Non Printable, >, and Line Feeds. Converts Carriage Return to Space. Strips leading and trailing whitespace.
        /// </remarks>
        protected async Task<string> ReadELMLine()
        {
            // (MaxReceiveSize * 2) + 2 for Checksum + longest possible prompt. Minimum prompt 2 CR + 1 Prompt, +2 extra
            int maxPayload = (MaxReceiveSize * 2) + 7;

            // A buffer to receive a single byte.
            byte[] b = new byte[1];

            // Use StringBuilder to collect the bytes.
            StringBuilder builtString = new StringBuilder();

            for (int i = 0; i < maxPayload; i++)
            {
                // Receive a single byte. Ports report their read timeout as a zero-byte read; retrying
                // would turn one quiet adapter into thousands of back-to-back timeouts.
                if (await this.Port.Receive(b, 0, 1) == 0)
                {
                    throw new TimeoutException("Timed out waiting for the ELM/STN prompt.");
                }

                // Is it the prompt '>'.
                if (b[0] == '>')
                {
                    // Prompt found, we're done.
                    break;
                }

                // Is it a CR
                if (b[0] == 13)
                {
                    // CR found, replace with space.
                    b[0] = 32;
                }

                // Printable characters only.
                if (b[0] >= 32 && b[0] <= 126)
                {
                    // Append it to builtString.
                    builtString.Append((char)b[0]);
                }
            }

            // Convert to string, trim and return
            return builtString.ToString().Trim();
        }

        /// <summary>
        /// Collects a line with ReadELMLine() and converts it to a Message
        /// </summary>
        protected async Task<Response<Message>> ReadELMPacket()
        {
            //this.Logger.AddDebugMessage("Trace: ReadELMPacket");

            string response = await ReadELMLine();

            byte[] message = response.ToBytes();

            return Response.Create(ResponseStatus.Success, new Message(message));
        }

        /// <summary>
        /// Process responses from the ELM/ST devices.
        /// </summary>
        protected bool ProcessResponse(string rawResponse, string context, bool allowEmpty = false)
        {
            if (string.IsNullOrWhiteSpace(rawResponse))
            {
                if (allowEmpty)
                {
                    this.Logger.AddDebugMessage("Empty response to " + context + ". OK.");
                    return true;
                }
                else
                {
                    this.Logger.AddDebugMessage("Empty response to " + context + ". That's not OK.");
                    return false;
                }
            }

            if (rawResponse == "OK")
            {
                return true;
            }

            // We sent successfully, but the PCM didn't reply immediately.
            if (rawResponse == "NO DATA")
            {
                this.Logger.AddDebugMessage("NO DATA in response to " + context + ".");
                return true;
            }

            string[] segments = rawResponse.Split('<');
            foreach (string segment in segments)
            {
                if (segment.IsHex())
                {
                    string[] hexResponses = segment.Split(' ');
                    foreach (string singleHexResponse in hexResponses)
                    {
                        byte[] deviceResponseBytes = singleHexResponse.ToBytes();
                        if (deviceResponseBytes.Length > 0)
                        {
                            Array.Resize(ref deviceResponseBytes, deviceResponseBytes.Length - 1); // remove checksum byte
                        }

                        // No "RX:" line here: the device logs each message as it queues it.
                        Message response = new Message(deviceResponseBytes);
                        this.enqueue!(response);
                    }

                    return true;
                }

                if (segment.EndsWith("OK"))
                {
                    this.Logger.AddDebugMessage("WTF: Response not valid, but ends with OK.");
                    return true;
                }

                this.Logger.AddDebugMessage(
                    string.Format(
                        "Unexpected response to {0}: {1}",
                        context,
                        segment));
            }

            return false;
        }

    }
}
