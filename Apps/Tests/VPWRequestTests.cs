// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PcmHacking;

namespace Tests
{
    /// <summary>
    /// The VPW loops moved onto <see cref="Protocol.Request{T}"/> and
    /// <see cref="Protocol.RequestAll{T}"/> in step 5 of Docs/comms-layer-design.md: unlock, kernel
    /// block reads, the kernel probe, the broadcasts every module answers, trouble codes, supported
    /// PIDs, the block-sequence properties, the CRC poll, the brute forcer's seed and key, and the
    /// one-value polls (with the CAN logger's, the one CAN test here), run through a real
    /// <see cref="Vehicle"/> against scripted traffic. Their retry policy stays where it was; the
    /// exchange check decides which message is the reply.
    /// </summary>
    [TestClass]
    public class VPWRequestTests
    {
        private const int KeyAlgorithmId = 40;

        // Builds and parses as the vehicle's own does: the PCM at 10, the tool at F0.
        private static readonly PcmHacking.VPW Vpw = new PcmHacking.VPW();

        // ======== Unlock ========

        [TestMethod]
        public async Task Unlock_SeedThenKey()
        {
            (Vehicle vehicle, ScriptedDevice device, MockLogger _) = Create();
            device.Script(
                Hex("6C F0 10 67 01 12 34"),
                Hex("6C F0 10 67 02 34"));

            Assert.IsTrue(await vehicle.UnlockEcu(KeyAlgorithmId, CancellationToken.None));

            ushort key = KeyAlgorithm.GetKey(KeyAlgorithmId, 0x1234);
            CollectionAssert.AreEqual(
                new[] { "6C 10 F0 27 01", $"6C 10 F0 27 02 {key >> 8:X2} {key & 0xFF:X2}" },
                SecurityRequests(device));
        }

        [TestMethod]
        public async Task Unlock_ChatterAndOtherModules_AreDropped()
        {
            (Vehicle vehicle, ScriptedDevice device, MockLogger _) = Create();
            device.Script(
                Hex("6C F0 10 7C 0A 00 C0 76 7E"),    // a reply for something else
                Hex("6C F0 40 67 01 55 55"),          // another module's seed
                Hex("6C F0 10 67 01 12 34"),
                Hex("6C F0 10 7C 08 00 00 00 08"),
                Hex("6C F0 10 67 02 34"));

            Assert.IsTrue(await vehicle.UnlockEcu(KeyAlgorithmId, CancellationToken.None));
            Assert.AreEqual(2, SecurityRequests(device).Length);
            Assert.AreEqual(0, device.Unread);
        }

        [TestMethod]
        public async Task Unlock_AlreadyUnlocked()
        {
            (Vehicle vehicle, ScriptedDevice device, MockLogger logger) = Create();
            device.Script(Hex("6C F0 10 67 01 37"));

            Assert.IsTrue(await vehicle.UnlockEcu(KeyAlgorithmId, CancellationToken.None));
            CollectionAssert.AreEqual(new[] { "6C 10 F0 27 01" }, SecurityRequests(device));
            Assert.IsTrue(logger.UserMessages.Contains("PCM is already unlocked."));
        }

        [TestMethod]
        public async Task Unlock_InvalidKey_StopsAtOnce()
        {
            (Vehicle vehicle, ScriptedDevice device, MockLogger logger) = Create();
            device.Script(
                Hex("6C F0 10 67 01 12 34"),
                Hex("6C F0 10 67 02 35"));

            Assert.IsFalse(await vehicle.UnlockEcu(KeyAlgorithmId, CancellationToken.None));
            Assert.AreEqual(2, SecurityRequests(device).Length);
            Assert.IsTrue(logger.UserMessages.Contains("The PCM didn't accept the unlock key value"));
        }

