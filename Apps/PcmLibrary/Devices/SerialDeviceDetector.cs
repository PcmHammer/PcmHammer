// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Text;
using System.Threading.Tasks;

namespace PcmHacking
{
    /// <summary>
    /// Works out which interface is on an already-open port, and builds a device of a named type.
    /// Takes an <see cref="IPort"/> the caller created, because StandardPort is per-platform but the
    /// probe sequence is not.
    /// </summary>
    public static class SerialDeviceDetector
    {
        /// <summary>The baud rate a probe starts at, before stepping up to 115200.</summary>
        public const int InitialBaudRate = 57600;

        /// <summary>The configuration a caller should open the port with before probing.</summary>
        public static SerialPortConfiguration ProbeConfiguration => new SerialPortConfiguration
        {
            BaudRate = InitialBaudRate,
            Timeout = 1500,
        };

        /// <summary>
        /// Build a device of a specific type on an open port. The only way to select an interface that
        /// does not answer the probes. Null if the type is not a known one.
        /// </summary>
        public static Device? CreateKnownDevice(IPort port, string? deviceType, ILogger logger)
        {
            switch (deviceType)
            {
                case OBDXProDevice.DeviceType:
                    return new OBDXProDevice(port, logger);

                case AvtDevice.DeviceType:
                case AvtDevice.DeviceType838: // same driver; the picker split is display-only (model is auto-detected)
                    return new AvtDevice(port, logger);

                case SlcanDevice.DeviceType:
                case "SLCAN (CAN only)": // legacy saved value before the type was renamed to "SLCAN"
                    return new SlcanDevice(port, logger);

                case UsbCanAnalyzerDevice.DeviceType:
                    return new UsbCanAnalyzerDevice(port, logger);

                case MockDevice.DeviceType:
                    return new MockDevice(port, logger);

                case ElmDevice.DeviceType:
                    return new ElmDevice(port, logger);

                default:
                    return null;
            }
        }

        /// <summary>
        /// The longest the probes of one port may take. When nothing on the port answers, the probes
        /// take about 16 s: the AVT reset, every text probe, then the USB-CAN loopback.
        /// </summary>
        public static readonly TimeSpan DetectTimeLimit = TimeSpan.FromSeconds(30);

        /// <summary>
        /// Identify the device on an open port by probing it; null if nothing was identified. The
        /// caller MUST dispose the port on a null result, or the next attempt on it fails with
        /// UnauthorizedAccessException. portName only serves to recognise the mock port.
        /// </summary>
        public static Task<Device?> Detect(IPort port, string? portName, ILogger logger)
        {
            return Detect(port, portName, logger, DetectTimeLimit);
        }

        /// <summary>
        /// As <see cref="Detect(IPort, string, ILogger)"/>, giving up on the port after
        /// <paramref name="timeLimit"/>.
        /// </summary>
        /// <remarks>
        /// A call into the serial driver can fail to return. On 2026-12-29, detection on a USB serial
        /// port whose device answered none of the probes took 100 s to get through the text probes,
        /// then never finished, and the process could not be stopped until the driver let it go. The
        /// probes call the port synchronously and sleep between steps, so they run off the caller's
        /// thread: a call that never returns holds only that thread. Once the limit passes the probe
        /// is abandoned and the caller disposes the port, as for a port with nothing on it.
        /// </remarks>
        public static async Task<Device?> Detect(IPort port, string? portName, ILogger logger, TimeSpan timeLimit)
        {
            Task<Device?> probe = Task.Run(() => DetectOnPort(port, portName, logger));
            if (await Task.WhenAny(probe, Task.Delay(timeLimit)) == probe)
            {
                return await probe;
            }

            logger.AddUserMessage(
                $"The device on {portName} did not finish answering the detection probes within " +
                $"{timeLimit.TotalSeconds:0} seconds. It may be unpowered or stuck: unplug it, plug it back in, " +
                "and try again.");

            // A device the abandoned probe builds later shares the port the caller disposes, and an
            // exception it throws once the port is gone must not go unobserved.
            _ = probe.ContinueWith(
                abandoned =>
                {
                    if (abandoned.Status == TaskStatus.RanToCompletion)
                    {
                        abandoned.Result?.Dispose();
                    }
                    else
                    {
                        _ = abandoned.Exception;
                    }
                },
                TaskScheduler.Default);
            return null;
        }

