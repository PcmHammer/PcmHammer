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
    public class LogStartFailedException : Exception
    {
        public LogStartFailedException() : base("Unable to start logging.")
        { }

        public LogStartFailedException(string message) : base(message)
        { }
    }

    /// <summary>
    /// From the application's perspective, this class is the API to the vehicle.
    /// </summary>
    public partial class Vehicle : IDisposable
    {
        /// <summary>
        /// Builds the GMLAN messages used when the module being logged is on CAN.
        /// </summary>
        private readonly GMLAN gmlan = new GMLAN();

        /// <summary>
        /// Create a logger.
        /// </summary>
        /// <remarks>
        /// Varies with the device's capability and with the bus the module was found on: DPIDs are a
        /// VPW mechanism, so a CAN module is polled instead.
        /// </remarks>
        public Logger CreateLogger(
            uint osid,
            IEnumerable<LogColumn> columns,
            ILogger uiLogger)
        {
            return Logger.Create(
                this,
                osid,
                columns,
                this.protocol.SupportsSingleDpidLogging,
                this.protocol.SupportsStreamLogging,
                this.LastDetectedBus ?? BusProtocol.VPW,
                uiLogger);
        }

        /// <summary>
        /// Read one parameter from the selected CAN module (GMLAN service 0x22), one PID per
        /// exchange.
        /// </summary>
        /// <remarks>
        /// Sent once, with one receive window, as before. The exchange check reads past the
        /// device's echo of its own frame and a late reply to an earlier read. A refusal comes back
        /// as the parser reads it: Error for "service not supported", Refused for any other code.
        /// </remarks>
        public Task<Response<byte[]>> ReadCanParameter(ushort pid)
        {
            return this.protocol.Request(
                this.gmlan.CreateParameterRequest(pid),
                message => this.gmlan.ParseParameterResponse(message, pid),
                CancellationToken.None,
                maxTimeouts: 1,
                accept: _ => (m => true),
                sends: 1,
                clearInterface: false);
        }

        /// <summary>
        /// How long to wait for the PCM to answer one configuration request. Rows from a stream that is
        /// still running are interleaved with the answer, and over Bluetooth reads return in pieces, so
        /// this is a time, not a number of reads.
        /// </summary>
        private static readonly TimeSpan ConfigurationAnswerTime = TimeSpan.FromSeconds(2);

        /// <summary>
        /// Prepare the PCM to begin sending collections of parameters. Parameters the PCM refuses are
        /// added to <paramref name="unsupported"/> and dropped from the configuration rather than
        /// ending the session.
        /// </summary>
        /// <remarks>
        /// Refusing to log at all because one parameter is unavailable made a long parameter list
        /// unusable: the list offers far more than any single operating system implements, so picking
        /// an unlucky one meant nothing logged and a stack trace to interpret. Dropping it keeps the
        /// rest of the profile working, which is what the user asked for.
        ///
        /// Safe to drop mid-configuration because position is only advanced for parameters the PCM
        /// accepted, and the refused column is removed from the group afterwards - so what the row
        /// parser expects and what the PCM sends stay in step.
        ///
        /// Each configuration is a request (step 8 of Docs/comms-layer-design.md), sent once and
        /// waited on for <see cref="ConfigurationAnswerTime"/>: the exchange check drops the rows of a
        /// stream that was running a moment ago.
        /// </remarks>
        public async Task<DpidCollection> ConfigureDpids(
            DpidConfiguration dpidConfiguration, uint osid, List<Parameter> unsupported)
        {
            List<byte> dpids = new List<byte>();

            await this.SetDeviceTimeout(TimeoutScenario.ReadProperty);

            // If we were logging, the queue might be full of incoming data.
            this.ClearDeviceMessageQueue();

            // This seemed like a good idea, but it causes "service vehicle soon" on the dash.
            // Message suppressChatter = this.vpw.CreateDisableNormalMessageTransmission();
            // await this.SendMessage(suppressChatter);

            foreach (ParameterGroup group in dpidConfiguration.ParameterGroups)
            {
                int position = 1;
                List<LogColumn> refused = new List<LogColumn>();

                // ToList: the group's columns are edited below once the PCM has had its say.
                foreach (LogColumn column in group.LogColumns.ToList())
                {
                    PidParameter? pidParameter = column.Parameter as PidParameter;
                    RamParameter? ramParameter = column.Parameter as RamParameter;
                    Message configurationMessage;
                    int byteCount;

                    if (pidParameter != null)
                    {
                        configurationMessage = this.vpw.ConfigureDynamicData(
                            (byte)group.Dpid,
                            DefineBy.Pid,
                            position,
                            pidParameter.ByteCount,
                            pidParameter.PID);
                        byteCount = pidParameter.ByteCount;
                    }
                    else if (ramParameter != null)
                    {
                        uint address;
                        if (!ramParameter.TryGetAddress(osid, out address))
                        {
                            // Nothing was sent, so no answer can come: this ends the start, as it did
                            // after waiting out the answer time for one.
                            logger.AddUserMessage(
                                string.Format("Parameter {0} is not defined for PCM {1}",
                                ramParameter.Name,
                                osid));
                            throw new ApplicationException("Unable to request parameter: " + column.ToString());
                        }

                        configurationMessage = this.vpw.ConfigureDynamicData(
                            (byte)group.Dpid,
                            DefineBy.Address,
                            position,
                            ramParameter.ByteCount,
                            address);
                        byteCount = ramParameter.ByteCount;
                    }
                    else
                    {
                        throw new LogStartFailedException(
                            $"Why does this ParameterGroup contain a {column.Parameter.GetType().Name}? See {column.Parameter.Name}.");
                    }

                    Response<bool> answer = await this.protocol.Request(
                        configurationMessage,
                        ParseConfigurationAnswer,
                        CancellationToken.None,
                        sends: 1,
                        clearInterface: false,
                        waitFor: ConfigurationAnswerTime);

                    if (answer.Status == ResponseStatus.Refused)
                    {
                        // This PCM does not implement this parameter. Drop it and keep going; it
                        // contributes no bytes, so the next parameter takes this one's position.
                        logger.AddUserMessage(
                            column.Parameter.Name + " is not available on this PCM, so it will not be logged.");
                        unsupported.Add(column.Parameter);
                        refused.Add(column);
                        continue;
                    }

                    if (answer.Status == ResponseStatus.Error)
                    {
                        throw new LogStartFailedException("Unable to send DPID configuration request.");
                    }

                    if (answer.Status != ResponseStatus.Success)
                    {
                        throw new ApplicationException("Unable to request parameter: " + column.ToString());
                    }

                    logger.AddDebugMessage("Configured " + column.ToString());
                    position += byteCount;
                }

                foreach (LogColumn column in refused)
                {
                    group.LogColumns.Remove(column);
                }

                // A group whose every parameter was refused was never configured, so the PCM must not
                // be asked for it.
                if (group.LogColumns.Count > 0)
                {
                    dpids.Add((byte)group.Dpid);
                }
            }

            dpidConfiguration.ParameterGroups.RemoveAll(g => g.LogColumns.Count == 0);

            return new DpidCollection(dpids.ToArray());
        }

        /// <summary>
        /// The PCM's answer to one DPID configuration: <c>6C</c> and the DPID when it took the
        /// parameter. A refusal (<c>7F 2C</c>) is not read, so the request reports it as Refused.
        /// </summary>
        private static Response<bool> ParseConfigurationAnswer(Message message)
        {
            return message.Length > 3 && message[3] == Mode.ConfigureDynamicData + Mode.Response
                ? Response.Create(ResponseStatus.Success, true)
                : Response.Create(ResponseStatus.UnexpectedResponse, false);
        }

        /// <summary>
        /// Begin data logging.
        /// </summary>
        /// <remarks>
        /// In the future we could make "bool streaming" into an enum, with
        /// Fast, Slow, and  Mixed options. Mixed mode would request some 
        /// parameters at 10hz and others at 5hz.
        /// 
        /// This would require the user to specify, or the app to just know,
        /// which parameters to poll at 5hz rather than 10hz. A list of
        /// 5hz-friendly parameters is not out of the question. Some day.
        /// 
        /// The PCM always sends an error response to these messages, so
        /// we just ignore responses in all cases.
        ///
        /// Each is a stream on the core (<see cref="Protocol.StartStream"/>); the rows come out of
        /// <see cref="ReadLogData"/>, which reads past the refusals.
        /// </remarks>
        public async Task<bool> RequestDpids(DpidCollection dpids, bool streaming)
        {
            if (streaming)
            {
                // Request all of the parameters at 5hz using stream 1.
                Message step1 = this.vpw.RequestDpids(dpids, VPW.DpidRequestType.Stream1);
                if (!await this.protocol.StartStream(step1))
                {
                    return false;
                }

                // Request all of the parameters at 5hz using stream 2. Now we get them all at 10hz.
                Message step2 = this.vpw.RequestDpids(dpids, VPW.DpidRequestType.Stream2);
                if (!await this.protocol.StartStream(step2))
                {
                    return false;
                }
            }
            else
            {
                // Request one row of data.
                Message startMessage = this.vpw.RequestDpids(dpids, VPW.DpidRequestType.SingleRow);
                if (!await this.protocol.StartStream(startMessage))
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// Whether the PCM answers one-row requests (<c>2A 01</c>): asks for one row and reads it.
        /// </summary>
        /// <returns>
        /// False when the PCM refuses the request as not supported (code 12), as the P08 does: no
        /// rows will come, and the slow logger takes them from a stream instead
        /// (<see cref="RequestRowFromStream"/>). True otherwise, a timeout included, so logging goes
        /// on as before.
        /// </returns>
        public async Task<bool> TakesOneRowRequests(DpidCollection dpids)
        {
            if (!await this.RequestDpids(dpids, streaming: false))
            {
                return true;
            }

            // Every row of the answer is read, so none is left over for the first row of the log.
            for (int read = 0; read < dpids.Dpids.Length; read++)
            {
                Response<RawLogData> row = await this.protocol.ReadRow(
                    this.ParseLogRow,
                    CancellationToken.None,
                    refusalEnds: code => code == Submode.SubFunctionNotSupported);

                if (row.Status == ResponseStatus.Refused)
                {
                    return false;
                }

                if (row.Status != ResponseStatus.Success)
                {
                    break;
                }
            }

            return true;
        }

        /// <summary>
        /// Ask a PCM that has no one-row request for one row: start stream 1 (<c>2A 14</c>). The
        /// row comes out of <see cref="ReadLogData"/>, which reads past the stream's refusal, and
        /// <see cref="HaltRowStream"/> stops the stream after it.
        /// </summary>
        /// <remarks>
        /// Halting after each row is faster than keeping the stream running, and leaves nothing
        /// streaming between rows.
        /// </remarks>
        public Task<bool> RequestRowFromStream(DpidCollection dpids)
        {
            return this.protocol.StartStream(this.vpw.RequestDpids(dpids, VPW.DpidRequestType.Stream1));
        }

        /// <summary>
        /// Stop the stream a row was taken from (<see cref="RequestRowFromStream"/>), with the halt
        /// the P08 takes (<see cref="VPW.HaltAllDpids"/>), and drop what it has already sent.
        /// </summary>
        public Task<bool> HaltRowStream()
        {
            return this.protocol.StopStream(this.vpw.HaltAllDpids());
        }

        /// <inheritdoc cref="Device.SupportsRowFromStream"/>
        public bool SupportsRowFromStream => this.protocol.SupportsRowFromStream;

        /// <summary>
        /// Tell the PCM to stop streaming, and drop whatever it has already sent.
        /// </summary>
        /// <remarks>
        /// A stream runs until it is stopped, so pausing our end is not enough: anything else that
        /// wants the bus - reading trouble codes, say - otherwise reads log rows instead of answers.
        /// </remarks>
        public Task<bool> StopDpidStream(DpidCollection dpids)
        {
            return this.protocol.StopStream(this.vpw.RequestDpids(dpids, VPW.DpidRequestType.Halt));
        }

        /// <summary>
        /// Read a dpid response from the PCM.
        /// </summary>
        /// <remarks>
        /// A row of the stream an earlier RequestDpids set running (<see cref="Protocol.ReadRow{T}"/>):
        /// up to four messages, ending at the first window with nothing, as before. The exchange check
        /// decides what is a row and the row parser reads it; refusals are logged and read past. No
        /// address rule is in force, as before: filtering a stream could drop log rows.
        /// </remarks>
        public async Task<RawLogData?> ReadLogData()
        {
            Response<RawLogData> row = await this.protocol.ReadRow(this.ParseLogRow, CancellationToken.None);
            return row.Status == ResponseStatus.Success ? row.Value : null;
        }

        private Response<RawLogData> ParseLogRow(Message message)
        {
            return this.vpw.TryParseRawLogData(message, out RawLogData data)
                ? Response.Create(ResponseStatus.Success, data)
                : Response.Create(ResponseStatus.UnexpectedResponse, (RawLogData)null!);
        }

        /// <summary>
        /// This is needed to keep streaming logging active.
        /// </summary>
        /// <remarks>
        /// Sent between rows, through the gate (<see cref="Protocol.Send"/>). It gets no reply, so the
        /// stream stays the exchange in flight.
        /// </remarks>
        public async Task SendDataLoggerPresentNotification()
        {
            Message message = this.vpw.CreateDataLoggerPresentNotification();
            await this.protocol.Send(message);
        }

        /// <summary>
        /// Read one PID (VPW mode 22). The crank relearn polls with it.
        /// </summary>
        /// <remarks>
        /// One receive window and one send, as before; a send that fails is no longer tried again.
        /// The exchange check takes only the reply for this PID, so a late reply to an earlier poll
        /// is no longer read as this one's value.
        /// </remarks>
        public Task<Response<int>> GetPid(UInt32 pid)
        {
            return this.protocol.Request(
                this.vpw.CreatePidRequest(pid),
                this.vpw.ParsePidResponse,
                CancellationToken.None,
                maxTimeouts: 1,
                sends: 1,
                clearInterface: false);
        }

        public async Task<Response<uint>> GetRam(int address)
        {
            return await this.protocol.Request(
                this.vpw.CreateRamRequest(address),
                this.vpw.ParseRamResponse,
                CancellationToken.None);
        }

        /// <summary>
        /// For historical reference only.
        /// </summary>
        /// <returns></returns>
        public async Task<bool> StartLogging_Old()
        {
            // NOT SUPPORTED (in my ROM anyway, need to try others)
            // 19F3 - transmission temprature
            // 1602 - oil temperature
            // 125D - knock retard
            // 19F5 - current gear
            // 125E - knock count, two-byte

            // Configure logging parameters
            // DPID numbers 0xF2-0xFE all work
            // 0xFE is highest priority
            // 0xFA is very slow
            byte dpid1 = 0xFE;


            // Load 2 bytes of SAE RPM to DPID positions 1 and 2
            Message message = this.vpw.ConfigureDynamicData(dpid1, DefineBy.Pid, 1, 2, 0x000C);
            if (!await this.protocol.SendMessage(message))
            {
                return false;
            }

            // load 2 bytes from SAE MAF to positions 3 and 4
            message = this.vpw.ConfigureDynamicData(dpid1, DefineBy.Pid, 3, 2, 0x0010);
            if (!await this.protocol.SendMessage(message))
            {
                return false;
            }

            // load 1 byte of SAE MAP to position 5
            message = this.vpw.ConfigureDynamicData(dpid1, DefineBy.Pid, 5, 1, 0x000B);
            if (!await this.protocol.SendMessage(message))
            {
                return false;
            }

            // load 1 byte of SAE TPS to position 6
            message = this.vpw.ConfigureDynamicData(dpid1, DefineBy.Pid, 6, 1, 0x0011);
            if (!await this.protocol.SendMessage(message))
            {
                return false;
            }

            byte dpid2 = 0xFD;

            // Load SAE IAT to DPID position 1
            message = this.vpw.ConfigureDynamicData(dpid2, DefineBy.Pid, 1, 1, 0x000F);
            if (!await this.protocol.SendMessage(message))
            {
                return false;
            }

            // Load SAE coolant temperature to position 2
            message = this.vpw.ConfigureDynamicData(dpid2, DefineBy.Pid, 2, 1, 0x0005);
            if (!await this.protocol.SendMessage(message))
            {
                return false;
            }

            // load 1 byte of SAE trans temp to position 3 (this is raw sensor value.)
            message = this.vpw.ConfigureDynamicData(dpid2, DefineBy.Pid, 3, 1, 0x19AD);
            if (!await this.protocol.SendMessage(message))
            {
                return false;
            }

            // load 1 byte of SAE speed (KMH) to position 4 
            message = this.vpw.ConfigureDynamicData(dpid2, DefineBy.Pid, 4, 1, 0x000D);
            if (!await this.protocol.SendMessage(message))
            {
                return false;
            }

            // load 1 byte of GM Knock to position 5
            message = this.vpw.ConfigureDynamicData(dpid2, DefineBy.Pid, 5, 1, 0x11A6);
            if (!await this.protocol.SendMessage(message))
            {
                return false;
            }

            // load 1 byte of GM fuel status to position 6 
            message = this.vpw.ConfigureDynamicData(dpid2, DefineBy.Pid, 6, 1, 0x1105);
            if (!await this.protocol.SendMessage(message))
            {
                return false;
            }

            /*
            byte dpid3 = 0xFC;

            // Load left LTFT to position 1
            message = this.vpw.ConfigureDynamicData(dpid3, DefineBy.Pid, 1, 1, 0x0007);
            if (!await this.protocol.SendMessage(message))
            {
                return false;
            }

            // Load right LTFT to position 2
            message = this.vpw.ConfigureDynamicData(dpid3, DefineBy.Pid, 2, 1, 0x0009);
            if (!await this.protocol.SendMessage(message))
            {
                return false;
            }

            // load 1 byte of Gm Target AFR to position 3 (0:1-25.5:1)
            message = this.vpw.ConfigureDynamicData(dpid3, DefineBy.Pid, 3, 1, 0x119E);
            if (!await this.protocol.SendMessage(message))
            {
                return false;
            }

            // load 1 byte of GM battery voltage to position 4
            message = this.vpw.ConfigureDynamicData(dpid3, DefineBy.Pid, 4, 1, 0x1141);
            if (!await this.protocol.SendMessage(message))
            {
                return false;
            }

            // load 1 byte of GM current BLM cell to position 5 
            message = this.vpw.ConfigureDynamicData(dpid3, DefineBy.Pid, 5, 1, 0x1190);
            if (!await this.protocol.SendMessage(message))
            {
                return false;
            }

            // load 1 byte of "normalized TPS" (so what's the other TPS parmeter?) to position 6
            message = this.vpw.ConfigureDynamicData(dpid3, DefineBy.Pid, 6, 1, 0x1151);
            if (!await this.protocol.SendMessage(message))
            {
                return false;
            }
            */

            // Start logging
            //message = this.vpw.BeginLogging(dpid1, dpid2);//, dpid3);
            if (!await this.protocol.SendMessage(message))
            {
                return false;
            }

            return true;
        }
    }
}