        [TestMethod]
        public async Task Unlock_MangledKeyReply_StartsOverWithAFreshSeed()
        {
            (Vehicle vehicle, ScriptedDevice device, MockLogger logger) = Create();
            device.Script(
                Hex("6C F0 10 67 01 12 34"),
                Hex("6C F0 10 67 02"),                // cut short, as over Bluetooth
                null, null, null, null,
                Hex("6C F0 10 67 01 12 34"),
                Hex("6C F0 10 67 02 34"));

            Assert.IsTrue(await vehicle.UnlockEcu(KeyAlgorithmId, CancellationToken.None));
            Assert.AreEqual(4, SecurityRequests(device).Length);
            Assert.IsTrue(logger.UserMessages.Contains("Unlock reply was missing or incomplete; retrying with a fresh seed."));
        }

        [TestMethod]
        public async Task Unlock_SeedRequestResentAfterSilence()
        {
            (Vehicle vehicle, ScriptedDevice device, MockLogger _) = Create();
            device.Script(
                null, null, null, null, null,
                Hex("6C F0 10 67 01 12 34"),
                Hex("6C F0 10 67 02 34"));

            Assert.IsTrue(await vehicle.UnlockEcu(KeyAlgorithmId, CancellationToken.None));
            string[] requests = SecurityRequests(device);
            CollectionAssert.AreEqual(new[] { "6C 10 F0 27 01", "6C 10 F0 27 01" }, requests.Take(2).ToArray());
            Assert.AreEqual(3, requests.Length);
        }

        // ======== Kernel block reads ========

        [TestMethod]
        public async Task ReadMemory_ReadsPastABlockForAnotherAddress()
        {
            (Vehicle vehicle, ScriptedDevice device, MockLogger logger) = Create();
            device.Script(
                Block(0x000FFC, 0x11, 0x22, 0x33, 0x44),   // late, from an earlier try
                Block(0x001000, 0xDE, 0xAD, 0xBE, 0xEF));

            Response<byte[]> result = await vehicle.ReadMemory(
                () => Vpw.CreateReadRequest(0x1000, 4),
                m => Vpw.ParsePayload(m, 4, 0x1000),
                CancellationToken.None);

            Assert.AreEqual(ResponseStatus.Success, result.Status);
            CollectionAssert.AreEqual(new byte[] { 0xDE, 0xAD, 0xBE, 0xEF }, result.Value);
            Assert.AreEqual(1, device.Sent.Count);

            // The table cannot tell blocks apart by address, so it names the one the decoder refused.
            StringAssert.Contains(ShadowLines(logger).Single(), "VPW kernel read: the table takes 6D F0 10 36 01 00 04 00 0F FC");
        }

        [TestMethod]
        public async Task ReadMemory_ChecksumFailure_EndsTheTryAtOnce()
        {
            (Vehicle vehicle, ScriptedDevice device, MockLogger _) = Create();
            byte[] corrupt = Block(0x001000, 0xDE, 0xAD, 0xBE, 0xEF);
            corrupt[12] ^= 0xFF;
            device.Script(corrupt, Block(0x001000, 0xDE, 0xAD, 0xBE, 0xEF));

            Response<byte[]> result = await vehicle.ReadMemory(
                () => Vpw.CreateReadRequest(0x1000, 4),
                m => Vpw.ParsePayload(m, 4, 0x1000),
                CancellationToken.None);

            // Sent once: the kernel reader owns the retry, and gets to it without waiting out the
            // receive windows.
            Assert.AreEqual(ResponseStatus.Error, result.Status);
            Assert.AreEqual(0, result.Value.Length);
            Assert.AreEqual(1, device.Sent.Count);
            Assert.AreEqual(1, device.Unread);
        }

        [TestMethod]
        public async Task ReadMemory_Silence_IsATimeout_SentOnce()
        {
            (Vehicle vehicle, ScriptedDevice device, MockLogger _) = Create();
            device.Script(null, null, null, null, null);

            Response<byte[]> result = await vehicle.ReadMemory(
                () => Vpw.CreateReadRequest(0x1000, 4),
                m => Vpw.ParsePayload(m, 4, 0x1000),
                CancellationToken.None);

            Assert.AreEqual(ResponseStatus.Timeout, result.Status);
            Assert.AreEqual(1, device.Sent.Count);
        }

        // ======== Kernel probe ========

