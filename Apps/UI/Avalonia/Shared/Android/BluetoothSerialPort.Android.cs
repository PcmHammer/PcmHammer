// SPDX-License-Identifier: GPL-3.0-only
// Android Bluetooth RFCOMM/SPP transport. The usual way a phone reaches an OBD adapter: connect to a
// paired device's Serial Port Profile and present it to the shared SerialDeviceDetector as an IPort,
// exactly like a wired serial port. (System.IO.Ports can only reach a USB-OTG tty, often root-only, so
// Bluetooth is the practical mobile path.)
#if ANDROID
using System.Collections.Concurrent;
using System.Diagnostics;
using Android.Bluetooth;
using Java.Util;

namespace PcmHacking;

public class BluetoothSerialPort : IPort
{
    // Standard Serial Port Profile (SPP) UUID.
    private static readonly UUID SppUuid = UUID.FromString("00001101-0000-1000-8000-00805F9B34FB")!;

    private readonly string address;
    private BluetoothSocket? socket;
    private System.IO.Stream? input;
    private System.IO.Stream? output;
    private readonly ConcurrentQueue<byte> incoming = new();
    private CancellationTokenSource cts = new();
    private int timeoutMs = 1000;

    public BluetoothSerialPort(string address)
    {
        this.address = address;
    }

    // How the device is reached, as "COM5" is for a serial port: "OBDX Pro GT on Bluetooth", not on its MAC.
    public override string ToString() => "Bluetooth";

    // BluetoothAdapter.DefaultAdapter is obsolete from API 31; BluetoothManager.Adapter is its replacement.
    private static BluetoothAdapter? GetAdapter() =>
        (Android.App.Application.Context.GetSystemService(Android.Content.Context.BluetoothService) as BluetoothManager)?.Adapter;

    /// <summary>Whether BLUETOOTH_CONNECT is granted - required on API 31+ just to read BondedDevices,
    /// let alone connect to one. Below API 31, listing bonded devices needs no runtime permission.
    /// GetPairedDevices finds nothing when it is missing, which otherwise looks identical to "nothing
    /// is paired" in the device picker.</summary>
    public static bool HasBluetoothPermission =>
        !OperatingSystem.IsAndroidVersionAtLeast(31)
        || Android.App.Application.Context.CheckSelfPermission(Android.Manifest.Permission.BluetoothConnect) == Android.Content.PM.Permission.Granted;

    /// <summary>Shows Android's own Bluetooth permission prompt and returns whether it was granted.
    /// MainActivity sets this: only an Activity can ask.</summary>
    public static Func<Task<bool>>? RequestPermission { get; set; }

    /// <summary>Asks Android for the Bluetooth permission if it is missing, so the device picker can list
    /// the paired adapters. True when the permission is granted.</summary>
    public static async Task<bool> EnsurePermissionAsync()
    {
        if (HasBluetoothPermission)
        {
            return true;
        }

        return RequestPermission != null && await RequestPermission();
    }

    /// <summary>The paired (bonded) Bluetooth devices, for the mobile device picker.</summary>
    public static IReadOnlyList<(string Name, string Address)> GetPairedDevices()
    {
        BluetoothAdapter? adapter = GetAdapter();
        if (adapter?.BondedDevices == null)
        {
            return Array.Empty<(string, string)>();
        }

        List<(string, string)> devices = new();
        foreach (BluetoothDevice device in adapter.BondedDevices)
        {
            string addr = device.Address ?? string.Empty;
            if (addr.Length > 0)
            {
                devices.Add((device.Name ?? addr, addr));
            }
        }

        return devices;
    }

    async Task IPort.OpenAsync(PortConfiguration configuration)
    {
        SerialPortConfiguration config = (SerialPortConfiguration)configuration;
        this.timeoutMs = config.Timeout > 0 ? config.Timeout : 1000;

        // OpenAsync is called more than once per connection: first by the detector with the probe
        // configuration, then again by the chosen device's Initialize() with its real serial settings.
        // A wired serial port just reconfigures in place, but a Bluetooth adapter accepts only ONE
        // RFCOMM link at a time - opening a second socket while the first is still live is refused with
        // "read failed ... read ret: -1". Baud rate and the other serial settings are meaningless over
        // RFCOMM, so when the socket is already connected we keep it and only refresh the timeout.
        if (this.socket != null && this.socket.IsConnected)
        {
            return;
        }

        BluetoothAdapter adapter = GetAdapter()
            ?? throw new InvalidOperationException("No Bluetooth adapter on this device.");

        // A scan in progress slows a connect down, so stop one if there is one. This app never scans,
        // and on API 31+ this needs BLUETOOTH_SCAN, so a refusal must not stop the connect.
        try
        {
            adapter.CancelDiscovery();
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"BluetoothSerialPort: CancelDiscovery failed: {exception.Message}");
        }

