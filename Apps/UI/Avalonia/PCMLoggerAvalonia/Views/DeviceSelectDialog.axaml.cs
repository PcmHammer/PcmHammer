using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using FluentAvalonia.UI.Controls;
using PcmHacking;
using PCMLoggerAvalonia.Services;

namespace PCMLoggerAvalonia.Views;

/// <summary>
/// Choose the interface, WinForms "Select Device" style: none, a serial port + type, or a J2534 device,
/// plus the 4x option, with Auto Detect and Test to check the choice and a link to the recommended
/// interface. J2534 is only offered on Windows (its drivers do not exist on Linux/macOS). One dialog,
/// one codebase - it just shows what the platform can do.
/// </summary>
public partial class DeviceSelectDialog : Window
{
    private const string AutoDetect = "Auto-detect";

    // The probes log through this; the dialog reports results itself, so the messages are dropped.
    private readonly ILogger _logger = new StatusLogger(_ => { }, _ => { });
    private bool _isConnected;
    private bool _busy;

    public bool Accepted { get; private set; }
    public bool NoInterface { get; private set; }
    public bool UseJ2534 { get; private set; }
    public string? PortName { get; private set; }
    public string? DeviceType { get; private set; }       // serial: null = auto-detect
    public string? J2534DeviceType { get; private set; }
    public bool Enable4x { get; private set; }

    public DeviceSelectDialog()
    {
        InitializeComponent();

        // A scan or test cannot be cancelled once it has the port open. Closing the dialog now would leave
        // the port held with nothing left to release it, so the window stays until the operation is over.
        this.Closing += (_, args) =>
        {
            if (_busy)
            {
                args.Cancel = true;
                this.StatusText.Text = "Please wait for the scan or test to finish.";
            }
        };
    }

    public DeviceSelectDialog(
        IReadOnlyList<SerialPortInfo> ports,
        IReadOnlyList<string> j2534Devices,
        bool j2534Supported,
        bool useJ2534,
        string? currentPort,
        string? currentSerialType,
        string? currentJ2534Type,
        bool enable4x,
        bool noInterface,
        bool isConnected)
        : this()
    {
        _isConnected = isConnected;

        this.PortBox.ItemsSource = ports;
        this.PortBox.SelectedItem = ports.FirstOrDefault(p => p.PortName == currentPort) ?? ports.FirstOrDefault();

        List<string> types = new() { AutoDetect, ElmDevice.DeviceType, AvtDevice.DeviceType, OBDXProDevice.DeviceType };
        this.DeviceTypeBox.ItemsSource = types;
        this.DeviceTypeBox.SelectedItem = currentSerialType != null && types.Contains(currentSerialType) ? currentSerialType : AutoDetect;

        this.J2534Box.ItemsSource = j2534Devices;
        this.J2534Box.SelectedItem = currentJ2534Type != null && j2534Devices.Contains(currentJ2534Type)
            ? currentJ2534Type
            : j2534Devices.FirstOrDefault();

        this.FourXCheck.IsChecked = enable4x;

        this.J2534Radio.IsEnabled = j2534Supported;
        this.J2534Note.Text = j2534Supported
            ? (j2534Devices.Count == 0 ? "No J2534 devices are installed." : string.Empty)
            : "J2534 is only available on Windows.";

        bool j2534 = useJ2534 && j2534Supported;
        this.NoneRadio.IsChecked = noInterface;
        this.J2534Radio.IsChecked = !noInterface && j2534;
        this.SerialRadio.IsChecked = !noInterface && !j2534;

        // The live logger connection holds the serial port open, so Auto Detect and Test cannot open it
        // until the user disconnects (the WinForms logger releases it before showing this dialog).
        if (isConnected)
        {
            this.AutoDetectButton.IsEnabled = false;
            this.TestButton.IsEnabled = false;
            this.StatusText.Text = "Disconnect first to use Auto Detect or Test.";
        }

        this.NoneRadio.IsCheckedChanged += (_, _) => this.UpdatePanels();
        this.SerialRadio.IsCheckedChanged += (_, _) => this.UpdatePanels();
        this.J2534Radio.IsCheckedChanged += (_, _) => this.UpdatePanels();
        this.UpdatePanels();
    }

