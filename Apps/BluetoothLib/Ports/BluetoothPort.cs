// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using InTheHand.Net;
using InTheHand.Net.Bluetooth;
using InTheHand.Net.Sockets;
using PcmHacking;

namespace PcmHacking
{
    public class BluetoothPort(BluetoothDeviceInfo bluetoothDeviceInfo) : IPort
    {
        private BluetoothClient? _connectedDevice = null;
        private BluetoothDeviceInfo _deviceInfo = bluetoothDeviceInfo;
        private NetworkStream? _deviceStream = null;
        private ConcurrentQueue<byte> _incomingQueue = new();
        private CancellationTokenSource _cancellationTokenSource = new();
        private Task? _ReceiverTask = null;
        private int _packetTimeout = 3000;
        // 2s was not enough for a real adapter to finish pairing/connecting.
        private int _connectionFailTimeout = 6000;
        private bool _localDebug = false;

        public async Task DiscardBuffers()
        {
            _incomingQueue = new ConcurrentQueue<byte>();
            if(_localDebug) Debug.WriteLine($"Flushed BT Buffers={_incomingQueue.Count}");
        }

        public void Dispose()
        {
            _cancellationTokenSource?.Cancel();
            _connectedDevice?.Close();
            _connectedDevice?.Dispose();
        }

        public async Task<int> GetReceiveQueueSize()
        {
            return _incomingQueue.Count;
        }

        public async Task OpenAsync(PortConfiguration configuration)
        {
            if (_connectedDevice != null)
            {
                // Mirrors BluetoothSerialPort.Android.cs's explicit IsConnected recheck: OpenAsync is
                // called twice per real connection (once by the device factory's probe, again by the
                // chosen device's Initialize()), and a socket that died in between must not be mistaken
                // for one that is still usable.
                if (_connectedDevice.Connected)
                {
                    return;
                }

                _connectedDevice.Dispose();
                _connectedDevice = null;
            }

            // Windows RFCOMM is finicky in exactly the way Android's is: several OBD adapters (this
            // bug was diagnosed against a real OBDX Pro VX) don't answer the SDP service search for
            // the SPP UUID with "An invalid argument was supplied", even though the adapter is powered,
            // paired, and reachable - confirmed here by the same adapter connecting fine from a phone.
            // The OBDX Pro GT (an ESP32) stops answering the search altogether once the first serial
            // connection since it powered up has closed, and only a power cycle brings it back (proven
            // from a phone; pairing again does not help). The search then hangs until the limit below,
            // while a direct connect to channel 1 works at once.
            // So, as BluetoothSerialPort.Android.cs does: the normal SDP connect first (works for most
            // adapters), then the well-known SPP channel (1) directly, which skips the search, then the
            // search without authentication or encryption (Android's "insecure socket") - and whichever
            // of them last worked for this adapter goes first.
            BluetoothAddress address = _deviceInfo.DeviceAddress;
            List<(string Label, Func<BluetoothClient, Task> Connect)> methods = new()
            {
                ("secure SDP service search", client => client.ConnectAsync(address, BluetoothService.SerialPort)),
                ("direct channel 1", client => Task.Run(() => client.Connect(new BluetoothEndPoint(address, BluetoothService.SerialPort, 1)))),
                ("insecure SDP service search", client =>
                {
                    client.Authenticate = false;
                    client.Encrypt = false;
                    return client.ConnectAsync(address, BluetoothService.SerialPort);
                }),
            };

            string? previous = BluetoothConnectMemory.Get(address.ToString());
            int index = methods.FindIndex(method => method.Label == previous);
            if (index > 0)
            {
                (string, Func<BluetoothClient, Task>) first = methods[index];
                methods.RemoveAt(index);
                methods.Insert(0, first);
            }

            List<string> failures = new();
            foreach ((string label, Func<BluetoothClient, Task> connect) in methods)
            {
                if (await TryConnectAsync(connect, label, failures))
                {
                    _connectedVia = label;
                    BeginReceiving();
                    return;
                }
            }

            throw new IOException(
                $"Connecting to Bluetooth device {_deviceInfo.DeviceName} ({_deviceInfo.DeviceAddress}) failed. Tried {string.Join("; ", failures)}.");
        }

