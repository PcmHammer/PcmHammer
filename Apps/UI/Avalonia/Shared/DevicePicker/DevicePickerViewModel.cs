using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace PcmHacking.UI
{
    /// <summary>One entry in the serial device list: what is shown, and the key that is used and saved.</summary>
    public sealed record SerialDeviceChoice(string Key, string Display)
    {
        public override string ToString() => Display;
    }

    /// <summary>
    /// The interface chosen in Select Device. Each app keeps its own settings: it hands the saved choice to the
    /// picker and saves what comes back. An empty string means that part is not chosen.
    /// </summary>
    public sealed record DevicePickerChoice(
        string Category,
        string SerialPort,
        string SerialDeviceType,
        string J2534Device,
        bool Enable4x);

    public partial class DevicePickerViewModel(ILogger logger, DevicePickerChoice saved) : ObservableObject
    {
        private const string _prompt = "Select...";
        public Device? SelectedDevice = null;
        /// <summary>What the user accepted with OK; null until then.</summary>
        public DevicePickerChoice? Choice { get; private set; }

        /// <summary>A note about this choice, shown as the status (PcmLogger's second interface).</summary>
        public string? Note { get; init; }

        /// <summary>Hidden where the choice is not the PCM's interface.</summary>
        public bool ShowPcmOptions { get; init; } = true;

        public event Action? RequestClose;
        public event Action? RequestAcceptAndClose;

        #region Properties
        [ObservableProperty]
        public partial string? DeviceCategory { get; set; }

        // The radio buttons decide what OK tests, so they must follow a restored category.
        partial void OnDeviceCategoryChanged(string? value)
        {
            if (value == DeviceConstants.DeviceCategorySerial)
            {
                IsSerialDeviceSelected = true;
            }
            else if (value == DeviceConstants.DeviceCategoryJ2534)
            {
                IsJ2534DeviceSelected = true;
            }
            else if (value == DeviceConstants.DeviceCategoryNone)
            {
                IsNoneSelected = true;
            }
        }

        /// <summary>
        /// J2534 pass-thru devices require Windows-only vendor drivers and are not usable on Linux.
        /// </summary>
        public bool IsJ2534Supported => RuntimeInformation.IsOSPlatform(OSPlatform.Windows);

        public string? J2534UnsupportedTooltip => IsJ2534Supported ? null
            : OperatingSystem.IsAndroid() ? "Not supported on Android" : "Not supported on Linux";

        // On Android the serial choice lists the phone's paired Bluetooth adapters, so it is named for them.
        public string SerialCategoryLabel => OperatingSystem.IsAndroid() ? "Bluetooth" : "Serial Device";

        public string SerialOptionsHeader => OperatingSystem.IsAndroid() ? "Bluetooth Options" : "Serial Device Options";

        public string SerialPortLabel => OperatingSystem.IsAndroid() ? "Paired Adapter" : "Serial Port";

        /// <summary>
        /// The "buy one" link under the buttons, as in WinForms: shown when the shared device catalog flags a
        /// recommended interface that has a purchase page. Buying through it supports the project.
        /// </summary>
        public string? BuyLinkUrl => ShowPcmOptions ? DeviceCatalog.Recommended?.PurchaseUrl : null;

        public bool IsBuyLinkVisible => !string.IsNullOrEmpty(BuyLinkUrl);

        public string BuyLinkText => "Buy an " + DeviceCatalog.Recommended?.BaseName + " (supports this project)";

        [ObservableProperty]
        public partial string? J2534DeviceType { get; set; }

        [ObservableProperty]
        public partial SerialPortInfo? SerialPort { get; set; }

        [ObservableProperty]
        public partial string? SerialPortDeviceType { get; set; }

        [ObservableProperty]
        public partial bool Enable4xReadWrite { get; set; }

        [ObservableProperty]
        public partial bool IsSerialDeviceSelected { get; set; }

        partial void OnIsSerialDeviceSelectedChanged(bool value)
        {
            if (value)
            {
                DeviceCategory = "Serial";
                IsJ2534DeviceSelected = false;
                IsNoneSelected = false;
            }
        }

        [ObservableProperty]
        public partial bool IsJ2534DeviceSelected { get; set; }

        partial void OnIsJ2534DeviceSelectedChanged(bool value)
        {
            if (value)
            {
                DeviceCategory = "J2534";
                IsSerialDeviceSelected = false;
                IsNoneSelected = false;
            }
        }

        // "None" is a choice, not a failure (as in WinForms): the app stays disconnected. Choosing it
        // clears the selections, so nothing stale is saved next to a category that says there is no device.
        [ObservableProperty]
        public partial bool IsNoneSelected { get; set; }

        partial void OnIsNoneSelectedChanged(bool value)
        {
            if (value)
            {
                IsSerialDeviceSelected = false;
                IsJ2534DeviceSelected = false;
                DeviceCategory = DeviceConstants.DeviceCategoryNone;

                SerialPort = null;
                SerialPortDeviceType = _prompt;
                J2534DeviceType = string.Empty;

                StatusText = "No interface selected.";
            }
        }
        #endregion

        #region Commands
        [RelayCommand]
        public async Task AutoDetect() => await ExecuteAutoDetect();

        [RelayCommand]
        public async Task Test() => await TestSelectedDeviceAsync(keepDevice: false);

        [RelayCommand]
        public void Cancel() => RequestClose?.Invoke();

        [RelayCommand]
        public void Accept() => AcceptAndClose();
        #endregion

        // Collections for UI drop-downs
        public ObservableCollection<SerialPortInfo> SerialPorts { get; } = [];
        // Each item shows its catalog name with its buses, e.g. "OBDX Pro (VPW, CAN)", and carries the key
        // that the device factory and the saved settings use.
        public ObservableCollection<SerialDeviceChoice> SerialDevices { get; } = [];
        public ObservableCollection<string> J2534Devices { get; } = [];

        // Notification States
        [ObservableProperty]
        public partial string StatusText { get; set; } = "Ready.";

        [ObservableProperty]
        public partial bool IsBusy { get; set; }

        /// <summary>
        /// Shows a pop-up (message, title); each app supplies its own. Null keeps the picker quiet, which the
        /// start-up reconnect wants.
        /// </summary>
        public Func<string, string, Task>? ShowAlertAsync { get; set; }

        private Task Alert(string message, string title) => ShowAlertAsync?.Invoke(message, title) ?? Task.CompletedTask;

        /// <summary>The chosen device type, without the list's "Select..." placeholder.</summary>
        private string ChosenType => SerialPortDeviceType is null or _prompt ? string.Empty : SerialPortDeviceType;

        // As in WinForms, OK only accepts the choice; the app then connects and reports any failure.
        private void AcceptAndClose()
        {
            if (IsNoneSelected)
            {
                Choice = new DevicePickerChoice(
                    DeviceConstants.DeviceCategoryNone, string.Empty, string.Empty, string.Empty, Enable4xReadWrite);
            }
            else if (IsJ2534DeviceSelected)
            {
                Choice = new DevicePickerChoice(
                    DeviceConstants.DeviceCategoryJ2534, string.Empty, string.Empty, J2534DeviceType ?? string.Empty, Enable4xReadWrite);
            }
            else
            {
                Choice = new DevicePickerChoice(
                    DeviceConstants.DeviceCategorySerial, SerialPort?.PortName ?? string.Empty, ChosenType, string.Empty, Enable4xReadWrite);
            }

            RequestAcceptAndClose?.Invoke();
        }

        private async Task ExecuteAutoDetect()
        {
            if (SerialPort == null)
            {
                await Alert(
                    "Choose a serial port first, then click Auto Detect to scan it.",
                    "Auto Detect");
                return;
            }

            IsBusy = true;
            StatusText = "Scanning " + SerialPort?.PortName + " for a compatible device...";
            Device? device = null;
            try
            {
                // Bound the scan with a timeout: a defunct or busy port can make the underlying
                // open / probe sequence hang, which would otherwise freeze the dialog.
                // portName is non-null here (guarded by the IsNullOrEmpty check above).
#if !ANDROID
                Task<Device?> detectTask = DesktopBluetoothPorts.AutoDetectSerialDevice(SerialPort!.PortName!, logger);
#else
                Task<Device?> detectTask = DeviceFactory.AutoDetectSerialDevice(SerialPort!.PortName!, logger);
#endif
                if (!await detectTask.AwaitWithTimeout(TimeSpan.FromSeconds(30)))
                {
                    StatusText = "Auto detect timed out on " + SerialPort?.PortName + ".";
                    await Alert(
                        "Auto detect timed out on " + SerialPort?.PortName + "." + Environment.NewLine + Environment.NewLine +
                            "The port may be in use, or a connected device may not be responding.",
                        "Auto Detect");
                    return;
                }

                device = detectTask.Result;
                if (device == null)
                {
                    StatusText = "No compatible device found on " + SerialPort?.PortName + ".";
                    await Alert(
                        "No compatible devices found on " + SerialPort?.PortName + ".",
                        "Auto Detect");
                    return;
                }

                string deviceType = device.GetDeviceType();

                // Reflect the detected device back into the dialog's selections so the user can just
                // click OK to keep it, as WinForms does. The port is the one that was scanned.
                IsSerialDeviceSelected = true;
                SerialPortDeviceType = deviceType;

                StatusText = "Found " + deviceType + " on " + SerialPort?.PortName + ".";
                await Alert(
                    "Found a " + deviceType + " device on " + SerialPort?.PortName + ".",
                    "Auto Detect");
            }
            catch (Exception exception)
            {
                logger.AddDebugMessage("Auto detect failed: " + exception.ToString());
                StatusText = "Auto detect failed: " + exception.Message;
                await Alert(
                    "Auto detect failed on " + SerialPort?.PortName + ":" + Environment.NewLine + Environment.NewLine + exception.Message,
                    "Auto Detect");
            }
            finally
            {
                // AutoDetectSerialDevice opens the port; dispose the device (and its port) so the
                // OK / Test path can reopen it. Dispose is non-blocking for serial ports.
                try { device?.Dispose(); }
                catch (Exception exception) { logger.AddDebugMessage("Dispose after auto detect: " + exception.Message); }

                IsBusy = false;
            }
        }

        public async Task InitializeAsync()
        {
            FillSerialDeviceList();

            // Asynchronously run background discoveries with safe timeouts
            await AddDiscoveredPortsAsync();
            await AddDiscoveredJ2534DevicesAsync();

            // As in WinForms: start from None and move off it only to what was saved, so no interface is adopted
            // just because it was listed first.
            string category = DeviceConstants.DeviceCategoryNone;
            string? problem = SerialDevices.Count <= 1 && J2534Devices.Count == 0
                ? "You don't seem to have any serial ports or J2534 devices."
                : null;

            if (saved.Category == DeviceConstants.DeviceCategorySerial)
            {
                category = saved.Category;
            }
            else if (saved.Category == DeviceConstants.DeviceCategoryJ2534)
            {
                if (J2534Devices.Count > 0)
                {
                    category = saved.Category;
                }
                else
                {
                    problem = "The saved J2534 device is not available, so no interface is selected.";
                }
            }

            DeviceCategory = category;

            if (category != DeviceConstants.DeviceCategoryNone)
            {
                SerialPort = SerialPorts.FirstOrDefault(p => p.PortName == saved.SerialPort);
                SerialPortDeviceType = string.IsNullOrEmpty(saved.SerialDeviceType) ? _prompt : saved.SerialDeviceType;
                J2534DeviceType = saved.J2534Device;
            }

            Enable4xReadWrite = saved.Enable4x;

            if (problem != null || Note != null)
            {
                StatusText = problem ?? Note!;
            }
        }

        private void FillSerialDeviceList()
        {
            SerialDevices.Add(new SerialDeviceChoice(_prompt, _prompt));

            // From the shared catalog, as in WinForms, so the list and its labels are the same in both apps.
            foreach (DeviceDescriptor descriptor in DeviceCatalog.OfferedDevices)
            {
                SerialDevices.Add(new SerialDeviceChoice(descriptor.Key, descriptor.DisplayName));
            }
        }

        private async Task AddDiscoveredPortsAsync()
        {
            try
            {
                // Bounded, as in WinForms: the Windows PnP query behind the port list can hang forever when a
                // serial enumerator is wedged (typically a stale Bluetooth COM port), which would otherwise
                // keep this dialog from ever opening.
#if !ANDROID
                // Desktop: add native entries for paired OBDX and OBDLink Bluetooth adapters.
                Task<List<SerialPortInfo>> portsTask = Task.Run(() => DesktopBluetoothPorts.AugmentPortList(PortDiscovery.GetPorts(logger), logger).ToList());
#else
                // Android lists the paired Bluetooth adapters, which needs a permission: ask for it first.
                if (!await BluetoothSerialPort.EnsurePermissionAsync())
                {
                    StatusText = "Bluetooth permission was not allowed, so the paired adapters cannot be listed.";
                    return;
                }

                Task<List<SerialPortInfo>> portsTask = Task.Run(() => PortDiscovery.GetPorts(logger).ToList());
#endif
                if (await portsTask.AwaitWithTimeout(TimeSpan.FromSeconds(5)))
                {
                    SerialPorts.Clear();
                    foreach (var port in portsTask.Result)
                        SerialPorts.Add(port);
#if ANDROID
                    if (SerialPorts.Count == 0)
                    {
                        StatusText = "No paired Bluetooth adapters. Pair your interface in Android's Bluetooth settings first.";
                    }
#endif
                }
                else
                {
                    string savedPort = saved.SerialPort;
                    StatusText = string.IsNullOrEmpty(savedPort)
                        ? "Timed out listing serial ports - a disconnected device may be stuck. Try a different port."
                        : $"Timed out listing serial ports - the saved port {savedPort} looks disconnected or stuck. Avoid it and choose a different port.";
                }
            }
            catch (Exception ex)
            {
                logger.AddDebugMessage("Failed to list serial ports: " + ex.ToString());
                StatusText = "Unable to list serial ports: " + ex.Message;
            }
        }

        private async Task AddDiscoveredJ2534DevicesAsync()
        {
#if !LINUX_CLI && !ANDROID
            try
            {
                Task<List<J2534DotNet.J2534Device>> devicesTask = Task.Run(() => J2534DeviceFinder.FindInstalledJ2534DLLs(logger));
                if (await devicesTask.AwaitWithTimeout(TimeSpan.FromSeconds(5)))
                {
                    J2534Devices.Clear();
                    foreach (var device in devicesTask.Result)
                        J2534Devices.Add(device.Name);
                }
                else
                {
                    string savedDevice = saved.J2534Device;
                    StatusText = string.IsNullOrEmpty(savedDevice)
                        ? "Timed out listing J2534 devices - a driver may be stuck. Try a different device."
                        : $"Timed out listing J2534 devices - the saved device {savedDevice} may have a stuck driver. Avoid it and choose a different device.";
                }
            }
            catch (Exception ex)
            {
                logger.AddDebugMessage("Failed to list J2534 devices: " + ex.ToString());
                StatusText = "Unable to list J2534 devices: " + ex.Message;
            }
#else
            // J2534 pass-thru requires Windows-only vendor drivers; not available on Linux.
            J2534Devices.Clear();
            await Task.CompletedTask;
#endif
        }

        /// <summary>
        /// Open and initialize the chosen device. With keepDevice, a device that answers stays open in
        /// SelectedDevice for the caller; otherwise it is closed again.
        /// </summary>
        public async Task<bool> TestSelectedDeviceAsync(bool keepDevice)
        {
            Device? device = null;
            string target;
            string onPort = string.Empty;

            if (IsSerialDeviceSelected)
            {
                if (SerialPort == null)
                {
                    StatusText = "Choose a serial port first.";
                    return false;
                }

                var match = SerialPortRegex().Match(SerialPort!.PortName!);
                if (match.Success && SerialPort.PortName!.Length > 4)
                {
                    string cleanedName = match.Groups[0].Value;
                    SerialPort = SerialPorts.FirstOrDefault(p => p.PortName == cleanedName);
                }

#if !ANDROID
                device = await DesktopBluetoothPorts.CreateSerialDevice(SerialPort!.PortName!, ChosenType, logger);
#else
                device = DeviceFactory.CreateSerialDevice(SerialPort!.PortName!, ChosenType, logger);
#endif
                onPort = " on " + (SerialPort!.PortName! ?? "(no port)");
                target = (ChosenType.Length == 0 ? "serial device" : ChosenType) + onPort;
            }
            #if !LINUX_CLI && !ANDROID
            else if (IsJ2534DeviceSelected)
            {
                device = DeviceFactory.CreateJ2534Device(J2534DeviceType, logger);
                target = J2534DeviceType ?? "J2534 device";
            }
#endif
            else
            {
                StatusText = "No device specified.";
                await Alert("Choose a device to test first.", "Test Device");
                return false;
            }

            if (device == null)
            {
                StatusText = $"Could not create {target}.";
                await Alert($"FAIL{Environment.NewLine}{Environment.NewLine}Could not create {target}.", "Test Device");
                return false;
            }

            string description = device.GetDeviceType() + onPort;
            IsBusy = true;
            StatusText = $"Testing {device.GetDeviceType()}...";
            bool success = false;

            try
            {
                // See the comment in ExecuteTestSelectedDevice: a full DVI handshake over
                // USB/VM passthrough can legitimately take longer than a few seconds.
                Task<bool> initializeTask = device.Initialize();
                bool completed = await initializeTask.AwaitWithTimeout(TimeSpan.FromSeconds(20));
                if (!completed)
                {
                    StatusText = $"Timed out testing {description}.";
                    await Alert($"FAIL{Environment.NewLine}{Environment.NewLine}Timed out trying to use {description}.{Environment.NewLine}{Environment.NewLine}The port may be in use, or the device may not be responding.", "Test Device");
                }
                else if (initializeTask.Result)
                {
                    StatusText = $"{description} test OK.";
                    success = true;
                    if (keepDevice)
                    {
                        SelectedDevice = device;
                    }

                    await Alert($"OK{Environment.NewLine}{Environment.NewLine}{description} initialized successfully.", "Test Device");
                }
                else
                {
                    StatusText = $"{description} test FAILED.";
                    await Alert($"FAIL{Environment.NewLine}{Environment.NewLine}Unable to initialize {description}.", "Test Device");
                }
            }
            catch (Exception ex)
            {
                StatusText = $"{description} test FAILED: {ex.Message}";
                await Alert($"FAIL{Environment.NewLine}{Environment.NewLine}Unable to use {description}:{Environment.NewLine}{Environment.NewLine}{ex.Message}", "Test Device");
            }
            finally
            {
                IsBusy = false;
                // Only a successfully initialized device is kept open; any other outcome
                // (timeout, failure, exception) must dispose the device/port here, since
                // nothing else owns it in that case.
                if (!success || !keepDevice)
                {
                    device.Dispose();
                }
            }

            return success;
        }

        [GeneratedRegex(@"COM\d+")]
        private static partial Regex SerialPortRegex();
    }
}