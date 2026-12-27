using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcmHacking;
using PCMHammerAvalonia.Services;
using PCMHammerAvalonia.Views;
using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace PCMHammerAvalonia.ViewModels
{
    /// <summary>One entry in the serial device list: what is shown, and the key that is used and saved.</summary>
    public sealed record SerialDeviceChoice(string Key, string Display)
    {
        public override string ToString() => Display;
    }

    public partial class DevicePickerViewModel(ILogger logger, SettingsService _settingsService) : ObservableObject
    {
        private const string _prompt = "Select...";
        public Device? SelectedDevice = null;
        public event Action? RequestClose;
        public event Action? RequestAcceptAndClose;

        #region Properties
        [ObservableProperty]
        public partial string? DeviceCategory { get; set; }

        // The radio buttons decide what OK tests, so they must follow a restored category.
        partial void OnDeviceCategoryChanged(string? value)
        {
            if (value == DeviceConfiguration.Constants.DeviceCategorySerial)
            {
                IsSerialDeviceSelected = true;
            }
            else if (value == DeviceConfiguration.Constants.DeviceCategoryJ2534)
            {
                IsJ2534DeviceSelected = true;
            }
            else if (value == DeviceConfiguration.Constants.DeviceCategoryNone)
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
        public string? BuyLinkUrl => DeviceCatalog.Recommended?.PurchaseUrl;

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
        public partial bool IsSerialDeviceSelected { get; set; } = true;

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
                DeviceCategory = DeviceConfiguration.Constants.DeviceCategoryNone;

                SerialPort = null;
                SerialPortDeviceType = string.Empty;
                J2534DeviceType = string.Empty;

                StatusText = "No interface selected.";
            }
        }
        #endregion

        #region Commands
        [RelayCommand]
        public async Task SelectSerial()
        {
            FillSerialDeviceList();
            _ = AddDiscoveredPortsAsync();
            DeviceCategory = "Serial";
        }

        [RelayCommand]
        public async Task SelectJ2534()
        {
            _ = AddDiscoveredJ2534DevicesAsync();
            DeviceCategory = "J2534";
        }

        [RelayCommand]
        public void AutoDetect() => _ = ExecuteAutoDetect();

        [RelayCommand]
        public async Task Test() => _ = ExecuteTestSelectedDevice();

        [RelayCommand]
        public void Cancel() => RequestClose?.Invoke();

        [RelayCommand]
        public async Task Accept() => await ExecuteAcceptAndClose();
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

        // Callbacks for View-layer UI alerts (decouples MessageBox.Show). Nothing assigned them, so a failed
        // OK showed only the status text. Warnings and errors now default to the shared pop-up, which is an
        // in-page dialog on Android and a message box elsewhere. The info callback is left empty on purpose:
        // OK also reports success through it, and a successful OK must stay silent. A view can replace any of them.
        public Func<string, string, Task>? ShowWarningAlertAsync { get; set; } = AlertPopup.ShowAsync;
        public Func<string, string, Task>? ShowInfoAlertAsync { get; set; }
        public Func<string, string, Task>? ShowErrorAlertAsync { get; set; } = AlertPopup.ShowAsync;

        public async Task ExecuteAcceptAndClose()
        {
            if (IsNoneSelected)
            {
                // Nothing to test. Remember the choice so the next start does not try to reconnect anything.
                SelectedDevice = null;
                _settingsService.Settings.SavedDeviceType = DeviceConfiguration.Constants.DeviceCategoryNone;
                _settingsService.Settings.SavedSerialPort = string.Empty;
                _settingsService.Settings.SavedSerialDevice = string.Empty;
                _settingsService.Settings.SavedJ2534Device = string.Empty;
                _settingsService.SaveSettings();
                RequestAcceptAndClose?.Invoke();
                return;
            }

            bool initialized = await TestSelectedDeviceAsync();
            if (initialized && SelectedDevice != null && !string.IsNullOrEmpty(DeviceCategory))
            {
                _settingsService.Settings.SavedDeviceType = DeviceCategory;
                if (DeviceCategory.Equals("Serial", StringComparison.Ordinal))
                {
                    _settingsService.Settings.SavedSerialPort = SerialPort?.PortName ?? string.Empty;
                    _settingsService.Settings.SavedSerialDevice = SerialPortDeviceType ?? string.Empty;
                    _settingsService.Settings.SavedJ2534Device = "";
                }
                else
                {
                    _settingsService.Settings.SavedSerialPort = "";
                    _settingsService.Settings.SavedSerialDevice = "";
                    _settingsService.Settings.SavedJ2534Device = J2534DeviceType ?? string.Empty;
                }
                _settingsService.Settings.SavedDevice4xCommunicationEnabled = Enable4xReadWrite;
                _settingsService.SaveSettings();
                RequestAcceptAndClose?.Invoke();
            }
            else if (string.IsNullOrEmpty(DeviceCategory))
            {
                // The only failure path TestSelectedDeviceAsync doesn't already report a specific
                // reason for; every other failure (timeout, create failed, exception, etc.) leaves
                // its own message in StatusText, which must not be clobbered here.
                StatusText = "Device test failed or invalid selection.";
            }
        }

        private async Task ExecuteTestSelectedDevice()
        {
            Device? device;
            // "target" describes the user's selection for the failure messages we can show even
            // before a device object exists (e.g. nothing matched).
            string target;
            // "onPort" is the trailing " on COMx" suffix for serial devices, empty for J2534.
            string onPort = string.Empty;
            if (DeviceCategory == DeviceConfiguration.Constants.DeviceCategorySerial)
            {
                // No port chosen is not a crash: the factory returns null and the message below says so, as in WinForms.
#if !ANDROID
                device = await DesktopBluetoothPorts.CreateSerialDevice(SerialPort?.PortName ?? string.Empty, SerialPortDeviceType, logger);
#else
                device = DeviceFactory.CreateSerialDevice(SerialPort?.PortName ?? string.Empty, SerialPortDeviceType, logger);
#endif
                onPort = " on " + (SerialPort?.PortName ?? "(no port)");
                target = (SerialPortDeviceType ?? "serial device") + onPort;
            }
            #if !LINUX_CLI && !ANDROID
            else if (DeviceCategory == DeviceConfiguration.Constants.DeviceCategoryJ2534)
            {
                device = DeviceFactory.CreateJ2534Device(J2534DeviceType, logger);
                target = J2534DeviceType ?? "J2534 device";
            }
#endif
            else
            {
                StatusText = "No device specified.";
                await AlertPopup.ShowAsync(
                    "Choose a device to test first.",
                    "Test Device");
                return;
            }

            if (device == null)
            {
                StatusText = "Could not create " + target + ".";
                await AlertPopup.ShowAsync(
                    "FAIL" + Environment.NewLine + Environment.NewLine +
                        "Could not create " + target + ".",
                    "Test Device");
                return;
            }

            // Friendly name for the device (GetDeviceType()), plus the port it is on (serial only).
            string description = device.GetDeviceType() + onPort;

            // Grey out Auto Detect, Test and OK while the port is in use, so two operations can't share it.
            IsBusy = true;
            StatusText = "Testing " + device.GetDeviceType() + "...";
            try
            {
                // Guard the test with a timeout: a defunct port (e.g. a stale Bluetooth COM
                // port) can make Initialize() hang, which would otherwise freeze the dialog.
                // The full DVI handshake (open, reset, board info, CAN check, voltage, protocol,
                // DVI setup) can legitimately take longer than a few seconds over slower USB/VM
                // passthrough, so this is generous rather than tight.
                Task<bool> initializeTask = device.Initialize();
                bool completed = await initializeTask.AwaitWithTimeout(TimeSpan.FromSeconds(20));
                if (!completed)
                {
                    StatusText = "Timed out testing " + description + ".";
                    await AlertPopup.ShowAsync(
                        "FAIL" + Environment.NewLine + Environment.NewLine +
                            "Timed out trying to use " + description + "." + Environment.NewLine + Environment.NewLine +
                            "The port may be in use, or the device may not be responding.",
                        "Test Device");
                }
                else if (initializeTask.Result)
                {
                    StatusText = description + " test OK.";
                    await AlertPopup.ShowAsync(
                        "OK" + Environment.NewLine + Environment.NewLine +
                            description + " initialized successfully.",
                        "Test Device");
                }
                else
                {
                    StatusText = description + " test FAILED.";
                    await AlertPopup.ShowAsync(
                        "FAIL" + Environment.NewLine + Environment.NewLine +
                            "Unable to initialize " + description + ".",
                        "Test Device");
                }
            }
            catch (Exception exception)
            {
                logger.AddDebugMessage("Device test failed: " + exception.ToString());
                StatusText = description + " test FAILED: " + exception.Message;
                await AlertPopup.ShowAsync(
                    "FAIL" + Environment.NewLine + Environment.NewLine +
                        "Unable to use " + description + ":" + Environment.NewLine + Environment.NewLine + exception.Message,
                    "Test Device");
            }
            finally
            {
                // Dispose is non-blocking for serial ports (see StandardPort), so this is safe
                // on the UI thread even when the underlying device is dead. A failure here must not
                // escape: this runs fire-and-forget, where nothing could catch it.
                try { device.Dispose(); }
                catch (Exception exception) { logger.AddDebugMessage("Dispose after device test: " + exception.Message); }

                IsBusy = false;
            }
        }

        private async Task ExecuteAutoDetect()
        {
            if (SerialPort == null)
            {
                await AlertPopup.ShowAsync(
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
                    await AlertPopup.ShowAsync(
                        "Auto detect timed out on " + SerialPort?.PortName + "." + Environment.NewLine + Environment.NewLine +
                            "The port may be in use, or a connected device may not be responding.",
                        "Auto Detect");
                    return;
                }

                device = detectTask.Result;
                if (device == null)
                {
                    StatusText = "No compatible device found on " + SerialPort?.PortName + ".";
                    await AlertPopup.ShowAsync(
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
                await AlertPopup.ShowAsync(
                    "Found a " + deviceType + " device on " + SerialPort?.PortName + ".",
                    "Auto Detect");
            }
            catch (Exception exception)
            {
                logger.AddDebugMessage("Auto detect failed: " + exception.ToString());
                StatusText = "Auto detect failed: " + exception.Message;
                await AlertPopup.ShowAsync(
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

        private void ExecuteSelectSerial()
        {
            FillSerialDeviceList();
            _ = AddDiscoveredPortsAsync();
            DeviceCategory = "Serial";
        }

        private void ExecuteSelectJ2534()
        {
            _ = AddDiscoveredJ2534DevicesAsync();
            DeviceCategory = "J2534";
        }

        public async Task InitializeAsync()
        {
            FillSerialDeviceList();

            // Asynchronously run background discoveries with safe timeouts
            await AddDiscoveredPortsAsync();
            await AddDiscoveredJ2534DevicesAsync();

            // Set default category based on device discovery layout
            if (SerialDevices.Count > 1) // Count includes prompt
            {
                DeviceCategory = "Serial";
            }
            else if (J2534Devices.Count > 0)
            {
                DeviceCategory = "J2534";
            }
            else
            {
                DeviceCategory = "Serial";
                StatusText = "You don't seem to have any serial ports or J2534 devices.";
            }

            // Apply persistent user configurations
            if (_settingsService.Settings.SavedDeviceType.Equals(DeviceConfiguration.Constants.DeviceCategoryNone))
            {
                DeviceCategory = DeviceConfiguration.Constants.DeviceCategoryNone;
            }
            else if (_settingsService.Settings.SavedDeviceType.Equals("Serial") && SerialDevices.Count > 1)
            {
                DeviceCategory = "Serial";
            }
            else if (_settingsService.Settings.SavedDeviceType.Equals("J2534") && J2534Devices.Count > 0)
            {
                DeviceCategory = "J2534";
            }

            SerialPort = SerialPorts.FirstOrDefault(p => p.PortName == _settingsService.Settings.SavedSerialPort);
            SerialPortDeviceType = _settingsService.Settings.SavedSerialDevice;
            J2534DeviceType = _settingsService.Settings.SavedJ2534Device;
            Enable4xReadWrite = _settingsService.Settings.SavedDevice4xCommunicationEnabled;

            // The status already starts as "Ready.". Setting it again here would wipe the messages above
            // (a listing that timed out or failed, or no devices at all), which WinForms leaves showing.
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
                    string savedPort = _settingsService.Settings.SavedSerialPort;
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
                    string savedDevice = _settingsService.Settings.SavedJ2534Device;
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

        public async Task AutoDetectSerialAsync()
        {
            if (SerialPort == null)
            {
                if (ShowInfoAlertAsync != null)
                {
                    await ShowInfoAlertAsync("Choose a serial port first, then click Auto Detect to scan it.", "Auto Detect");
                }
                return;
            }

            IsBusy = true;
            StatusText = $"Scanning {SerialPort} for a compatible device...";
            Device? device = null;

            try
            {
                // Same native-Bluetooth routing as ExecuteAutoDetect above - this method duplicates it
                // and was previously missed, which let a Bluetooth-tagged port name reach StandardPort
                // directly and fail with "does not resolve to a valid serial port".
#if !ANDROID
                Task<Device?> detectTask = DesktopBluetoothPorts.AutoDetectSerialDevice(SerialPort!.PortName!, logger);
#else
                Task<Device?> detectTask = DeviceFactory.AutoDetectSerialDevice(SerialPort!.PortName!, logger);
#endif
                if (!await detectTask.AwaitWithTimeout(TimeSpan.FromSeconds(30)))
                {
                    StatusText = $"Auto detect timed out on {SerialPort}.";
                    if (ShowWarningAlertAsync != null)
                    {
                        await ShowWarningAlertAsync($"Auto detect timed out on {SerialPort}.{Environment.NewLine}{Environment.NewLine}The port may be in use, or a connected device may not be responding.", "Auto Detect");
                    }
                    return;
                }

                device = detectTask.Result;
                if (device == null)
                {
                    StatusText = $"No compatible device found on {SerialPort}.";
                    if (ShowInfoAlertAsync != null)
                    {
                        await ShowInfoAlertAsync($"No compatible devices found on {SerialPort}.", "Auto Detect");
                    }
                    return;
                }

                string detectedType = device.GetDeviceType();
                DeviceCategory = DeviceConfiguration.Constants.DeviceCategorySerial;
                SerialPortDeviceType = detectedType;

                StatusText = $"Found {detectedType} on {SerialPort}.";
                if (ShowInfoAlertAsync != null)
                {
                    await ShowInfoAlertAsync($"Found a {detectedType} device on {SerialPort}.", "Auto Detect");
                }
            }
            catch (Exception ex)
            {
                logger.AddDebugMessage("Auto detect failed: " + ex.ToString());
                StatusText = "Auto detect failed: " + ex.Message;
                if (ShowErrorAlertAsync != null)
                {
                    await ShowErrorAlertAsync($"Auto detect failed on {SerialPort}:{Environment.NewLine}{Environment.NewLine}{ex.Message}", "Auto Detect");
                }
            }
            finally
            {
                device?.Dispose();
                IsBusy = false;
            }
        }

        public async Task<bool> TestSelectedDeviceAsync()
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

                // Same native-Bluetooth routing as ExecuteTestSelectedDevice above - this method
                // duplicates it and was previously missed. It backs the Accept/OK button (via
                // TestSelectedDeviceAsync below), so missing this let a Bluetooth-tagged port name
                // reach StandardPort directly and fail with "does not resolve to a valid serial port".
#if !ANDROID
                device = await DesktopBluetoothPorts.CreateSerialDevice(SerialPort!.PortName!, SerialPortDeviceType, logger);
#else
                device = DeviceFactory.CreateSerialDevice(SerialPort!.PortName!, SerialPortDeviceType, logger);
#endif
                onPort = " on " + (SerialPort!.PortName! ?? "(no port)");
                target = (SerialPortDeviceType ?? "serial device") + onPort;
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
                if (ShowInfoAlertAsync != null)
                {
                    await ShowInfoAlertAsync("Choose a device to test first.", "Test Device");
                }
                return false;
            }

            if (device == null)
            {
                StatusText = $"Could not create {target}.";
                if (ShowErrorAlertAsync != null)
                {
                    await ShowErrorAlertAsync($"FAIL{Environment.NewLine}{Environment.NewLine}Could not create {target}.", "Test Device");
                }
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
                    if (ShowWarningAlertAsync != null)
                    {
                        await ShowWarningAlertAsync($"FAIL{Environment.NewLine}{Environment.NewLine}Timed out trying to use {description}.{Environment.NewLine}{Environment.NewLine}The port may be in use, or the device may not be responding.", "Test Device");
                    }
                }
                else if (initializeTask.Result)
                {
                    StatusText = $"{description} test OK.";
                    success = true;
                    SelectedDevice = device;

                    if (ShowInfoAlertAsync != null)
                    {
                        await ShowInfoAlertAsync($"OK{Environment.NewLine}{Environment.NewLine}{description} initialized successfully.", "Test Device");
                    }
                }
                else
                {
                    StatusText = $"{description} test FAILED.";
                    if (ShowErrorAlertAsync != null)
                    {
                        await ShowErrorAlertAsync($"FAIL{Environment.NewLine}{Environment.NewLine}Unable to initialize {description}.", "Test Device");
                    }
                }
            }
            catch (Exception ex)
            {
                StatusText = $"{description} test FAILED: {ex.Message}";
                if (ShowErrorAlertAsync != null)
                {
                    await ShowErrorAlertAsync($"FAIL{Environment.NewLine}{Environment.NewLine}Unable to use {description}:{Environment.NewLine}{Environment.NewLine}{ex.Message}", "Test Device");
                }
            }
            finally
            {
                IsBusy = false;
                // Only a successfully initialized device is kept open; any other outcome
                // (timeout, failure, exception) must dispose the device/port here, since
                // nothing else owns it in that case.
                if (!success)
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