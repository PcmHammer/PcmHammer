// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PcmHacking;

namespace Tests
{
    /// <summary>
    /// Step 8 of Docs/comms-layer-design.md: what reads the bus without a request of its own goes
    /// through the protocol core. Data logging is a stream (start, rows, halt), the DPID
    /// configuration is a request that waits by time, the bus monitors listen while they hold the
    /// gate, recovery detection listens through the gate, and an exploring tool's exchange
    /// collects everything heard.
    /// </summary>
    [TestClass]
    public class StreamTests
    {
        private const string RowFE = "6C F0 10 6A FE 01 02 03 04 05 06";
        private const string RowFD = "6C F0 10 6A FD 11 12 13 14 15 16";
        private const string Chatter = "48 6B 10 41 0C 0B B8";
        private const string OsidRequest = "6C 10 F0 3C 0A";
        private const string OsidReply = "6C F0 10 7C 0A 00 C0 76 7E";

        private static readonly DpidCollection TwoDpids = new DpidCollection(new byte[] { 0xFE, 0xFD });

        // ======== Logging: start, rows, halt ========

        [TestMethod]
        public async Task SingleRow_GoesOutWithItsRowCount()
        {
            (Vehicle vehicle, ScriptedDevice device, _) = Create();

            Assert.IsTrue(await vehicle.RequestDpids(TwoDpids, streaming: false));

            CollectionAssert.AreEqual(new[] { "6C 10 F0 2A 01 FE FD FF FF" }, Sent(device));
            Assert.AreEqual(ReplyPlan.Count(2), device.Plans[0], "Two DPIDs that are not padding: two rows.");
        }

        [TestMethod]
        public async Task Streaming_SendsBothRates()
        {
            (Vehicle vehicle, ScriptedDevice device, Protocol core) = Create();

            Assert.IsTrue(await vehicle.RequestDpids(TwoDpids, streaming: true));

            CollectionAssert.AreEqual(
                new[]
                {
                    core.VPW.RequestDpids(TwoDpids, VPW.DpidRequestType.Stream1).GetBytes().ToHex(),
                    core.VPW.RequestDpids(TwoDpids, VPW.DpidRequestType.Stream2).GetBytes().ToHex(),
                },
                Sent(device));
            Assert.AreEqual(ReplyPlan.Count(3), device.Plans[0], "The refusal and one row of each DPID.");
        }

        // ======== A PCM with no one-row request (the P08) ========

        private const string OneRowRefused = "6C F0 10 7F 2A 01 FE FD FF FF 12";
        private const string StreamRefused = "6C F0 10 7F 2A 14 FE FD 00 00 23";

        [TestMethod]
        public async Task OneRowRequests_RefusedAsNotSupported_AreNotTaken()
        {
            (Vehicle vehicle, ScriptedDevice device, MockLogger logger) = CreateWithLogger();
            device.Script(Hex(OneRowRefused));

            Assert.IsFalse(await vehicle.TakesOneRowRequests(TwoDpids));

            CollectionAssert.AreEqual(new[] { "6C 10 F0 2A 01 FE FD FF FF" }, Sent(device));
            CollectionAssert.Contains(logger.DebugMessages.ToList(), "VPW data stream refused, code 12.");
        }

        [TestMethod]
        public async Task OneRowRequests_AnsweredWithRows_AreTaken_AndEveryRowIsRead()
        {
            (Vehicle vehicle, ScriptedDevice device, _) = Create();
            device.Script(Hex(RowFE), Hex(RowFD));

            Assert.IsTrue(await vehicle.TakesOneRowRequests(TwoDpids));

            Assert.AreEqual(0, device.Unread, "No row is left over for the first row of the log.");
        }

        [TestMethod]
        public async Task OneRowRequests_AnotherRefusal_DoesNotSayTheyAreMissing()
        {
            (Vehicle vehicle, ScriptedDevice device, _) = Create();
            device.Script(Hex("6C F0 10 7F 2A 01 FE FD FF FF 22"), null);

            Assert.IsTrue(await vehicle.TakesOneRowRequests(TwoDpids), "Only code 12 says the request does not exist.");
        }