        [TestMethod]
        public async Task KernelVersion_ReadsPastOtherReplies()
        {
            (Vehicle vehicle, ScriptedDevice device, MockLogger _) = Create();
            device.Script(
                Hex("6C F0 10 7C 0A 00 C0 76 7E"),
                Hex("6C F0 10 7D 00 6B 1B 79 26 01"));

            ulong version = await vehicle.GetKernelVersion(CancellationToken.None);

            Assert.AreEqual(0x6B1B792601ul, version);
            Assert.AreEqual(1, device.Sent.Count);
        }

        [TestMethod]
        public async Task KernelVersion_RefusedByTheOperatingSystem_IsNoKernel()
        {
            (Vehicle vehicle, ScriptedDevice device, MockLogger _) = Create();
            device.Script(Hex("6C F0 10 7F 3D 00 11"));

            Assert.AreEqual(0ul, await vehicle.GetKernelVersion(CancellationToken.None));
            Assert.AreEqual(1, device.Sent.Count);
        }

        // ======== Replies from every module ========

        [TestMethod]
        public async Task SuppressChatter_CollectsEveryModulesReply()
        {
            (Vehicle vehicle, ScriptedDevice device, MockLogger logger) = Create();
            device.Script(
                Hex("6C F0 10 68 00"),
                Hex("6C F0 28 68 00"),
                Hex("6C F0 10 7C 0A 00 C0 76 7E"),    // not an answer to this
                Hex("6C F0 40 68 00"),
                null,
                Hex("6C F0 10 67 01 12 34"));

            await vehicle.SuppressChatter();

            // Before step 5 this stopped at the first reply and left the rest for the next exchange.
            Assert.AreEqual(1, device.Unread);
            Assert.IsTrue(logger.DebugMessages.Contains("Modules that answered: 10 28 40"));
            Assert.AreEqual("6C FE F0 28 00", device.Sent[0].GetBytes().ToHex());
        }

        [TestMethod]
        public async Task FourX_EveryModuleAgrees_Switches()
        {
            (Vehicle vehicle, ScriptedDevice device, MockLogger logger) = Create();
            device.AllowFourX();
            device.Script(
                Hex("6C F0 10 E0"),
                Hex("6C F0 28 E0"),
                null,
                null);

            Assert.IsTrue(await vehicle.VehicleSetVPW4x(new OSIDInfo(PcmType.P01), VPWSpeed.FourX));
            Assert.IsTrue(logger.UserMessages.Any(m => m.StartsWith("Module 0x10 ", StringComparison.Ordinal) && m.EndsWith("has agreed to enter high-speed mode.", StringComparison.Ordinal)));
            Assert.IsTrue(logger.UserMessages.Any(m => m.StartsWith("Module 0x28 ", StringComparison.Ordinal)));
            CollectionAssert.Contains(device.Sent.Select(m => m.GetBytes().ToHex()).ToArray(), "6C FE F0 A1");
        }

        [TestMethod]
        [DataRow("6C F0 40 7F A0 12", DisplayName = "7F refusal")]
        [DataRow("6C F0 40 75", DisplayName = "75 refusal")]
        public async Task FourX_OneModuleRefuses_StaysAt1x(string refusal)
        {
            (Vehicle vehicle, ScriptedDevice device, MockLogger logger) = Create();
            device.AllowFourX();
            device.Script(
                Hex("6C F0 10 E0"),
                Hex(refusal),
                null);

            Assert.IsFalse(await vehicle.VehicleSetVPW4x(new OSIDInfo(PcmType.P01), VPWSpeed.FourX));
            Assert.IsTrue(logger.UserMessages.Any(m => m.StartsWith("Module 0x40 ", StringComparison.Ordinal) && m.EndsWith("has refused to enter high-speed mode.", StringComparison.Ordinal)));
            CollectionAssert.DoesNotContain(device.Sent.Select(m => m.GetBytes().ToHex()).ToArray(), "6C FE F0 A1");
        }