        private static async Task<Device?> DetectOnPort(IPort port, string? portName, ILogger logger)
        {
            if (string.Equals(MockPort.PortName, portName))
            {
                return new MockDevice(port, logger);
            }

            logger.AddDebugMessage("Detect: probing for an AVT.");
            AvtDevice avt = new AvtDevice(port, logger);
            if ((await avt.ResetDevice()).Status == ResponseStatus.Success)
            {
                return avt;
            }

            logger.AddDebugMessage("Detect: not an AVT; switching to 115200 baud for the text probes.");

            await port.ChangeBaudRate(115200);
            await port.Send(Encoding.ASCII.GetBytes("\r")); // Send this to make sure we have readiness.
            System.Threading.Thread.Sleep(200);

            // An OBDX Pro left in DVI (binary) mode answers every text command with a DVI error
            // frame instead of a reply, so return it to the ELM API blind: 31 02 06 00 = set API
            // protocol to ELM, C6 = checksum. Sent before the AT setup below so that setup reaches
            // the device; other devices see it as junk and ignore it.
            await port.Send(new byte[] { 0x31, 0x02, 0x06, 0x00, 0xC6 });
            System.Threading.Thread.Sleep(200);
            await port.DiscardBuffers();

            await port.Send(Encoding.ASCII.GetBytes("AT E0\r")); // Disable echo for these tests.
            System.Threading.Thread.Sleep(200);
            await port.DiscardBuffers();

            // Silence a CAN-only adapter (e.g. SLCAN) that may have been left with its channel open and
            // is streaming bus frames on this port: "C" closes the SLCAN channel. Without this the
            // streamed frames are read as a bogus reply to the identify probes below and the adapter is
            // misdetected as an ELM / ScanTool / AllPro. The command is harmless to the other devices.
            await port.Send(Encoding.ASCII.GetBytes("C\r"));
            System.Threading.Thread.Sleep(200);
            await port.DiscardBuffers();

            // Ask for the identity first. The ELM probes below accept any non-empty reply that does
            // not start with "?", so they must not get a chance to claim an OBDX Pro.
            string result = await TestIdString(port, logger, "AT@1\r"); // Identifies an OBDX Pro.
            if (result.StartsWith("OBDX"))
            {
                return new OBDXProDevice(port, logger);
            }

            // A CAN-only SLCAN adapter ignores the AT/ELM probes completely, so it can only be found
            // by its own version command. The ELM family answers "V" with "?", which keeps them out
            // of this branch, and the OBDX Pro has already been claimed above.
            result = await TestIdString(port, logger, "V\r");
            if (result.Length > 0 && !result.StartsWith("?"))
            {
                return new SlcanDevice(port, logger);
            }

            result = await TestIdString(port, logger, "STDI\r"); // Only a scantool device will reply correctly.
            if (result.Length > 0 && !result.StartsWith("?"))
            {
                return new ElmDevice(port, logger);
            }

            result = await TestIdString(port, logger, "AT #1\r"); // Unique to AllPros.
            if (result.Length > 0 && !result.StartsWith("?"))
            {
                return new ElmDevice(port, logger);
            }

            result = await TestIdString(port, logger, "AT@1\r"); // Not a unique command, but a specific reply.
            if (result.StartsWith("OBDX"))
            {
                return new OBDXProDevice(port, logger);
            }

            result = await TestIdString(port, logger, "AT I"); // Didn't detect any specific known device; generic ELM.
            if (result.Length > 0 && !result.StartsWith("?"))
            {
                return new ElmDevice(port, logger);
            }

            // Last, because this one answers no text command at all and has to be probed with a
            // binary exchange at 2 Mbaud. Leaving it until the ASCII probes have all failed keeps it
            // away from devices that would be confused by that, at the cost of being slowest to find.
            if (await UsbCanAnalyzerDevice.Probe(port, logger))
            {
                return new UsbCanAnalyzerDevice(port, logger);
            }

            return null;
        }

        private static async Task<string> TestIdString(IPort port, ILogger logger, string idString)
        {
            await port.DiscardBuffers();
            System.Threading.Thread.Sleep(500);
            await port.Send(Encoding.ASCII.GetBytes(idString));

            // A serial read returns as soon as ANY byte has arrived, so one read can return the
            // first part of a reply ("OB" of "OBDX MX+") and the match below then fails. Keep
            // reading until the adapter's prompt arrives, or the line goes quiet after some data,
            // or a second and a half has passed. A device that does not recognise the command may
            // not answer at all (a CAN-only adapter, for example): that is an empty reply, so
            // auto-detect moves on to the next probe instead of aborting. A timed-out read comes
            // back as 0 bytes from StandardPort, and as a TimeoutException from some other ports.
            byte[] buffer = new byte[256];
            byte[] chunk = new byte[64];
            int bytesRead = 0;
            System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
            long lastData = 0;
            while (clock.ElapsedMilliseconds < 1500 && bytesRead < buffer.Length)
            {
                int n;
                try
                {
                    n = await port.Receive(chunk, 0, chunk.Length);
                }
                catch (TimeoutException)
                {
                    n = 0;
                }

                if (n > 0)
                {
                    n = Math.Min(n, buffer.Length - bytesRead);
                    Array.Copy(chunk, 0, buffer, bytesRead, n);
                    bytesRead += n;
                    lastData = clock.ElapsedMilliseconds;
                    if (Array.IndexOf(buffer, (byte)'>', 0, bytesRead) >= 0)
                    {
                        break;
                    }
                }
                else if (bytesRead > 0 && clock.ElapsedMilliseconds - lastData > 150)
                {
                    break;
                }
                else
                {
                    await Task.Delay(10);
                }
            }

            if (bytesRead == 0)
            {
                logger.AddDebugMessage($"Detect: sent \"{idString.Trim()}\", no answer.");
                return string.Empty;
            }

            string result = Encoding.ASCII.GetString(buffer, 0, bytesRead);

            // Keep only printable characters. A real ELM / ScanTool / AllPro answers an identify
            // command with a printable string; a CAN-only adapter (e.g. SLCAN) answers an unknown
            // command with a control byte (BELL 0x07), which must not be mistaken for a valid reply.
            StringBuilder printable = new StringBuilder(result.Length);
            foreach (char c in result)
            {
                if (c >= ' ' && c <= '~')
                {
                    printable.Append(c);
                }
            }

            string answer = printable.ToString().Trim();

            // An adapter with echo on (an OBDX Pro does not always honour "AT E0") repeats the command in
            // front of its reply: "AT@1" comes back as "AT@1OBDX Pro VT>", and "V" as "V?>". Drop the
            // echoed command, or the replies below are misread (the second looks like an SLCAN version).
            string echoed = idString.Trim();
            if (echoed.Length > 0 && answer.StartsWith(echoed, StringComparison.Ordinal))
            {
                answer = answer.Substring(echoed.Length).Trim();
            }
            logger.AddDebugMessage($"Detect: sent \"{idString.Trim()}\", got {bytesRead} bytes: \"{answer}\".");
            return answer;
        }
    }
}