        BluetoothDevice device = adapter.GetRemoteDevice(this.address)
            ?? throw new InvalidOperationException($"Bluetooth device {this.address} not found.");

        // Connect blocks, so do it off the UI thread.
        this.socket = await Task.Run(() => ConnectWithFallback(device));

        this.input = this.socket.InputStream;
        this.output = this.socket.OutputStream;
        this.cts = new CancellationTokenSource();
        _ = Task.Run(() => this.Receiver(this.cts.Token, config.DataReceived));
    }

    // How long one connect attempt may take before the next is tried. Android's connect() has no
    // timeout of its own and waits about 30 s when the adapter does not answer. A paired adapter that
    // is answering connects in one to three seconds, including the radio page.
    private static readonly TimeSpan AttemptLimit = TimeSpan.FromSeconds(10);

    // The method that last worked for each adapter is tried first next time, and kept in the app's
    // preferences so a restart does not wait out a method that is known to hang. It counts as working
    // once the adapter has sent something back, not when the socket opens: channel 1 on an adapter
    // whose serial port is elsewhere opens onto another service, and remembering that would skip the
    // lookup that finds the right one on every later connect. A failed connect does not forget it:
    // the other methods are still tried after it, and whichever answers replaces it.
    private const string PreferencesName = "BluetoothSerialPort";

    private static Android.Content.ISharedPreferences? Preferences() =>
        Android.App.Application.Context.GetSharedPreferences(PreferencesName, Android.Content.FileCreationMode.Private);

    private static string? GetLastWorked(string address)
    {
        try
        {
            return Preferences()?.GetString(address.ToUpperInvariant(), null);
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"BluetoothSerialPort: could not read the remembered method: {exception.Message}");
            return null;
        }
    }

    private static void SetLastWorked(string address, string label)
    {
        try
        {
            Preferences()?.Edit()?.PutString(address.ToUpperInvariant(), label)?.Apply();
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"BluetoothSerialPort: could not remember the method: {exception.Message}");
        }
    }

    // How this port connected, until the adapter's first reply has it remembered.
    private string? connectedVia;

    // Android RFCOMM is finicky, so there are three ways to connect, tried in turn:
    //  - "secure SPP" looks up the adapter's Serial Port service (an SDP query) to find its channel. It
    //    works on most adapters.
    //  - "reflection channel 1" skips that lookup and connects straight to channel 1, where almost every
    //    OBD adapter has its serial port. It is still authenticated and encrypted with the pairing key.
    //  - "insecure SPP" does the same lookup without encryption, for adapters that refuse a secure socket.
    // The OBDX Pro GT (an ESP32) stops answering the lookup once the first serial connection since it
    // powered up has closed, however that connection was made. Pairing it again does not bring the
    // lookup back; only a power cycle does. From then on both SPP attempts hang until Android gives up,
    // about 30 s each, while channel 1 connects at once. Hence the limit on each attempt, channel 1
    // before insecure SPP, and whichever method worked last going first.
    private BluetoothSocket ConnectWithFallback(BluetoothDevice device)
    {
        List<(string Label, Func<BluetoothSocket?> Create)> methods = new()
        {
            ("secure SPP", () => device.CreateRfcommSocketToServiceRecord(SppUuid)),
            ("reflection channel 1", () => CreateReflectionSocket(device)),
            ("insecure SPP", () => device.CreateInsecureRfcommSocketToServiceRecord(SppUuid)),
        };

        string? previous = GetLastWorked(this.address);
        if (previous != null)
        {
            int index = methods.FindIndex(method => method.Label == previous);
            if (index > 0)
            {
                (string, Func<BluetoothSocket?>) first = methods[index];
                methods.RemoveAt(index);
                methods.Insert(0, first);
            }
        }

        // An adapter that is not paired shows Android's pairing prompt during the connect, and the user
        // needs longer than the limit to answer it.
        TimeSpan? limit = device.BondState == Bond.Bonded ? AttemptLimit : null;

        List<string> failures = new();
        foreach ((string label, Func<BluetoothSocket?> create) in methods)
        {
            if (TryConnect(create, label, limit, failures, out BluetoothSocket? socket))
            {
                this.connectedVia = label;
                return socket!;
            }
        }

        throw new System.IO.IOException(
            $"Could not open a Bluetooth connection to {this.address} ({Describe(device)}). Tried {string.Join("; ", failures)}. "
            + "Make sure the adapter is powered (plugged into the vehicle, key on), paired, and not connected to another phone or computer.");
    }

    // What Android knows about the pairing, for the failure message. A connection here is classic
    // Bluetooth (SPP), so a device Android has only as Bluetooth LE cannot be reached this way, and an
    // adapter that is no longer bonded needs pairing again.
    private static string Describe(BluetoothDevice device)
    {
        try
        {
            string type = device.Type switch
            {
                BluetoothDeviceType.Classic => "classic Bluetooth",
                BluetoothDeviceType.Le => "Bluetooth LE only, which this connection cannot use",
                BluetoothDeviceType.Dual => "classic Bluetooth and LE",
                _ => "type unknown",
            };
            string bond = device.BondState == Bond.Bonded ? "paired" : "not paired";
            return $"{device.Name ?? "no name"}, {type}, {bond}";
        }
        catch (Exception exception)
        {
            return "details unavailable: " + exception.Message;
        }
    }

    // Connect, giving up after the limit (if there is one) by closing the socket, which makes the
    // blocked connect() throw. The state settles a race between the two: 0 connecting, 1 connected,
    // 2 timed out.
    private static bool TryConnect(Func<BluetoothSocket?> create, string label, TimeSpan? limit, List<string> failures, out BluetoothSocket? socket)
    {
        socket = null;
        int state = 0;
        Stopwatch watch = Stopwatch.StartNew();
        System.Threading.Timer? timer = null;
        try
        {
            BluetoothSocket attempt = create() ?? throw new InvalidOperationException("socket was null");
            socket = attempt;
            if (limit is TimeSpan wait)
            {
                timer = new System.Threading.Timer(_ =>
                {
                    if (Interlocked.CompareExchange(ref state, 2, 0) == 0)
                    {
                        try { attempt.Close(); } catch { /* ignore */ }
                    }
                }, null, wait, Timeout.InfiniteTimeSpan);
            }

            attempt.Connect();
            if (Interlocked.CompareExchange(ref state, 1, 0) != 0)
            {
                throw new TimeoutException("timed out");
            }

            Debug.WriteLine($"BluetoothSerialPort: connected via {label} in {watch.ElapsedMilliseconds} ms.");
            return true;
        }
        catch (Exception exception)
        {
            string reason = Volatile.Read(ref state) == 2
                ? $"no answer in {limit!.Value.TotalSeconds:0} s"
                : exception.Message;
            failures.Add($"{label}: {reason}");
            Debug.WriteLine($"BluetoothSerialPort: {label} failed after {watch.ElapsedMilliseconds} ms: {reason}");
            try { socket?.Close(); } catch { /* ignore */ }
            try { socket?.Dispose(); } catch { /* ignore */ }
            socket = null;
            return false;
        }
        finally
        {
            timer?.Dispose();
        }
    }

    // device.getClass().getMethod("createRfcommSocket", int.class).invoke(device, 1)
    private static BluetoothSocket? CreateReflectionSocket(BluetoothDevice device)
    {
        Java.Lang.Reflect.Method method = device.Class.GetMethod("createRfcommSocket", Java.Lang.Integer.Type!)!;
        return method.Invoke(device, Java.Lang.Integer.ValueOf(1)) as BluetoothSocket;
    }

    private async Task Receiver(CancellationToken token, Action<byte[], int>? dataReceived)
    {
        // A single read failure used to end this loop for good, leaving the socket open but silently
        // dead - every later operation just timed out with nothing in the log to explain why. One
        // failed read is usually transient; only a run of them means the link is really gone. Mirrors
        // the same fix applied to BluetoothLib.BluetoothPort.ReceiverTask.
        const int maxConsecutiveErrors = 10;
        int consecutiveErrors = 0;

        byte[] buffer = new byte[256];
        while (!token.IsCancellationRequested && this.input != null)
        {
            try
            {
                int read = await this.input.ReadAsync(buffer, 0, buffer.Length, token);
                consecutiveErrors = 0;
                if (read > 0)
                {
                    if (this.connectedVia != null)
                    {
                        SetLastWorked(this.address, this.connectedVia);
                        this.connectedVia = null;
                    }

                    if (dataReceived != null)
                    {
                        dataReceived(buffer, read);
                    }
                    else
                    {
                        for (int i = 0; i < read; i++)
                        {
                            this.incoming.Enqueue(buffer[i]);
                        }
                    }
                }
            }
            catch (Exception exception) when (!token.IsCancellationRequested)
            {
                consecutiveErrors++;
                Debug.WriteLine($"BluetoothSerialPort.Receiver ({consecutiveErrors}/{maxConsecutiveErrors}): {exception}");

                if (consecutiveErrors >= maxConsecutiveErrors)
                {
                    Debug.WriteLine("BluetoothSerialPort.Receiver: giving up after too many consecutive read failures.");
                    break;
                }

                await Task.Delay(50, CancellationToken.None);
            }
            catch
            {
                break;
            }
        }
    }

    async Task IPort.Send(byte[] buffer)
    {
        if (this.output == null)
        {
            throw new InvalidOperationException("Port is not open.");
        }

        await this.output.WriteAsync(buffer, 0, buffer.Length);
        await this.output.FlushAsync();
    }

    // Baud rate is meaningless over Bluetooth RFCOMM.
    public Task ChangeBaudRate(int baudRate) => Task.CompletedTask;

    // Inter-byte idle (ms) tolerated once a reply has started. Bluetooth RFCOMM delivers a reply in
    // bursts with small gaps, so returning the instant the queue is momentarily empty truncates it
    // (e.g. "OBDX..." arrives as "OBD" then "X..."). Wait for the sender to actually pause before
    // concluding the reply is complete; the overall timeout still bounds the wait for the first byte.
    private const int InterByteIdleMs = 100;

    async Task<int> IPort.Receive(byte[] buffer, int offset, int count)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        int got = 0;
        long lastByteAtMs = 0;
        while (got < count)
        {
            if (this.incoming.TryDequeue(out byte value))
            {
                buffer[offset + got] = value;
                got++;
                lastByteAtMs = stopwatch.ElapsedMilliseconds;
            }
            else if (got > 0)
            {
                // Got part of a reply: wait out a short inter-byte gap before giving up, so a reply
                // split across RFCOMM packets is returned whole rather than truncated at the first gap.
                if (stopwatch.ElapsedMilliseconds - lastByteAtMs >= InterByteIdleMs)
                {
                    break;
                }

                await Task.Delay(1);
            }
            else if (stopwatch.ElapsedMilliseconds >= this.timeoutMs)
            {
                break;
            }
            else
            {
                await Task.Delay(1);
            }
        }

        return got;
    }

    public async Task DiscardBuffers()
    {
        // Let in-flight bytes land before clearing. Over Bluetooth a reply's trailing ELM ">" prompt
        // arrives a few tens of ms late - after the caller has already discarded - so without this wait
        // the stale prompt survives into the next probe's read and the identify replies end up shifted
        // by one probe (the adapter answers "OBDX Pro VT" but the OBDX check reads a leftover ">").
        await Task.Delay(80);
        while (this.incoming.TryDequeue(out _))
        {
        }
    }

    public void SetTimeout(int milliseconds) => this.timeoutMs = milliseconds;

    Task<int> IPort.GetReceiveQueueSize() => Task.FromResult(this.incoming.Count);

    public void Dispose()
    {
        try
        {
            this.cts.Cancel();
        }
        catch
        {
        }

        try
        {
            this.socket?.Close();
        }
        catch
        {
        }

        this.socket?.Dispose();
        this.socket = null;
        this.input = null;
        this.output = null;
    }
}
#endif