        [TestMethod]
        public async Task TroubleCodesByStatus_ReadToTheTerminator()
        {
            (Vehicle vehicle, ScriptedDevice device, MockLogger _) = Create();
            device.Script(
                Hex("6C F0 10 59 03 00 DA"),
                Hex("6C F0 10 68 00"),                // not an answer to this
                Hex("6C F0 10 59 01 71 DA"),
                Hex("6C F0 10 59 00 00 FF"),
                Hex("6C F0 10 67 01 12 34"));

            IReadOnlyList<DiagnosticCode> codes = await vehicle.ReadTroubleCodes(new DiagnosticCodeDefinitions(), CancellationToken.None);

            CollectionAssert.AreEqual(new ushort[] { 0x0300, 0x0171 }, codes.Select(c => c.Raw).ToArray());
            Assert.AreEqual(1, device.Sent.Count);
            Assert.AreEqual(1, device.Unread);
        }

        [TestMethod]
        public async Task TroubleCodesByStatus_Refused_FallsBackToTheGenericServices()
        {
            (Vehicle vehicle, ScriptedDevice device, MockLogger _) = Create();
            device.Script(
                Hex("6C F0 10 7F 19 DA FF 00 11"),
                Hex("48 6B 10 43 03 00 00 00 00 00"), // stored: P0300
                null,
                Hex("6C F0 10 7F 07 11"),             // pending: not supported
                null);                                // permanent: nothing

            IReadOnlyList<DiagnosticCode> codes = await vehicle.ReadTroubleCodes(new DiagnosticCodeDefinitions(), CancellationToken.None);

            Assert.AreEqual(1, codes.Count);
            Assert.AreEqual((ushort)0x0300, codes[0].Raw);
            Assert.AreEqual(DiagnosticCodeKind.Stored, codes[0].Kind);
            Assert.AreEqual(4, device.Sent.Count);
            Assert.AreEqual(0, device.Unread);
        }

        [TestMethod]
        public async Task SupportedPids_ARefusalFromAnotherModule_DoesNotEndIt()
        {
            (Vehicle vehicle, ScriptedDevice device, MockLogger _) = Create();
            device.Script(
                Hex("6C F0 18 7F 01 00 11"),          // the transmission does not do this
                Hex("6C F0 10 68 00"),                // not an answer to this
                Hex("48 6B 10 41 00 80 00 00 00"));   // PID 01, and no further block

            HashSet<uint>? pids = await vehicle.ReadSupportedPids(CancellationToken.None);

            Assert.IsNotNull(pids);
            CollectionAssert.AreEqual(new uint[] { 1 }, pids!.ToArray());
            Assert.AreEqual(1, device.Sent.Count);
        }

        // ======== Properties read as a sequence of blocks ========

        [TestMethod]
        public async Task Vin_ALateBlockIsNotTakenForTheOneAsked()
        {
            (Vehicle vehicle, ScriptedDevice device, MockLogger _) = Create();
            device.Script(
                Hex("6C F0 10 7C 03 34 35 36 37 38 39"),  // late, from an earlier read
                Hex("6C F0 10 7C 01 00 31 47 31 59 59"),
                Hex("6C F0 10 7C 02 32 32 47 35 31 32"),
                Hex("6C F0 10 7C 03 34 35 36 37 38 39"));

            Response<string> vin = await vehicle.QueryVin();

            Assert.AreEqual(ResponseStatus.Success, vin.Status);
            Assert.AreEqual("1G1YY22G512456789", vin.Value);
            Assert.AreEqual(3, device.Sent.Count);
        }

        [TestMethod]
        public async Task Vin_SilenceOnABlock_IsATimeout()
        {
            (Vehicle vehicle, ScriptedDevice device, MockLogger _) = Create();
            device.Script(
                Hex("6C F0 10 7C 01 00 31 47 31 59 59"),
                null);

            Response<string> vin = await vehicle.QueryVin();

            Assert.AreEqual(ResponseStatus.Timeout, vin.Status);
            Assert.AreEqual("Unknown. No response to request for block 2.", vin.Value);
            Assert.AreEqual(2, device.Sent.Count);
        }

        // ======== CRC poll (KernelVerifier) ========