        [TestMethod]
        public async Task OneRowRequests_NoAnswer_LogsOnAsBefore()
        {
            // Nothing scripted: every receive window is empty.
            (Vehicle vehicle, _, _) = Create();

            Assert.IsTrue(await vehicle.TakesOneRowRequests(TwoDpids));
        }

        [TestMethod]
        public async Task RowFromStream_StartsStreamOne_ReadsPastItsRefusal_AndHaltsWithNoDpids()
        {
            (Vehicle vehicle, ScriptedDevice device, _) = Create();

            Assert.IsTrue(await vehicle.RequestRowFromStream(TwoDpids));
            device.Script(Hex(StreamRefused), Hex(RowFE), Hex(RowFD));
            RawLogData? first = await vehicle.ReadLogData();
            RawLogData? second = await vehicle.ReadLogData();
            Assert.IsTrue(await vehicle.HaltRowStream());

            Assert.AreEqual((byte)0xFE, first?.Dpid);
            Assert.AreEqual((byte)0xFD, second?.Dpid);
            CollectionAssert.AreEqual(
                new[] { "6C 10 F0 2A 14 FE FD 00 00", "6C 10 F0 2A 00" },
                Sent(device));
            Assert.AreEqual(ReplyPlan.Count(3), device.Plans[0], "The refusal and one row of each DPID.");
            Assert.AreEqual(ReplyPlan.None, device.Plans[1], "The halt gets no reply.");
        }

        [TestMethod]
        public async Task Rows_ReadPastRefusalsAndOtherTraffic()
        {
            (Vehicle vehicle, ScriptedDevice device, MockLogger logger) = CreateWithLogger();
            await vehicle.RequestDpids(TwoDpids, streaming: false);
            device.Script(Hex("6C F0 10 7F 2A 01 FE FD FF FF 12"), Hex(Chatter), Hex(RowFE), Hex(RowFD));

            RawLogData? first = await vehicle.ReadLogData();
            RawLogData? second = await vehicle.ReadLogData();

            Assert.AreEqual((byte)0xFE, first?.Dpid);
            CollectionAssert.AreEqual(Hex("01 02 03 04 05 06"), first!.Payload);
            Assert.AreEqual((byte)0xFD, second?.Dpid);
            CollectionAssert.Contains(logger.DebugMessages.ToList(), "VPW data stream refused, code 12.");
        }

        [TestMethod]
        public async Task Rows_AWindowWithNothingEndsTheRead()
        {
            (Vehicle vehicle, ScriptedDevice device, _) = Create();
            await vehicle.RequestDpids(TwoDpids, streaming: false);
            device.Script(null, Hex(RowFE));

            Assert.IsNull(await vehicle.ReadLogData());
            Assert.AreEqual(1, device.Unread, "The row after the empty window waits for the next read.");
        }

        [TestMethod]
        public async Task Rows_AtMostFourMessagesForOneRow()
        {
            (Vehicle vehicle, ScriptedDevice device, _) = Create();
            await vehicle.RequestDpids(TwoDpids, streaming: false);
            device.Script(Hex(Chatter), Hex(Chatter), Hex(Chatter), Hex(Chatter), Hex(RowFE));

            Assert.IsNull(await vehicle.ReadLogData());
            Assert.AreEqual(1, device.Unread);
        }

        [TestMethod]
        public async Task Rows_ARowTheParserCannotReadIsReadPast()
        {
            (Vehicle vehicle, ScriptedDevice device, _) = Create();
            await vehicle.RequestDpids(TwoDpids, streaming: false);
            device.Script(Hex("6C F0 10 6A FE 01 02"), Hex(RowFE));

            RawLogData? row = await vehicle.ReadLogData();

            CollectionAssert.AreEqual(Hex("01 02 03 04 05 06"), row?.Payload, "The short row was read past.");
            Assert.AreEqual(0, device.Unread);
        }