    /// <summary>
    /// Make this the picker for the auxiliary bus, which is read alongside the PCM through a second interface:
    /// a note says so, 4x and the purchase link (about the PCM interface) are hidden, the SeeedStudio USB-CAN
    /// analyzer is offered as a device type, and the device type must be named (there is no auto-detect to
    /// leave it to).
    /// </summary>
    public void ConfigureForAuxiliary(string? currentSerialType)
    {
        this.Title = "Select Auxiliary Device";
        this.NoteText.Text = "This interface watches a second bus, for example a wideband. "
            + "The PCM uses the one chosen on the Configuration tab.";
        this.NoteText.IsVisible = true;
        this.FourXCheck.IsVisible = false;
        this.BuyLink.IsVisible = false;

        List<string> types = new() { UsbCanAnalyzerDevice.DeviceType, ElmDevice.DeviceType, AvtDevice.DeviceType, OBDXProDevice.DeviceType };
        this.DeviceTypeBox.ItemsSource = types;
        this.DeviceTypeBox.SelectedItem = currentSerialType != null && types.Contains(currentSerialType)
            ? currentSerialType
            : UsbCanAnalyzerDevice.DeviceType;
    }

    private bool IsNone => this.NoneRadio.IsChecked == true;

    private bool IsSerial => this.SerialRadio.IsChecked == true;

    private void UpdatePanels()
    {
        this.SerialPanel.IsEnabled = this.IsSerial;
        this.J2534Panel.IsEnabled = !this.IsNone && !this.IsSerial;

        // Nothing to scan or test when there is no interface.
        bool canAct = !this.IsNone && !_isConnected;
        this.AutoDetectButton.IsEnabled = canAct && this.IsSerial;
        this.TestButton.IsEnabled = canAct;

        if (this.IsNone)
        {
            this.StatusText.Text = "No interface selected.";
        }
        else if (!_isConnected)
        {
            this.StatusText.Text = string.Empty;
        }
    }

    /// <summary>The buttons that start a slow port operation, so Auto Detect and Test cannot overlap.</summary>
    private void SetBusy(bool busy)
    {
        _busy = busy;
        this.CancelButton.IsEnabled = !busy;
        this.AutoDetectButton.IsEnabled = !busy && !this.IsNone && !_isConnected && this.IsSerial;
        this.TestButton.IsEnabled = !busy && !this.IsNone && !_isConnected;
        this.OkButton.IsEnabled = !busy;
    }

    private async Task ShowMessageAsync(string title, string message)
    {
        FAContentDialog dialog = new()
        {
            Title = title,
            Content = new TextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
            CloseButtonText = "OK",
            DefaultButton = FAContentDialogButton.Close,
        };

        await dialog.ShowAsync(this);
    }