        [TestMethod]
        public async Task CrcPoll_ReadsPastALateReplyForAnotherRange()
        {
            (Vehicle vehicle, ScriptedDevice device, MockLogger logger) = Create();
            (KernelVerifier verifier, byte[] image, uint crc) = CrcVerifier(vehicle, logger);
            device.Script(
                CrcReply(0x000100, 0x100, 0x12345678),    // late, for another range
                CrcReply(0x000000, 0x100, crc));

            Assert.AreEqual(CrcVerificationResult.Verified, await verifier.CompareRanges(image, BlockType.All, CancellationToken.None));

            // Before step 5 the other range's reply ended the poll, and the kernel was asked again.
            Assert.AreEqual(1, CrcPolls(device).Length);
        }

        [TestMethod]
        public async Task CrcPoll_ListensSixWindowsBeforeAskingAgain()
        {
            (Vehicle vehicle, ScriptedDevice device, MockLogger logger) = Create();
            (KernelVerifier verifier, byte[] image, uint crc) = CrcVerifier(vehicle, logger);
            device.Script(null, null, null, null, null, null, CrcReply(0x000000, 0x100, crc));

            Assert.AreEqual(CrcVerificationResult.Verified, await verifier.CompareRanges(image, BlockType.All, CancellationToken.None));

            // No tool presents forced between one poll's windows: between the polls there is at most
            // the one the verifier sends before each poll (Notify, which sends only every 2 s).
            string[] sent = device.Sent.Select(m => m.GetBytes().ToHex()).ToArray();
            int[] polls = CrcPolls(device);
            Assert.AreEqual(2, polls.Length);
            string[] between = sent.Skip(polls[0] + 1).Take(polls[1] - polls[0] - 1).ToArray();
            Assert.IsTrue(between.Length <= 1, string.Join(", ", between));
            Assert.IsTrue(between.All(m => m == "8C FE F0 3F"), string.Join(", ", between));
        }

        [TestMethod]
        public async Task CrcPoll_NoAnswer_StopsAfterSixPolls()
        {
            (Vehicle vehicle, ScriptedDevice device, MockLogger logger) = Create();
            (KernelVerifier verifier, byte[] image, uint _) = CrcVerifier(vehicle, logger);

            Assert.AreEqual(CrcVerificationResult.Timeout, await verifier.CompareRanges(image, BlockType.All, CancellationToken.None));
            Assert.AreEqual(6, CrcPolls(device).Length);
            Assert.IsTrue(logger.UserMessages.Any(m => m.StartsWith("PCM stopped responding during CRC check", StringComparison.Ordinal)));
        }

        // ======== Brute forcer: one seed, one key ========

        [TestMethod]
        public async Task BruteForceSeed_ReadsPastChatterAndOtherModules()
        {
            (Vehicle vehicle, ScriptedDevice device, MockLogger _) = Create();
            device.Script(
                Hex("6C F0 10 7C 0A 00 C0 76 7E"),    // a reply for something else
                Hex("6C F0 40 67 01 55 55"),          // another module's seed
                Hex("6C F0 10 67 01 12 34"));

            BruteForceSeedResult seed = await vehicle.RequestSeedForBruteForce(CancellationToken.None);

            Assert.IsTrue(seed.Success);
            Assert.AreEqual((ushort)0x1234, seed.Seed);
            Assert.AreEqual(1, SecurityRequests(device).Length);
        }

        [TestMethod]
        public async Task BruteForceSeed_DelayActive_IsLocked()
        {
            (Vehicle vehicle, ScriptedDevice device, MockLogger _) = Create();
            device.Script(Hex("6C F0 10 67 01 37"));

            BruteForceSeedResult seed = await vehicle.RequestSeedForBruteForce(CancellationToken.None);

            Assert.IsFalse(seed.Success);
            Assert.IsTrue(seed.DelayActive);
        }

        [TestMethod]
        public async Task BruteForceSeed_Refused_IsAFailure_SentOnce()
        {
            (Vehicle vehicle, ScriptedDevice device, MockLogger _) = Create();
            device.Script(Hex("6C F0 10 7F 27 01 22"));

            BruteForceSeedResult seed = await vehicle.RequestSeedForBruteForce(CancellationToken.None);

            Assert.IsFalse(seed.Success);
            Assert.IsFalse(seed.DelayActive);
            Assert.AreEqual(1, SecurityRequests(device).Length);
        }