        [TestMethod]
        public async Task Halt_GetsNoReplyEmptiesTheQueueAndReportsWhatWasDropped()
        {
            (Vehicle vehicle, ScriptedDevice device, MockLogger logger) = CreateWithLogger();
            await vehicle.RequestDpids(TwoDpids, streaming: true);
            device.Script(Hex(Chatter), Hex(RowFE));
            await vehicle.ReadLogData();
            device.Arrive(Hex(RowFD), Hex(RowFE));

            Assert.IsTrue(await vehicle.StopDpidStream(TwoDpids));

            Assert.AreEqual("6C 10 F0 2A 00 FE FD 00 00", Sent(device).Last());
            Assert.AreEqual(ReplyPlan.None, device.Plans.Last());
            Assert.AreEqual(0, device.TakeQueued().Length, "The rows on their way are dropped.");
            CollectionAssert.Contains(
                logger.DebugMessages.ToList(),
                "Dropped 1 message(s) during the stream: other traffic, or rows that could not be read.");
        }

        [TestMethod]
        public async Task DataLoggerPresent_LeavesTheStreamInFlight()
        {
            (Vehicle vehicle, ScriptedDevice device, _) = Create();
            await vehicle.RequestDpids(TwoDpids, streaming: true);

            await vehicle.SendDataLoggerPresentNotification();
            device.Script(Hex(RowFE));

            Assert.AreEqual("6C FE F0 3F", Sent(device).Last());
            Assert.AreEqual(ReplyPlan.None, device.Plans.Last());
            Assert.AreEqual((byte)0xFE, (await vehicle.ReadLogData())?.Dpid);
        }

        [TestMethod]
        public async Task ARequestAfterTheStream_IsNotAnsweredByARow()
        {
            (Vehicle vehicle, ScriptedDevice device, Protocol core, MockLogger logger) = CreateAll();
            await vehicle.RequestDpids(TwoDpids, streaming: true);
            device.Arrive(Hex(RowFE));
            device.Script(Hex(RowFD), Hex(OsidReply));

            Response<bool> reply = await core.Request(
                new Message(Hex(OsidRequest)),
                message => Response.Create(ResponseStatus.Success, true),
                CancellationToken.None);

            Assert.AreEqual(ResponseStatus.Success, reply.Status);
            Assert.AreEqual(0, device.Unread, "The reply was the second message read, after the row.");
            Assert.IsTrue(
                logger.DebugMessages.Any(line => line.StartsWith("Left over from the VPW data stream exchange: " + RowFE, StringComparison.Ordinal)),
                "The queued row is logged as the stream's.");
        }

        [TestMethod]
        public async Task RowReads_WaitForARequestToFinish()
        {
            (Vehicle vehicle, ScriptedDevice device, Protocol core) = Create();
            await vehicle.RequestDpids(TwoDpids, streaming: true);

            // A monitor holds the gate, as a request does while it waits for its reply. (A monitor
            // also ends the stream in flight, so the row is not checked as one here.)
            await core.BeginMonitor(BusProtocol.VPW);
            device.Script(Hex(RowFE));
            Task<RawLogData?> row = vehicle.ReadLogData();
            await Task.Delay(50);

            Assert.IsFalse(row.IsCompleted);
            Assert.AreEqual(1, device.Unread);
            await core.EndMonitor();
            await Within(row);
        }

        // ======== The DPID configuration: a request that waits by time ========

        [TestMethod]
        public async Task Configuration_WaitsThroughRowsAndEmptyWindows()
        {
            (_, ScriptedDevice device, Protocol core) = Create();
            Message configure = core.VPW.ConfigureDynamicData(0xFE, DefineBy.Pid, 1, 2, 0x000C);

            // More empty windows than a request waits through by default.
            device.Script(Hex(RowFE), null, null, null, null, null, null, null, null, Hex(RowFD), Hex("6C F0 10 6C FE"));
            Response<bool> answer = await Configure(core, configure, TimeSpan.FromSeconds(5));

            Assert.AreEqual(ResponseStatus.Success, answer.Status);
            Assert.AreEqual(1, device.Sent.Count, "Sent once.");
            Assert.AreEqual(0, device.Unread);
        }