        // How this port connected, until the adapter's first reply has it remembered. A method counts
        // as working once the adapter answers over it, not when the socket opens: channel 1 on an
        // adapter whose serial port is elsewhere opens onto another service, and remembering that would
        // skip the search that finds the right one on every later connect.
        private string? _connectedVia;

        /// <summary>
        /// Attempts one connection strategy with its own fresh <see cref="BluetoothClient"/> (a client
        /// left behind by a failed attempt cannot be reused). Returns true and sets
        /// <see cref="_connectedDevice"/> on success; on failure, closes the client, records a
        /// description in <paramref name="failures"/>, and returns false.
        /// </summary>
        private async Task<bool> TryConnectAsync(Func<BluetoothClient, Task> connect, string label, List<string> failures)
        {
            BluetoothClient client = new();
            Task? connectTask = null;
            Stopwatch watch = Stopwatch.StartNew();
            try
            {
                Debug.WriteLine($"Attempting to connect to Bluetooth device {_deviceInfo.DeviceName} at address {_deviceInfo.DeviceAddress} via {label}...");
                connectTask = connect(client);
                if (!await connectTask.AwaitWithTimeout(TimeSpan.FromMilliseconds(_connectionFailTimeout)))
                {
                    // AwaitWithTimeout does not cancel connectTask; it is still running in the
                    // background, with nothing to show for it yet, which is distinct from the
                    // socket connect actually failing (below) and was previously indistinguishable.
                    throw new TimeoutException(
                        $"no response within {_connectionFailTimeout} ms. It may be out of range, powered off, or already connected to another host.");
                }

                if (!client.Connected)
                {
                    throw new IOException("did not report a connected socket after connecting.");
                }

                Debug.WriteLine($"Connected to Bluetooth device {_deviceInfo.DeviceName} via {label} in {watch.ElapsedMilliseconds} ms.");
                _connectedDevice = client;
                return true;
            }
            catch (Exception ex)
            {
                // Previously this reason only reached Debug.WriteLine, and the caller only ever saw a
                // generic "Connection attempt failed!" with no indication of why - undiagnosable outside
                // a debugger. Surface the real reason (e.g. the SocketException Windows actually threw)
                // in the message every caller already shows.
                Debug.WriteLine($"Error connecting to Bluetooth device {_deviceInfo.DeviceName} via {label} after {watch.ElapsedMilliseconds} ms: {ex}");
                failures.Add($"{label}: {ex.GetType().Name}: {ex.Message}");

                // Closing the client gives up an attempt that timed out and is still running, so it
                // cannot connect later behind the next attempt, which an adapter that takes one serial
                // link at a time would then refuse. Its eventual exception is observed, so it does not
                // surface as an unobserved task exception.
                connectTask?.ContinueWith(
                    task => _ = task.Exception,
                    CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
                try { client.Dispose(); } catch { /* ignore */ }
                return false;
            }
        }

        private void BeginReceiving()
        {
            _deviceStream = _connectedDevice!.GetStream();
            _incomingQueue = new ConcurrentQueue<byte>();
            _ReceiverTask = new Task(ReceiverTask, _cancellationTokenSource.Token);
            _ReceiverTask.Start();
        }

        // Inter-byte idle (ms) tolerated once a reply has started. Bluetooth RFCOMM delivers a reply in
        // bursts with small gaps, so returning the instant the queue is momentarily empty truncates it
        // (e.g. "OBDX..." arrives as "OBD" then "X...", the exact symptom diagnosed against a real
        // OBDX Pro VX). Wait for the sender to actually pause before concluding the reply is complete;
        // _packetTimeout above still bounds the wait for the first byte. Mirrors the same fix already
        // applied to BluetoothSerialPort.Android.cs.
        private const int InterByteIdleMs = 100;

        public async Task<int> Receive(byte[] buffer, int offset, int count)
        {
            DateTime startTime = DateTime.Now;
            while (await GetReceiveQueueSize() == 0)
            {
                // Must yield, not block. Thread.Sleep here holds a thread-pool thread, and the receiver
                // task below needs one to resume from its awaited ReadAsync - on Android, where the
                // pool is small and grows slowly, that starves the reader and every block times out.
                await Task.Delay(10);
                if ((DateTime.Now - startTime).TotalMilliseconds > _packetTimeout)
                {
                    throw new TimeoutException();
                }
            }

            int bytesServed = 0;
            DateTime lastByteAt = DateTime.Now;
            while (bytesServed < count)
            {
                if (_incomingQueue.TryDequeue(out byte dequeuedByte))
                {
                    buffer[offset + bytesServed] = dequeuedByte;
                    bytesServed++;
                    lastByteAt = DateTime.Now;
                    continue;
                }

                if (bytesServed == 0 || (DateTime.Now - lastByteAt).TotalMilliseconds >= InterByteIdleMs)
                {
                    break;
                }

                await Task.Delay(1);
            }

            if (_localDebug) Debug.WriteLine($"Read: New bytes={buffer.ToHex(count)};Len={count}@Offset={offset}");
            return bytesServed;
        }

        public async Task Send(byte[] buffer)
        {
            if (_localDebug) Debug.WriteLine($"Sending bytes={buffer.ToHex()}");
            if(_deviceStream == null) {
                throw new IOException("Bluetooth device stream is null.");
            }
            await _deviceStream.WriteAsync(buffer);
            await _deviceStream.FlushAsync().AwaitWithTimeout(TimeSpan.FromMilliseconds(_packetTimeout));
        }

        public void SetTimeout(int milliseconds)
        {
            // NetorkStream nor MemoryStream natively support timeouts.
            // I neeeded to emulate a read timeout seen above.
            _packetTimeout = milliseconds + 1000;
        }

        public override string ToString()
        {
            // How the device is reached, as "COM5" is for a serial port: "OBDX Pro GT on Bluetooth".
            // The adapter's Bluetooth name is usually the device's own name, so it would say it twice.
            return "Bluetooth";
        }

        private async void ReceiverTask()
        {
            // A single read failure used to cancel the port's token source, which ended this loop for
            // good: the port stayed open but received nothing ever again, so every later operation
            // timed out with nothing in the log to explain it. Dispose shares that token source, so
            // the port could not recover either. One failed read is usually transient - only a run of
            // them means the link is really gone.
            const int maxConsecutiveErrors = 10;
            int consecutiveErrors = 0;

            while (!_cancellationTokenSource.IsCancellationRequested && _deviceStream != null)
            {
                if (_deviceStream.CanRead)
                {
                    byte[] incomingData = new byte[10000];
                    int bytesRead = 0;
                    try
                    {
                        bytesRead = await _deviceStream.ReadAsync(incomingData); // Read all available bytes.
                        consecutiveErrors = 0;
                    }
                    catch (Exception ex)
                    {
                        // Logged unconditionally: gated behind _localDebug, a dying port left no trace.
                        consecutiveErrors++;
                        Debug.WriteLine($"Error reading from Bluetooth device {_deviceInfo.DeviceName} ({consecutiveErrors}/{maxConsecutiveErrors}): {ex.Message}");

                        if (consecutiveErrors >= maxConsecutiveErrors)
                        {
                            Debug.WriteLine($"Giving up on Bluetooth device {_deviceInfo.DeviceName} after {consecutiveErrors} consecutive read failures.");
                            _cancellationTokenSource.Cancel();
                            return;
                        }

                        await Task.Delay(50);
                        continue;
                    }
                    if (bytesRead > 0 && _connectedVia != null)
                    {
                        BluetoothConnectMemory.Set(_deviceInfo.DeviceAddress.ToString(), _connectedVia);
                        _connectedVia = null;
                    }

                    for (int i = 0; i < bytesRead; i++)
                    {
                        _incomingQueue.Enqueue(incomingData[i]);
                    }
                    if (_localDebug) Debug.WriteLine($"Incoming bytes: {incomingData.ToHex(bytesRead)} ReadLen={bytesRead};BufLen={_incomingQueue.Count}");
                }

                // Yield rather than block: this runs on a thread-pool thread, and on Android the pool
                // is small and grows slowly, so holding one here starves the rest of the transfer.
                await Task.Delay(1);
            }
        }

        public Task ChangeBaudRate(int baudRate)
        {
            return Task.CompletedTask;
        }
    }
}