        [TestMethod]
        [DataRow("6C F0 10 67 02 34", SecurityUnlockResult.Unlocked)]
        [DataRow("6C F0 10 67 02 35", SecurityUnlockResult.InvalidKey)]
        [DataRow("6C F0 10 67 02 33", SecurityUnlockResult.Denied)]
        [DataRow("6C F0 10 67 02 36", SecurityUnlockResult.TooManyAttempts)]
        [DataRow("6C F0 10 67 02 37", SecurityUnlockResult.TimeDelayActive)]
        [DataRow("6C F0 10 67 02 99", SecurityUnlockResult.Unexpected)]
        [DataRow("6C F0 10 7F 27 02 12 34 22", SecurityUnlockResult.NoResponse)]
        public async Task BruteForceKey_MapsTheStatus(string reply, SecurityUnlockResult expected)
        {
            (Vehicle vehicle, ScriptedDevice device, MockLogger _) = Create();
            device.Script(Hex("6C F0 10 7C 0A 00 C0 76 7E"), Hex(reply));

            Assert.AreEqual(expected, await vehicle.SendKeyForBruteForce(0x1234, CancellationToken.None));
            Assert.AreEqual(1, SecurityRequests(device).Length);
        }

        [TestMethod]
        public async Task BruteForceKey_Silence_IsNoResponse_NeverSentAgain()
        {
            (Vehicle vehicle, ScriptedDevice device, MockLogger _) = Create();
            device.Script(null, null, null, null, Hex("6C F0 10 67 02 34"));

            Assert.AreEqual(SecurityUnlockResult.NoResponse, await vehicle.SendKeyForBruteForce(0x1234, CancellationToken.None));
            Assert.AreEqual(1, SecurityRequests(device).Length);
        }

        // ======== One-value polls: crank relearn PIDs, the CAN logger ========

        [TestMethod]
        public async Task GetPid_ALateReplyForAnotherPidIsNotTakenForTheOneAsked()
        {
            (Vehicle vehicle, ScriptedDevice device, MockLogger _) = Create();
            device.Script(
                Hex("6C F0 10 62 00 05 50"),          // late: coolant, from the poll before
                Hex("6C F0 10 62 00 0C 12 34"));

            Response<int> rpm = await vehicle.GetPid(0x000C);

            Assert.AreEqual(ResponseStatus.Success, rpm.Status);
            Assert.AreEqual(0x1234, rpm.Value);
            Assert.AreEqual(1, device.Sent.Count);
        }

        [TestMethod]
        public async Task GetPid_Silence_IsATimeout_SentOnce()
        {
            (Vehicle vehicle, ScriptedDevice device, MockLogger _) = Create();
            device.Script(null, Hex("6C F0 10 62 00 0C 12 34"));

            Assert.AreEqual(ResponseStatus.Timeout, (await vehicle.GetPid(0x000C)).Status);
            Assert.AreEqual(1, device.Sent.Count);
        }

        [TestMethod]
        public async Task ReadCanParameter_ReadsPastTheEchoAndAnotherPidsReply()
        {
            (Vehicle vehicle, ScriptedDevice device, MockLogger _) = await CreateOnCan();
            device.Script(
                Hex("22 00 0C"),                      // the interface's echo of its own frame
                Hex("62 00 05 50"),                   // late: another PID
                Hex("62 00 0C 12 34"));

            Response<byte[]> rpm = await vehicle.ReadCanParameter(0x000C);

            Assert.AreEqual(ResponseStatus.Success, rpm.Status);
            CollectionAssert.AreEqual(new byte[] { 0x12, 0x34 }, rpm.Value);
            Assert.AreEqual(1, device.Sent.Count);
        }

        [TestMethod]
        [DataRow("7F 22 11", ResponseStatus.Error, DisplayName = "Service not supported")]
        [DataRow("7F 22 31", ResponseStatus.Refused, DisplayName = "This PID refused")]
        public async Task ReadCanParameter_Refusal(string refusal, ResponseStatus expected)
        {
            (Vehicle vehicle, ScriptedDevice device, MockLogger _) = await CreateOnCan();
            device.Script(Hex(refusal));

            Assert.AreEqual(expected, (await vehicle.ReadCanParameter(0x000C)).Status);
            Assert.AreEqual(1, device.Sent.Count);
        }