        [TestMethod]
        public async Task Configuration_ARefusalIsRefused()
        {
            (_, ScriptedDevice device, Protocol core) = Create();
            Message configure = core.VPW.ConfigureDynamicData(0xFE, DefineBy.Pid, 1, 2, 0x000C);
            byte[] refusal = Hex("6C F0 10 7F").Concat(configure.GetBytes().Skip(3)).Concat(new byte[] { 0x31 }).ToArray();
            device.Script(refusal);

            Response<bool> answer = await Configure(core, configure, TimeSpan.FromSeconds(5));

            Assert.AreEqual(ResponseStatus.Refused, answer.Status);
        }

        [TestMethod]
        public async Task Configuration_NoAnswer_TimesOutWhenTheWaitIsUp()
        {
            (_, ScriptedDevice device, Protocol core, MockLogger logger) = CreateAll();
            Message configure = core.VPW.ConfigureDynamicData(0xFE, DefineBy.Pid, 1, 2, 0x000C);

            Response<bool> answer = await Configure(core, configure, TimeSpan.FromMilliseconds(100));

            Assert.AreEqual(ResponseStatus.Timeout, answer.Status);
            Assert.AreEqual(1, device.Sent.Count, "Sent once.");
            CollectionAssert.Contains(logger.DebugMessages.ToList(), "No VPW configure dynamic data reply within 100 ms. Attempt #1.");
        }

        // ======== Monitors ========

        [TestMethod]
        public async Task Monitor_ARequestWaitsUntilItEnds()
        {
            (_, ScriptedDevice device, Protocol core) = Create();
            device.Script(Hex(OsidReply));
            Assert.IsTrue(await core.BeginMonitor(BusProtocol.VPW));

            Task<Response<bool>> request = core.Request(
                new Message(Hex(OsidRequest)),
                message => Response.Create(ResponseStatus.Success, true),
                CancellationToken.None);
            await Task.Delay(50);

            Assert.IsFalse(request.IsCompleted);
            Assert.AreEqual(0, device.Sent.Count, "Nothing goes out while the monitor runs.");

            await core.EndMonitor();
            Assert.AreEqual(ResponseStatus.Success, (await Within(request)).Status);
            CollectionAssert.AreEqual(new[] { OsidRequest }, Sent(device));
        }

        [TestMethod]
        public async Task Monitor_AskingAgainDoesNotTakeTheGateTwice()
        {
            (_, ScriptedDevice device, Protocol core) = Create();
            Assert.IsTrue(await core.BeginMonitor(BusProtocol.VPW));

            // As the VPW monitor does after a speed change.
            Assert.IsTrue(await Within(core.BeginMonitor(BusProtocol.VPW)));
            await core.EndMonitor();

            device.Script(Hex(OsidReply));
            Response<bool> reply = await Within(core.Request(
                new Message(Hex(OsidRequest)),
                message => Response.Create(ResponseStatus.Success, true),
                CancellationToken.None));
            Assert.AreEqual(ResponseStatus.Success, reply.Status);
        }

        [TestMethod]
        public async Task Monitor_EndingOneThatNeverStartedGivesNothingBack()
        {
            (_, ScriptedDevice device, Protocol core) = Create();

            await core.EndMonitor();
            Assert.IsTrue(await core.BeginMonitor(BusProtocol.VPW));

            // Still held: a second EndMonitor above would have let this through.
            Task<Response<bool>> request = core.Request(
                new Message(Hex(OsidRequest)),
                message => Response.Create(ResponseStatus.Success, true),
                CancellationToken.None);
            await Task.Delay(50);
            Assert.IsFalse(request.IsCompleted);

            device.Script(Hex(OsidReply));
            await core.EndMonitor();
            await Within(request);
        }