    // Open the recommended interface's purchase page in the default browser.
    private void BuyLink_Click(object? sender, RoutedEventArgs e)
    {
        string? url = DeviceCatalog.Recommended?.PurchaseUrl;
        if (string.IsNullOrEmpty(url))
        {
            return;
        }

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception exception)
        {
            this.StatusText.Text = "Unable to open the purchase link: " + exception.Message;
        }
    }

    // Scan the selected serial port for a compatible device, then report what was found.
    private async void AutoDetect_Click(object? sender, RoutedEventArgs e)
    {
        string? portName = (this.PortBox.SelectedItem as SerialPortInfo)?.PortName;
        if (string.IsNullOrEmpty(portName))
        {
            await this.ShowMessageAsync("Auto Detect", "Choose a serial port first, then click Auto Detect to scan it.");
            return;
        }

        this.SetBusy(true);
        this.StatusText.Text = "Scanning " + portName + " for a compatible device...";
        Device? device = null;
        try
        {
            // Bound the scan: a defunct or busy port can make the open / probe sequence hang.
            Task<Device?> detectTask = DesktopBluetoothPorts.AutoDetectSerialDevice(portName, _logger);
            if (!await detectTask.AwaitWithTimeout(TimeSpan.FromSeconds(30)))
            {
                DisposeWhenFinished(detectTask);
                this.StatusText.Text = "Auto detect timed out on " + portName + ".";
                await this.ShowMessageAsync(
                    "Auto Detect",
                    "Auto detect timed out on " + portName + "." + Environment.NewLine + Environment.NewLine +
                    "The port may be in use, or a connected device may not be responding.");
                return;
            }

            device = detectTask.Result;
            if (device == null)
            {
                this.StatusText.Text = "No compatible device found on " + portName + ".";
                await this.ShowMessageAsync("Auto Detect", "No compatible devices found on " + portName + ".");
                return;
            }

            string deviceType = device.GetDeviceType();

            // Reflect the result back into the dialog so the user can just click OK to keep it.
            this.SerialRadio.IsChecked = true;
            if (this.DeviceTypeBox.ItemsSource is IEnumerable<string> types && types.Contains(deviceType))
            {
                this.DeviceTypeBox.SelectedItem = deviceType;
            }

            this.StatusText.Text = "Found " + deviceType + " on " + portName + ".";
            await this.ShowMessageAsync("Auto Detect", "Found a " + deviceType + " device on " + portName + ".");
        }
        catch (Exception exception)
        {
            this.StatusText.Text = "Auto detect failed: " + exception.Message;
            await this.ShowMessageAsync(
                "Auto Detect",
                "Auto detect failed on " + portName + ":" + Environment.NewLine + Environment.NewLine + exception.Message);
        }
        finally
        {
            // AutoDetectSerialDevice opens the port; dispose it so OK / Test / Connect can reopen it.
            try { device?.Dispose(); }
            catch (Exception) { /* async void: nothing can catch this later, and the scan is already over */ }

            this.SetBusy(false);
        }
    }

    // Open the selected interface and run its initialization, so a bad choice shows up before Connect.
    private async void Test_Click(object? sender, RoutedEventArgs e)
    {
        bool serial = this.IsSerial;
        string? portName = (this.PortBox.SelectedItem as SerialPortInfo)?.PortName;
        string? type = this.DeviceTypeBox.SelectedItem as string;
        bool autoDetect = type == null || type == AutoDetect;

        string target;
        string onPort = string.Empty;

        if (serial)
        {
            if (string.IsNullOrEmpty(portName))
            {
                await this.ShowMessageAsync("Test Device", "Choose a serial port to test first.");
                return;
            }

            onPort = " on " + portName;
            target = (autoDetect ? "serial device" : type) + onPort;
        }
        else
        {
#if !LINUX_CLI
            string? j2534 = this.J2534Box.SelectedItem as string;
            if (string.IsNullOrEmpty(j2534))
            {
                await this.ShowMessageAsync("Test Device", "Choose a J2534 device to test first.");
                return;
            }

            target = j2534;
#else
            await this.ShowMessageAsync("Test Device", "J2534 is not available on this platform.");
            return;
#endif
        }

        // Everything from here on is inside the try, so that however the open or the test goes (an exception,
        // a timeout, a cancelled dialog) the finally still releases the device and re-enables the buttons.
        Device? device = null;
        this.SetBusy(true);
        try
        {
            this.StatusText.Text = "Opening " + target + "...";

            // Opening can fail or hang just as testing can, so it is inside the try and timed like Auto Detect.
            if (serial)
            {
                if (autoDetect)
                {
                    Task<Device?> detectTask = DesktopBluetoothPorts.AutoDetectSerialDevice(portName!, _logger);
                    if (!await detectTask.AwaitWithTimeout(TimeSpan.FromSeconds(30)))
                    {
                        DisposeWhenFinished(detectTask);

                        this.StatusText.Text = "Timed out opening " + target + ".";
                        await this.ShowMessageAsync(
                            "Test Device",
                            "FAIL" + Environment.NewLine + Environment.NewLine +
                            "Timed out opening " + target + "." + Environment.NewLine + Environment.NewLine +
                            "The port may be in use, or the device may not be responding.");
                        return;
                    }

                    device = detectTask.Result;
                }
                else
                {
                    device = await DesktopBluetoothPorts.CreateSerialDevice(portName, type, _logger);
                }
            }
            else
            {
#if !LINUX_CLI
                device = DeviceFactory.CreateJ2534Device(this.J2534Box.SelectedItem as string, _logger);
#endif
            }

            if (device == null)
            {
                this.StatusText.Text = "Could not create " + target + ".";
                await this.ShowMessageAsync("Test Device", "FAIL" + Environment.NewLine + Environment.NewLine + "Could not create " + target + ".");
                return;
            }

            string description = device.GetDeviceType() + onPort;
            this.StatusText.Text = "Testing " + device.GetDeviceType() + "...";

            // Guard with a timeout: a defunct port (a stale Bluetooth COM port, say) can make
            // Initialize() hang, which would otherwise freeze the dialog.
            Task<bool> initializeTask = device.Initialize();
            if (!await initializeTask.AwaitWithTimeout(TimeSpan.FromSeconds(20)))
            {
                this.StatusText.Text = "Timed out testing " + description + ".";
                await this.ShowMessageAsync(
                    "Test Device",
                    "FAIL" + Environment.NewLine + Environment.NewLine +
                    "Timed out trying to use " + description + "." + Environment.NewLine + Environment.NewLine +
                    "The port may be in use, or the device may not be responding.");
            }
            else if (initializeTask.Result)
            {
                this.StatusText.Text = description + " test OK.";
                await this.ShowMessageAsync("Test Device", "OK" + Environment.NewLine + Environment.NewLine + description + " initialized successfully.");
            }
            else
            {
                this.StatusText.Text = description + " test FAILED.";
                await this.ShowMessageAsync("Test Device", "FAIL" + Environment.NewLine + Environment.NewLine + "Unable to initialize " + description + ".");
            }
        }
        catch (Exception exception)
        {
            this.StatusText.Text = target + " test FAILED: " + exception.Message;
            await this.ShowMessageAsync(
                "Test Device",
                "FAIL" + Environment.NewLine + Environment.NewLine + "Unable to use " + target + ":" + Environment.NewLine + Environment.NewLine + exception.Message);
        }
        finally
        {
            try { device?.Dispose(); }
            catch (Exception) { /* async void: nothing can catch this later, and the test is already over */ }

            this.SetBusy(false);
        }
    }

    // If a scan finishes after we gave up on it, close what it opened so the port is not left held.
    private static void DisposeWhenFinished(Task<Device?> detectTask)
    {
        _ = detectTask.ContinueWith(
            t =>
            {
                try
                {
                    if (t.IsFaulted)
                    {
                        _ = t.Exception;
                    }
                    else if (t.Status == TaskStatus.RanToCompletion)
                    {
                        t.Result?.Dispose();
                    }
                }
                catch (Exception)
                {
                    // Nothing is waiting on this any more.
                }
            },
            TaskScheduler.Default);
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) => this.Close();

    private void Ok_Click(object? sender, RoutedEventArgs e)
    {
        this.NoInterface = this.IsNone;
        this.UseJ2534 = !this.IsNone && this.J2534Radio.IsChecked == true;
        if (this.NoInterface)
        {
            this.PortName = null;
            this.DeviceType = null;
            this.J2534DeviceType = null;
        }
        else if (this.UseJ2534)
        {
            this.J2534DeviceType = this.J2534Box.SelectedItem as string;
        }
        else
        {
            this.PortName = (this.PortBox.SelectedItem as SerialPortInfo)?.PortName;
            string? type = this.DeviceTypeBox.SelectedItem as string;
            this.DeviceType = type == AutoDetect ? null : type;
        }

        this.Enable4x = this.FourXCheck.IsChecked == true;
        this.Accepted = true;
        this.Close();
    }
}