        // ======== Helpers ========

        private static (Vehicle vehicle, ScriptedDevice device, MockLogger logger) Create()
        {
            MockLogger logger = new MockLogger();
            ScriptedDevice device = new ScriptedDevice(new MockLogger());
            Protocol protocol = new Protocol(device, logger);
            Vehicle vehicle = new Vehicle(protocol, logger, string.Empty);
            return (vehicle, device, logger);
        }

        private static async Task<(Vehicle vehicle, ScriptedDevice device, MockLogger logger)> CreateOnCan()
        {
            MockLogger logger = new MockLogger();
            ScriptedDevice device = new ScriptedDevice(new MockLogger());
            Protocol protocol = new Protocol(device, logger);
            await protocol.SetProtocol(BusProtocol.Can500k);
            Vehicle vehicle = new Vehicle(protocol, logger, string.Empty);
            return (vehicle, device, logger);
        }

        /// <summary>A verifier for one 256-byte range at 0, and the CRC the PCM should report.</summary>
        private static (KernelVerifier verifier, byte[] image, uint crc) CrcVerifier(Vehicle vehicle, MockLogger logger)
        {
            byte[] image = Enumerable.Range(0, 0x100).Select(i => (byte)i).ToArray();
            MemoryRange range = new MemoryRange(0, 0x100, BlockType.OperatingSystem);
            KernelVerifier verifier = new KernelVerifier(image, new[] { range }, vehicle, Vpw, new OSIDInfo(PcmType.P01), 0x100, logger)
            {
                PollingDelayMs = 0,
            };
            return (verifier, image, new Crc().GetCrc(image, 0, 0x100));
        }

        /// <summary>The kernel's answer to a CRC poll.</summary>
        private static byte[] CrcReply(int address, int size, uint crc)
            => new byte[]
            {
                0x6C, 0xF0, 0x10, 0x7D, 0x02,
                (byte)(size >> 16), (byte)(size >> 8), (byte)size,
                (byte)(address >> 16), (byte)(address >> 8), (byte)address,
                (byte)(crc >> 24), (byte)(crc >> 16), (byte)(crc >> 8), (byte)crc,
            };

        /// <summary>Where in what was sent the CRC polls are.</summary>
        private static int[] CrcPolls(ScriptedDevice device)
            => device.Sent
                .Select((message, index) => (message, index))
                .Where(sent => sent.message.Length > 4 && sent.message[3] == 0x3D && sent.message[4] == 0x02)
                .Select(sent => sent.index)
                .ToArray();

        /// <summary>The seed and key requests sent, leaving out tool presents.</summary>
        private static string[] SecurityRequests(ScriptedDevice device)
            => device.Sent.Where(m => m.Length > 3 && m[3] == Mode.Seed).Select(m => m.GetBytes().ToHex()).ToArray();

        /// <summary>A kernel's reply to a block read, with its checksum.</summary>
        private static byte[] Block(int address, params byte[] data)
        {
            byte[] block = new byte[12 + data.Length];
            byte[] header = { 0x6D, 0xF0, 0x10, 0x36, 0x01, (byte)(data.Length >> 8), (byte)data.Length, (byte)(address >> 16), (byte)(address >> 8), (byte)address };
            Buffer.BlockCopy(header, 0, block, 0, header.Length);
            Buffer.BlockCopy(data, 0, block, 10, data.Length);
            ushort sum = VPWUtilities.CalcBlockChecksum(block);
            block[block.Length - 2] = (byte)(sum >> 8);
            block[block.Length - 1] = (byte)sum;
            return block;
        }

        private static string[] ShadowLines(MockLogger logger)
            => logger.DebugMessages.Where(line => line.StartsWith(Protocol.ExchangeCheckLogPrefix, StringComparison.Ordinal)).ToArray();

        private static byte[] Hex(string hex)
            => hex.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(b => Convert.ToByte(b, 16)).ToArray();
    }
}