        [TestMethod]
        public async Task Listen_HearsEverythingWhileAMonitorRuns_AndNothingOtherwise()
        {
            (_, ScriptedDevice device, Protocol core) = Create();
            device.Script(Hex(Chatter));

            Assert.IsNull(await core.Listen(), "No monitor, nothing heard.");
            Assert.AreEqual(1, device.Unread);

            await core.BeginMonitor(BusProtocol.VPW);
            Message? heard = await core.Listen();
            await core.EndMonitor();

            Assert.AreEqual(Chatter, heard?.GetBytes().ToHex());
        }

        // ======== Recovery detection and the explorer ========

        [TestMethod]
        public async Task BroadcastListen_WaitsForTheGate()
        {
            (_, _, Protocol core) = Create();
            await core.BeginMonitor(BusProtocol.VPW);

            Task<byte?> listen = core.ReadBroadcastState(Mode.ReportProgrammedState);
            await Task.Delay(50);
            Assert.IsFalse(listen.IsCompleted);

            await core.EndMonitor();
            Assert.IsNull(await Within(listen));
        }

        [TestMethod]
        public async Task Raw_ReturnsEverythingHeard_AndNamesWhatTheTableWouldDrop()
        {
            (_, ScriptedDevice device, Protocol core, MockLogger logger) = CreateAll();
            device.Script(Hex(Chatter), Hex(OsidReply), null, Hex(RowFE));

            IReadOnlyList<Message> heard = await core.Raw(new Message(Hex(OsidRequest)));

            CollectionAssert.AreEqual(new[] { Chatter, OsidReply }, heard.Select(m => m.GetBytes().ToHex()).ToArray());
            CollectionAssert.AreEqual(new[] { OsidRequest }, Sent(device));
            Assert.AreEqual(ReplyPlan.Count(1), device.Plans[0], "The plan comes from the table.");
            Assert.IsTrue(logger.DebugMessages.Any(line =>
                line.StartsWith(Protocol.ExchangeCheckLogPrefix, StringComparison.Ordinal) && line.Contains(Chatter)));
            Assert.AreEqual(1, device.Unread, "It stops at the first window with nothing.");
        }

        // ======== Helpers ========

        private static Task<Response<bool>> Configure(Protocol core, Message configure, TimeSpan waitFor)
        {
            return core.Request(
                configure,
                message => message.Length > 3 && message[3] == 0x6C
                    ? Response.Create(ResponseStatus.Success, true)
                    : Response.Create(ResponseStatus.UnexpectedResponse, false),
                CancellationToken.None,
                sends: 1,
                clearInterface: false,
                waitFor: waitFor);
        }

        /// <summary>Wait for a task, failing rather than hanging when the gate is never given back.</summary>
        private static async Task<T> Within<T>(Task<T> task)
        {
            Assert.AreSame(task, await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(5))), "Still waiting after 5 s.");
            return await task;
        }

        private static (Vehicle, ScriptedDevice, Protocol) Create()
        {
            (Vehicle vehicle, ScriptedDevice device, Protocol core, _) = CreateAll();
            return (vehicle, device, core);
        }

        private static (Vehicle, ScriptedDevice, MockLogger) CreateWithLogger()
        {
            (Vehicle vehicle, ScriptedDevice device, _, MockLogger logger) = CreateAll();
            return (vehicle, device, logger);
        }

        private static (Vehicle, ScriptedDevice, Protocol, MockLogger) CreateAll()
        {
            MockLogger logger = new MockLogger();
            ScriptedDevice device = new ScriptedDevice(new MockLogger());
            Protocol core = new Protocol(device, logger);
            return (new Vehicle(core, logger, string.Empty), device, core, logger);
        }

        private static string[] Sent(ScriptedDevice device) => device.Sent.Select(message => message.GetBytes().ToHex()).ToArray();

        private static byte[] Hex(string hex)
            => hex.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(b => byte.Parse(b, NumberStyles.HexNumber, CultureInfo.InvariantCulture))
                .ToArray();
    }
}
