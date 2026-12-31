using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcmHacking;
using PCMHammerAvalonia.Helpers;
using PCMHammerAvalonia.Models;
using PCMHammerAvalonia.Services;
using PCMHammerAvalonia.Views;
using PCMHammerAvalonia.Views.DialogBoxes;
using Application = Avalonia.Application;

namespace PCMHammerAvalonia.ViewModels;

public partial class MainWindowViewModel : ObservableObject
{
    #region Fields
    private readonly MainWindowLogger _logger;
    private readonly FileDialogService _fileDialogService;
    private readonly Window _parentWindow;
    private CancellationTokenSource? _cancellationTokenSource;
    // As WinForms' currentWriteType: what a write or verify is doing, so Cancel asks only when it matters.
    private WriteType _currentWriteType = WriteType.None;

    // A kernel operation's exit reboots the PCM; an unlock within ~10s of that reboot lands in the PCM's
    // power-on security window and the kernel upload is refused (7F 34), or the unlock reply is odd/short.
    // Track when the last operation finished so the next kernel op waits out the remainder of that settle
    // time (ported from the Linux CLI's 86147d78 "Wait 10 seconds before kernel operations").
    private DateTime _lastKernelOperationUtc = DateTime.MinValue;
    private const int PcmReadySeconds = 10;
    // As in WinForms, nothing but Cancel is available while an operation is running.
    private bool CanExecuteWhenIdle() => !IsOperationRunning;
    private bool CanSelectDevice() => !IsOperationRunning && !IsRestoringDevice;
    private bool CanReInitialize() => SelectedDevice is not null && !IsOperationRunning;
    private bool CanExecuteSelectedDevice() => SelectedDevice is not null && !IsOperationRunning;
    private bool CanCancel() => SelectedDevice is not null;
    private readonly SettingsService _settingsService;
    #endregion

    #region Properties
    [ObservableProperty]
    public partial PcmFlasher? PcmFlasher { get; set; }

    [ObservableProperty]
    public partial PcmReader? PcmReader { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ReInitializeDeviceCommand))]
    [NotifyCanExecuteChangedFor(nameof(ReadPCMCommand))]
    [NotifyCanExecuteChangedFor(nameof(VerifyPCMCommand))]
    [NotifyCanExecuteChangedFor(nameof(ChangeVINCommand))]
    [NotifyCanExecuteChangedFor(nameof(WriteParametersCommand))]
    [NotifyCanExecuteChangedFor(nameof(WriteOSCalibrationBootCommand))]
    [NotifyCanExecuteChangedFor(nameof(WriteFullFlashCloneCommand))]
    [NotifyCanExecuteChangedFor(nameof(BruteForceUnlockCommand))]
    [NotifyCanExecuteChangedFor(nameof(HaltRunningKernelCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearTroubleCodesCommand))]
    [NotifyCanExecuteChangedFor(nameof(OpenBusMonitorCommand))]
    [NotifyCanExecuteChangedFor(nameof(OpenDumpRamCommand))]
    [NotifyCanExecuteChangedFor(nameof(OpenCrankRelearnCommand))]
    [NotifyCanExecuteChangedFor(nameof(ReadPropertiesCommand))]
    [NotifyCanExecuteChangedFor(nameof(WritePCMCommand))]
    [NotifyCanExecuteChangedFor(nameof(CancelCurrentCommand))]
    [NotifyCanExecuteChangedFor(nameof(UserDefinedKeyCommand))]
    [NotifyCanExecuteChangedFor(nameof(RecoveryReadCommand))]
    [NotifyCanExecuteChangedFor(nameof(RecoveryWriteCommand))]
    public partial Device? SelectedDevice { get; set; }

    [ObservableProperty]
    public partial string LogText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string DebugLogText { get; set; } = string.Empty;

    // Bound two-way to the mobile DrawerPage.IsOpen: the hamburger toggles it, and the sidebar commands
    // set it false so the drawer closes when an action is chosen (desktop ignores it).
    [ObservableProperty]
    public partial bool IsDrawerOpen { get; set; }

    [ObservableProperty]
    public partial bool IsResultsCopiedFeedbackVisible { get; set; }

    [ObservableProperty]
    public partial bool IsDebugCopiedFeedbackVisible { get; set; }

    [ObservableProperty]
    public partial string StatusText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string RetryCountText { get; set; } = string.Empty;

    // Kilobits per second from PcmLibrary's TransferRateMeter; null when there is no transfer to show.
    [ObservableProperty]
    public partial double? TransferRate { get; set; }

    [ObservableProperty]
    public partial double ProgressPercent { get; set; } = 0.0;

    [ObservableProperty]
    public partial string TimeRemaining { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DeviceDescription))]
    public partial Vehicle? Vehicle { get; set; }

    // What the Device box shows, as in WinForms: the device once it is connected, "Connecting, please
    // wait..." while the saved device is reconnected, "Select another device." after a failure, else
    // "No interface selected".
    public string DeviceDescription =>
        IsRestoringDevice ? "Connecting, please wait..." :
        Vehicle != null ? Vehicle.DeviceDescription :
        _deviceFailed ? "Select another device." :
        "No interface selected";

    private bool _deviceFailed;

    private void SetDeviceFailed(bool failed)
    {
        _deviceFailed = failed;
        OnPropertyChanged(nameof(DeviceDescription));
    }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveResultsLogCommand))]
    [NotifyCanExecuteChangedFor(nameof(SaveDebugLogCommand))]
    [NotifyCanExecuteChangedFor(nameof(ExitCommand))]
    [NotifyCanExecuteChangedFor(nameof(SelectDeviceCommand))]
    [NotifyCanExecuteChangedFor(nameof(ReInitializeDeviceCommand))]
    [NotifyCanExecuteChangedFor(nameof(UserDefinedKeyCommand))]
    [NotifyCanExecuteChangedFor(nameof(SettingsCommand))]
    [NotifyCanExecuteChangedFor(nameof(TestFileChecksumsCommand))]
    [NotifyCanExecuteChangedFor(nameof(ReadPCMCommand))]
    [NotifyCanExecuteChangedFor(nameof(VerifyPCMCommand))]
    [NotifyCanExecuteChangedFor(nameof(ChangeVINCommand))]
    [NotifyCanExecuteChangedFor(nameof(WriteParametersCommand))]
    [NotifyCanExecuteChangedFor(nameof(WriteOSCalibrationBootCommand))]
    [NotifyCanExecuteChangedFor(nameof(WriteFullFlashCloneCommand))]
    [NotifyCanExecuteChangedFor(nameof(BruteForceUnlockCommand))]
    [NotifyCanExecuteChangedFor(nameof(HaltRunningKernelCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearTroubleCodesCommand))]
    [NotifyCanExecuteChangedFor(nameof(OpenBusMonitorCommand))]
    [NotifyCanExecuteChangedFor(nameof(OpenDumpRamCommand))]
    [NotifyCanExecuteChangedFor(nameof(OpenCrankRelearnCommand))]
    [NotifyCanExecuteChangedFor(nameof(ReadPropertiesCommand))]
    [NotifyCanExecuteChangedFor(nameof(WritePCMCommand))]
    [NotifyCanExecuteChangedFor(nameof(RecoveryReadCommand))]
    [NotifyCanExecuteChangedFor(nameof(RecoveryWriteCommand))]
    public partial bool IsOperationRunning { get; set; }

    // Keeps the device awake for the length of an operation: PcmLibrary's AwayMode holds off sleep on
    // Windows and Linux, and on Android the activity's AwayMode.PlatformHold keeps the screen on and runs a
    // foreground service, so a backgrounded app is not suspended part-way through a write.
    private AwayMode? _awayMode;

    // As WinForms' EnableUserInput (MainForm.cs:1270): returning to the interactive state resets the
    // status bar, so a stage that aborts part-way does not leave its text stuck there.
    partial void OnIsOperationRunningChanged(bool value)
    {
        if (value)
        {
            _awayMode ??= new AwayMode(_logger);
        }
        else
        {
            _awayMode?.Dispose();
            _awayMode = null;
            _logger.StatusUpdateReset();
        }
    }

    // Set while the saved device is reconnected at start-up. Select Device waits for it, or the picker
    // would open the same port while the reconnect still holds it.
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SelectDeviceCommand))]
    [NotifyPropertyChangedFor(nameof(DeviceDescription))]
    public partial bool IsRestoringDevice { get; set; }

    #endregion

    #region Commands
    [RelayCommand]
    public async Task CopyLog(string logText)
    {
        if (string.IsNullOrEmpty(logText)) return;

        // The desktop window has the clipboard; on the phone (no window) it belongs to the view's top level.
        IClipboard? clipboard = Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
            ? desktop.MainWindow?.Clipboard
            : TopLevel.GetTopLevel(Views.MainView.Current)?.Clipboard;
        if (clipboard != null)
        {
            // Plain text: a link's address goes after its line.
            await clipboard.SetTextAsync(PcmHacking.LogText.ToPlainText(logText));
        }

        // Trigger visual feedback
        if (logText == LogText)
            IsResultsCopiedFeedbackVisible = true;
        else if (logText == DebugLogText)
            IsDebugCopiedFeedbackVisible = true;

        // Wait 1 second, then hide the feedback
        await Task.Delay(1000);

        if (logText == LogText)
            IsResultsCopiedFeedbackVisible = false;
        else if (logText == DebugLogText)
            IsDebugCopiedFeedbackVisible = false;
    }

    #region Commands (File Menu)
    [RelayCommand(CanExecute = nameof(CanExecuteWhenIdle))]
    public async Task SaveResultsLog() => await SaveLogFileAsync("UserLog", LogText);

    [RelayCommand(CanExecute = nameof(CanExecuteWhenIdle))]
    public async Task SaveDebugLog() => await SaveLogFileAsync("DebugLog", DebugLogText);

    [RelayCommand(CanExecute = nameof(CanExecuteWhenIdle))]
    public static void Exit()
    {
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.Shutdown();
    }
    #endregion

    #region Commands (Tools Menu & Operations)
    [RelayCommand(CanExecute = nameof(CanExecuteSelectedDevice))]
    public async Task ReadPCM()
    {
        IsDrawerOpen = false;

        // As in WinForms, ask first which PCM type to read: Auto uses the OSID query, anything else forces that type.
        PcmType? choice = await Services.PcmReader.ChoosePcmTypeAsync(
            "Auto uses the OSID query. Choose a type to force it.", includeAuto: true);
        if (choice == null)
        {
            return;
        }

        await ExecuteReadPCMAsync(choice == PcmType.Undefined, choice.Value);
    }

    [RelayCommand(CanExecute = nameof(CanExecuteSelectedDevice))]
    public async Task VerifyPCM()
    {
        IsDrawerOpen = false;
        await ExecuteVerificationAsync();
    }

    [RelayCommand(CanExecute = nameof(CanExecuteSelectedDevice))]
    public async Task ChangeVIN() => await ExecuteChangeVINAsync();

    [RelayCommand(CanExecute = nameof(CanExecuteSelectedDevice))]
    public async Task WriteParameters() => await ExecuteWritePCMAsyncWithDialog(WriteType.Parameters);

    [RelayCommand(CanExecute = nameof(CanExecuteSelectedDevice))]
    public async Task WriteOSCalibrationBoot() => await ExecuteWritePCMAsyncWithDialog(WriteType.OsPlusCalibrationPlusBoot);

    [RelayCommand(CanExecute = nameof(CanExecuteSelectedDevice))]
    public async Task WriteFullFlashClone() => await ExecuteWritePCMAsyncWithDialog(WriteType.Full);

    [RelayCommand(CanExecute = nameof(CanExecuteWhenIdle))]
    public async Task TestFileChecksums() => await TestFileChecksumsAsync();

    [RelayCommand(CanExecute = nameof(CanExecuteSelectedDevice))]
    public async Task BruteForceUnlock()
    {
        if (Vehicle == null) return;

        StatusText = "Brute Force Unlocking...";

        bool? result;
#if ANDROID
        // Android has no Window to open, so the dialog is an overlay on the main view.
        IsDrawerOpen = false;
        var viewModel = new BruteForceViewModel(Vehicle, _logger);
        var dialog = new FluentAvalonia.UI.Controls.FAContentDialog
        {
            Title = "Brute Force Unlock",
            Content = new Views.DialogBoxes.BruteForceView { DataContext = viewModel },
        };
        viewModel.RequestClose += () => dialog.Hide();

        // Same as the desktop window: closing while it runs stops the search first.
        dialog.Closing += (_, e) =>
        {
            if (viewModel.BruteForceRunning)
            {
                e.Cancel = true;
                viewModel.StopBruteForceCommand.Execute(null);
                viewModel.StatusText = "Stopping...";
            }
        };

        TopLevel? topLevel = Views.MainView.Current is { } view ? TopLevel.GetTopLevel(view) : null;
        if (topLevel != null) await dialog.ShowAsync(topLevel);
        else await dialog.ShowAsync();
        result = true;
#else
        Window? owner = null;
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            owner = desktop.MainWindow;

        var dialog = new BruteForceDialogBox(vehicle: Vehicle, logger: _logger);

        // Pass 'this' (the current parent window) to make it modal
        result = await dialog.ShowDialog<bool?>(owner!);
#endif
        StatusText = result == true ? "Brute Force Unlock Completed." : string.Empty;
    }

    [RelayCommand(CanExecute = nameof(CanExecuteSelectedDevice))]
    public async Task HaltRunningKernel()
    {
        if (Vehicle == null) return;
        if (IsOperationRunning) return;

        StatusText = "Sending Exit Kernel command...";
        _logger.AddUserMessage("Attempting to exit PCM flash kernel mode...");

        try
        {
            // Lock out the buttons and UI elements automatically via commanding interlocks
            IsOperationRunning = true;
            _cancellationTokenSource = new CancellationTokenSource();

            // Offload the low-level bus routine completely down to the Task Pool worker thread
            await Task.Run(async () =>
            {
                return await Vehicle.ExitKernel(
                    kernelRunning: true,
                    recoveryMode: false,
                    cancellationToken: _cancellationTokenSource.Token,
                    unused: null
                );
            });

            _logger.AddUserMessage("Exit Kernel command dispatched successfully.");
            StatusText = "PCM Reset Completed.";
        }
        catch (Exception ex)
        {
            _logger.AddUserMessage($"Failed to exit kernel: {ex.Message}");
            _logger.AddDebugMessage(ex.ToString());
            StatusText = "Reset failed.";
        }
        finally
        {
            // Smoothly unlock UI thread control
            IsOperationRunning = false;
            _cancellationTokenSource?.Dispose();
            _cancellationTokenSource = null;
        }
    }

    /// <summary>
    /// Clears the PCM's trouble codes (ports the Uno "Reset Codes" action). Same call the other UIs use;
    /// it does not touch flash.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanExecuteSelectedDevice))]
    public async Task ClearTroubleCodes()
    {
        if (Vehicle == null) return;
        if (IsOperationRunning) return;

        IsDrawerOpen = false;
        StatusText = "Clearing trouble codes...";

        try
        {
            IsOperationRunning = true;
            await Task.Run(async () =>
            {
                // A kernel left running would swallow the request, so leave it first, as Uno does.
                await Vehicle.ExitKernel();
                await Vehicle.ClearTroubleCodes();
            });

            StatusText = "Trouble codes cleared.";
        }
        catch (Exception ex)
        {
            _logger.AddUserMessage("Exception while clearing trouble codes.");
            _logger.AddDebugMessage(ex.ToString());
            StatusText = "Clearing trouble codes failed.";
        }
        finally
        {
            IsOperationRunning = false;
        }
    }

    /// <summary>
    /// Opens the passive bus monitor (ports the Uno Bus Monitor page). It only listens; nothing is sent
    /// to the PCM. The window is modal, so no other operation can use the device while it is open.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanExecuteSelectedDevice))]
    public async Task OpenBusMonitor()
    {
        if (Vehicle == null) return;
        if (IsOperationRunning) return;

        IsDrawerOpen = false;
        StatusText = "Bus Monitor";

        try
        {
            IsOperationRunning = true;
#if ANDROID
            var viewModel = new BusMonitorViewModel(Vehicle, _logger);
            var dialog = new FluentAvalonia.UI.Controls.FAContentDialog
            {
                Title = "Bus Monitor",
                Content = new Views.DialogBoxes.BusMonitorView { DataContext = viewModel },
                CloseButtonText = "Close",
            };

            TopLevel? topLevel = Views.MainView.Current is { } view ? TopLevel.GetTopLevel(view) : null;
            if (topLevel != null) await dialog.ShowAsync(topLevel);
            else await dialog.ShowAsync();

            // Closing the dialog must end the capture so the device is released.
            viewModel.Stop();
#else
            Window? owner = null;
            if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
                owner = desktop.MainWindow;

            var dialog = new BusMonitorDialogBox(Vehicle, _logger, (name, text) => SaveLogFileAsync(name, text));
            await dialog.ShowDialog<bool?>(owner!);
#endif
        }
        finally
        {
            IsOperationRunning = false;
        }
    }

    /// <summary>
    /// Opens Dump RAM (ports the Uno Dump RAM page). It reads the PCM's RAM into a file and never writes
    /// to the PCM. The window is modal, so no other operation can use the device while it is open.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanExecuteSelectedDevice))]
    public async Task OpenDumpRam()
    {
        if (Vehicle == null) return;
        if (IsOperationRunning) return;

        IsDrawerOpen = false;
        StatusText = "Dump RAM";

        try
        {
            IsOperationRunning = true;
#if ANDROID
            var viewModel = new DumpRamViewModel(Vehicle, _logger, _fileDialogService);
            var dialog = new FluentAvalonia.UI.Controls.FAContentDialog
            {
                Title = "Dump RAM",
                Content = new Views.DialogBoxes.DumpRamView { DataContext = viewModel },
                CloseButtonText = "Close",
            };

            TopLevel? topLevel = Views.MainView.Current is { } view ? TopLevel.GetTopLevel(view) : null;
            if (topLevel != null) await dialog.ShowAsync(topLevel);
            else await dialog.ShowAsync();

            // Closing the dialog must stop any dump still running so the device is released.
            viewModel.Stop();
#else
            Window? owner = null;
            if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
                owner = desktop.MainWindow;

            var dialog = new DumpRamDialogBox(Vehicle, _logger, _fileDialogService);
            await dialog.ShowDialog<bool?>(owner!);
#endif
        }
        finally
        {
            IsOperationRunning = false;
        }
    }

    /// <summary>
    /// Opens Crank Relearn (ports the Uno Crank Relearn page). It reads the entry conditions from the
    /// PCM and, only when the user presses Start, sends the relearn request. It does not touch flash.
    /// The window is modal, so no other operation can use the device while it is open.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanExecuteSelectedDevice))]
    public async Task OpenCrankRelearn()
    {
        if (Vehicle == null) return;
        if (IsOperationRunning) return;

        IsDrawerOpen = false;
        StatusText = "Crank Relearn";

        try
        {
            IsOperationRunning = true;
#if ANDROID
            var viewModel = new CrankRelearnViewModel(Vehicle, _logger);
            var dialog = new FluentAvalonia.UI.Controls.FAContentDialog
            {
                Title = "Crank Relearn",
                Content = new Views.DialogBoxes.CrankRelearnView { DataContext = viewModel },
                CloseButtonText = "Close",
            };

            TopLevel? topLevel = Views.MainView.Current is { } view ? TopLevel.GetTopLevel(view) : null;
            if (topLevel != null) await dialog.ShowAsync(topLevel);
            else await dialog.ShowAsync();

            // Closing the dialog must stop polling the PCM so the device is released.
            viewModel.Stop();
#else
            Window? owner = null;
            if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
                owner = desktop.MainWindow;

            var dialog = new CrankRelearnDialogBox(Vehicle, _logger);
            await dialog.ShowDialog<bool?>(owner!);
#endif
        }
        finally
        {
            IsOperationRunning = false;
        }
    }
    #endregion

    #region Commands (Options Menu)
    // A toggle, as in WinForms: choosing it asks for a key, choosing it again removes the key.
    [RelayCommand(CanExecute = nameof(CanExecuteSelectedDevice))]
    public async Task UserDefinedKey()
    {
        IsDrawerOpen = false;
        if (Vehicle == null) return;

        if (IsUserDefinedKeySet)
        {
            Vehicle.UserDefinedKey = -1;
            StatusText = string.Empty;
        }
        else
        {
            UInt16? key = await PromptForUserDefinedKeyAsync();
            if (key.HasValue)
            {
                Vehicle.UserDefinedKey = key.Value;
            }

            StatusText = key.HasValue ? "User-defined key set." : string.Empty;
        }

        // Raised even when nothing changed: the menu item has already toggled its own check mark.
        OnPropertyChanged(nameof(IsUserDefinedKeySet));
    }

    public bool IsUserDefinedKeySet => Vehicle is { UserDefinedKey: >= 0 };

    private static async Task<UInt16?> PromptForUserDefinedKeyAsync()
    {
        var viewModel = new UserDefinedKeyViewModel();
#if ANDROID
        var content = new Views.DialogBoxes.UserDefinedKeyView { DataContext = viewModel };
        var dialog = new FluentAvalonia.UI.Controls.FAContentDialog
        {
            Title = "User Defined Key",
            Content = content,
        };

        bool accepted = false;
        viewModel.RequestClose += success =>
        {
            accepted = success;
            dialog.Hide();
        };

        TopLevel? topLevel = Views.MainView.Current is { } view ? TopLevel.GetTopLevel(view) : null;
        if (topLevel != null)
        {
            await dialog.ShowAsync(topLevel);
        }
        else
        {
            await dialog.ShowAsync();
        }
#else
        Window? owner = null;
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            owner = desktop.MainWindow;

        var dialog = new UserDefinedKeyDialogBox(viewModel);
        bool accepted = await dialog.ShowDialog<bool?>(owner!) == true;
#endif
        return accepted ? viewModel.Key : null;
    }

    /// <summary>
    /// Shows the seed the PCM returned and asks for the externally-computed key (E92 and similar), as in WinForms.
    /// The library calls this from the worker thread that is running the operation, so it waits there while the
    /// dialog is up on the UI thread. Returns the key, or null if the user cancelled. Cancelling the operation closes
    /// the prompt, so the Cancel button is not stuck behind it.
    /// </summary>
    private byte[]? PromptForSecurityKey(PcmType pcmType, byte[] seed, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return null;
        }

        if (Dispatcher.UIThread.CheckAccess())
        {
            // Waiting for the dialog here would stop the dialog from ever being answered.
            _logger.AddDebugMessage("The security key prompt was requested on the UI thread, so it was skipped.");
            return null;
        }

        byte[]? key = Dispatcher.UIThread
            .InvokeAsync(() => PromptForSecurityKeyAsync(pcmType, seed, cancellationToken))
            .GetAwaiter()
            .GetResult();
        return cancellationToken.IsCancellationRequested ? null : key;
    }

    private static async Task<byte[]?> PromptForSecurityKeyAsync(PcmType pcmType, byte[] seed, CancellationToken cancellationToken)
    {
        var viewModel = new SecurityKeyViewModel(pcmType, seed);
#if ANDROID
        var dialog = new FluentAvalonia.UI.Controls.FAContentDialog
        {
            Title = viewModel.Title,
            Content = new Views.DialogBoxes.SecurityKeyView { DataContext = viewModel },
        };

        bool accepted = false;
        viewModel.RequestClose += success =>
        {
            accepted = success;
            dialog.Hide();
        };

        using (cancellationToken.Register(() => Dispatcher.UIThread.Post(dialog.Hide)))
        {
            TopLevel? topLevel = Views.MainView.Current is { } view ? TopLevel.GetTopLevel(view) : null;
            if (topLevel != null)
            {
                await dialog.ShowAsync(topLevel);
            }
            else
            {
                await dialog.ShowAsync();
            }
        }
#else
        Window? owner = null;
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            owner = desktop.MainWindow;

        var dialog = new SecurityKeyDialogBox(viewModel);
        bool accepted;
        using (cancellationToken.Register(() => Dispatcher.UIThread.Post(() => dialog.Close(false))))
        {
            accepted = await dialog.ShowDialog<bool?>(owner!) == true;
        }
#endif
        return accepted ? viewModel.KeyBytes : null;
    }

    [RelayCommand(CanExecute = nameof(CanExecuteWhenIdle))]
    public async Task Settings()
    {
#if ANDROID
        // No windows on Android, so Settings is an in-page dialog. It holds only the session options (force write,
        // cross flashing); the folder and save-on-exit settings are desktop settings.
        var settingsViewModel = new SettingsViewModel(_fileDialogService, _settingsService, _logger);
        var dialog = new FluentAvalonia.UI.Controls.FAContentDialog
        {
            Title = "Settings",
            Content = new Views.DialogBoxes.AdvancedSettingsView { DataContext = settingsViewModel },
            CloseButtonText = "Close",
        };

        TopLevel? topLevel = Views.MainView.Current is { } view ? TopLevel.GetTopLevel(view) : null;
        if (topLevel != null)
        {
            await dialog.ShowAsync(topLevel);
        }
        else
        {
            await dialog.ShowAsync();
        }

        StatusText = string.Empty;
#else
        Window? owner = null;
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            owner = desktop.MainWindow;

        var dialog = new SettingsWindow(_fileDialogService, _settingsService, _logger);

        // Pass 'this' (the current parent window) to make it modal
        bool? result = await dialog.ShowDialog<bool?>(owner!);
        StatusText = result == true ? "Settings updated." : string.Empty;
#endif
    }
    #endregion

    #region Commands (Device & Operations Sidebar)
    [RelayCommand(CanExecute = nameof(CanSelectDevice))]
    public async Task SelectDevice()
    {
        IsDrawerOpen = false;

        // Releasing the interface in the middle of an operation would cut it off, and the start-up
        // reconnect still holds the port.
        if (IsOperationRunning || IsRestoringDevice)
            return;

        // As in WinForms, free the port before the picker so that its Test and OK can open it.
        bool hadDevice = Vehicle != null;
        bool enable4x = Vehicle?.Enable4xReadWrite ?? false;
        ReleaseVehicle();

        try
        {
#if ANDROID
            // Android is single-view: there is no Window to own a modal dialog, so host the picker
            // content in a ContentDialog overlay on the mobile view's TopLevel instead.
            await SelectDeviceAndroidAsync();
            return;
#else
            Window? owner = null;
            if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
                owner = desktop.MainWindow;

            var dialog = new DevicePickerDialogBox(_logger, _settingsService);

            StatusText = "Selecting Device...";

            // Pass 'this' (the current parent window) to make it modal
            bool? result = await dialog.ShowDialog<bool?>(owner!);

            if (result == true)
            {
                Device? workingDevice = dialog.SelectedDevice;
                bool enable4xReadWrite = dialog.Enable4xReadWrite;

                if (workingDevice != null)
                {
                    // Pass the device directly into shared configuration helper
                    InitializeDeviceAndVehicle(workingDevice, enable4xReadWrite);
                }
                else if (_settingsService.Settings.SavedDeviceType == DeviceConfiguration.Constants.DeviceCategoryNone)
                {
                    // "None" is a choice: stay disconnected.
                    _logger.AddDebugMessage("No interface selected.");
                }
                else
                {
                    _logger.AddDebugMessage("Dialog returned OK, but no valid device data was stored.");
                }
                StatusText = string.Empty;
            }
            else
            {
                StatusText = string.Empty;
            }
#endif
        }
        catch (Exception ex)
        {
            _logger.AddDebugMessage($"SelectDevice failed: {ex}");
            StatusText = $"Error selecting device: {ex.Message}";
        }
        finally
        {
            // Closing the picker without choosing must not leave the user disconnected.
            if (hadDevice && Vehicle == null)
            {
                await ReconnectSavedDeviceAsync(enable4x);
            }
        }
    }

#if ANDROID
    // Mobile device picker: the same DevicePickerViewModel + DevicePickerView content the desktop
    // Window hosts, shown in a FluentAvalonia ContentDialog over the view's TopLevel. The view model's
    // RequestAcceptAndClose / RequestClose events close the overlay; on accept its SelectedDevice is used.
    private async Task SelectDeviceAndroidAsync()
    {
        var pickerViewModel = new DevicePickerViewModel(_logger, _settingsService);
        var content = new Views.DialogBoxes.DevicePickerView { DataContext = pickerViewModel };
        var dialog = new FluentAvalonia.UI.Controls.FAContentDialog
        {
            Title = "Select Device",
            Content = content,
        };

        bool accepted = false;
        pickerViewModel.RequestClose += () => dialog.Hide();
        pickerViewModel.RequestAcceptAndClose += () =>
        {
            accepted = true;
            dialog.Hide();
        };

        StatusText = "Selecting Device...";

        // Discover devices (paired Bluetooth adapters) once the dialog is up.
        _ = pickerViewModel.InitializeAsync();

        TopLevel? topLevel = Views.MainView.Current is { } view ? TopLevel.GetTopLevel(view) : null;
        if (topLevel != null)
        {
            await dialog.ShowAsync(topLevel);
        }
        else
        {
            await dialog.ShowAsync();
        }

        if (accepted && pickerViewModel.SelectedDevice != null)
        {
            InitializeDeviceAndVehicle(pickerViewModel.SelectedDevice, pickerViewModel.Enable4xReadWrite);
        }

        StatusText = string.Empty;
    }
#endif

    [RelayCommand(CanExecute = nameof(CanReInitialize))]
    public async Task ReInitializeDevice()
    {
        if (IsOperationRunning)
            return;

        if (SelectedDevice == null || Vehicle == null)
        {
            _logger.AddUserMessage("Cannot re-initialize: No device has been selected yet.");
            return;
        }

        StatusText = "Re-initializing device communication...";
        _logger.AddDebugMessage(message: $"Re-initializing link to: {SelectedDevice.GetDeviceType()}");

        await ConnectCurrentDeviceAsync();

        StatusText = string.Empty;
    }

    [RelayCommand(CanExecute = nameof(CanExecuteSelectedDevice))]
    public async Task ReadProperties()
    {
        IsDrawerOpen = false;
        StatusText = "Identifying PCM...";
        if (Vehicle == null) return;
        try
        {
            IsOperationRunning = true;
            await Task.Run(async () =>
            {
                // One shared flow detects the bus (VPW or CAN) and reads the identification; the UI
                // only logs what it returns. This keeps Avalonia in step with WinForms and the library.
                PcmIdentity? identity = await Vehicle.ReadIdentity(CancellationToken.None);
                if (identity == null)
                {
                    _logger.AddUserMessage("No PCM detected.");
                    return;
                }

                foreach (string line in identity.Lines)
                {
                    _logger.AddUserMessage(line);
                }
            });
        }
        catch (Exception exception)
        {
            _logger.AddUserMessage(exception.Message);
            _logger.AddDebugMessage(exception.ToString());
        }
        finally
        {
            IsOperationRunning = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanExecuteSelectedDevice))]
    public async Task WritePCM()
    {
        IsDrawerOpen = false;
        await ExecuteWritePCMAsyncWithDialog(WritePlan.DefaultWriteType());
    }

    [RelayCommand(CanExecute = nameof(CanCancel))]
    public async Task CancelCurrent()
    {
        // As in WinForms, only a real write or a verify gets the warning; a read or a test write does not.
        if (_currentWriteType != WriteType.None && _currentWriteType != WriteType.TestWrite)
        {
            string warningMessage = "Canceling now could make your PCM unusable." + Environment.NewLine +
                                "Are you sure you want to take that risk?";
            bool proceedWithCancel = await PcmFlasher.PromptForYesNo(warningMessage, "PCM Hammer");

            if (!proceedWithCancel)
            {
                _logger.AddUserMessage("Cancellation aborted by user. Continuing operation...");
                return;
            }
        }

        _logger.AddUserMessage("Cancel button clicked. Signaling background tasks to stop...");
        _cancellationTokenSource?.Cancel();
    }
    #endregion

    #endregion

    public MainWindowViewModel(MainWindow parentWindow)
    {
        _parentWindow = parentWindow;
        _logger = new MainWindowLogger(this);
        _settingsService = new SettingsService();
        _fileDialogService = new FileDialogService(_settingsService);
        _logger.ProgressBarUpdated += (percent, visible) =>
        {
            // No need to hop onto the UI thread to update properties, we're already there.
            ProgressPercent = percent * 100;
        };
        AddInitialLogMessages();
        ApplyCommandLine(CommandLineOptions.Current);

        // As in WinForms, a log folder that is not set, or no longer exists, becomes Documents.
        string logDirectory = _settingsService.Settings.LogDirectory;
        if (string.IsNullOrWhiteSpace(logDirectory) || !Directory.Exists(logDirectory))
        {
            _settingsService.Settings.LogDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            _settingsService.SaveSettings();
        }

        ReconnectSavedDeviceAtStart();
    }

    // As in WinForms, the device chosen last time is used again at every start.
    // "None" was chosen on purpose: stay disconnected, with no attempt and no "select another device".
    private void ReconnectSavedDeviceAtStart()
    {
        if (!string.IsNullOrEmpty(_settingsService.Settings.SavedDeviceType)
            && _settingsService.Settings.SavedDeviceType != DeviceConfiguration.Constants.DeviceCategoryNone)
            _ = TrySilentDeviceConnectionAsync();
    }

    // The command-line options, as in WinForms: --version writes the name and version to the standard output (which is
    // seen when it is redirected, since this is a windowed program) and the program carries on, and -r forgets the saved
    // device before the start-up reconnect looks at it. This runs before that reconnect, so it takes effect.
    private void ApplyCommandLine(CommandLineOptions options)
    {
        if (options.ShowVersion)
        {
            Console.WriteLine(AppInfo.GetNameAndVersion("PCM Hammer", Generated.BuildTime));
        }

        if (options.ResetDeviceConfiguration)
        {
            AppSettings settings = _settingsService.Settings;
            settings.SavedDeviceType = string.Empty;
            settings.SavedSerialPort = string.Empty;
            settings.SavedSerialDevice = string.Empty;
            settings.SavedJ2534Device = string.Empty;
            _settingsService.SaveSettings();
            _logger.AddUserMessage("Device configuration reset (-r).");
        }

        if (options.WriteCalibrationRequested)
        {
            // WinForms starts a calibration write straight away. That is not done here yet, and the user is told, so
            // the option is not silently ignored.
            _logger.AddUserMessage("--writecalibration is not supported in this version. Nothing was written.");
        }
    }

    /// <summary>
    /// Parameterless constructor used by the Avalonia XAML Designer and by the mobile (single-view)
    /// host, which has no owning Window. It wires the logger and services the same way as the desktop
    /// constructor (so Results/Debug output flows), minus the Window-dependent startup. The phone
    /// reconnects the saved device as the desktop does; the designer must not touch hardware.
    /// </summary>
    public MainWindowViewModel()
    {
        _parentWindow = null!;
        _logger = new MainWindowLogger(this);
        _settingsService = new SettingsService();
        _fileDialogService = new FileDialogService(_settingsService);
        _logger.ProgressBarUpdated += (percent, visible) =>
        {
            ProgressPercent = percent * 100;
        };
        AddInitialLogMessages();

        if (!Avalonia.Controls.Design.IsDesignMode)
        {
            ReconnectSavedDeviceAtStart();
        }
    }

    // The saved settings, for the window to put itself back where it was and to remember where it is.
    public Models.AppSettings PersistedSettings => _settingsService.Settings;

    public void SavePersistedSettings() => _settingsService.SaveSettings();

    public async Task HandleApplicationShutdownAsync()
    {
        var tasks = new List<Task>();

        if (_settingsService.Settings.SaveResultsLogOnExit && SaveResultsLogCommand.CanExecute(null))
            tasks.Add(SaveLogFileAsync("UserLog", LogText, silent: true));

        if (_settingsService.Settings.SaveDebugLogOnExit && SaveDebugLogCommand.CanExecute(null))
            tasks.Add(SaveLogFileAsync("DebugLog", DebugLogText, silent: true));

        if (tasks.Count > 0)
        {
            try
            {
                await Task.WhenAll(tasks);
            }
            catch (Exception)
            {
                _logger.AddDebugMessage("One or more log save operations failed during application shutdown.");
            }
        }
    }

    #region Command Execution Methods
    private async Task ExecuteReadPCMAsync(bool useAutoPcmType, PcmType selectedPcmType)
    {
        if (Vehicle == null || PcmReader == null || IsOperationRunning)
            return;

        StatusText = "Preparing for Read...";

#if ANDROID
        // On Android the save picker hands back a content:// destination with no local file path, so
        // read into a private temp file first and then stream it into the user's chosen location.
        // Suggest the name without an extension: Android's save dialog appends the picker's default
        // extension itself, so including ".bin" here would produce a doubled "...bin.bin".
        Avalonia.Platform.Storage.IStorageFile? destination =
            await _fileDialogService.PickBinSaveFileAsync($"PCM_Read_{DateTime.Now:yyyyMMdd_HHmmss}");

        if (destination == null)
        {
            _logger.AddUserMessage("Read operation canceled by user (no file selected).");
            StatusText = string.Empty;
            return;
        }

        string tempPath = Path.Combine(Path.GetTempPath(), $"pcm_read_{Guid.NewGuid():N}.bin");
        bool saved = false;
        bool destinationRemoved = false;
        try
        {
            bool success = await RunReadAsync(tempPath, useAutoPcmType, selectedPcmType);

            if (success && File.Exists(tempPath))
            {
                StatusText = "Saving file...";

                // The read took minutes and cannot be repeated cheaply, so when the copy fails keep the
                // temp file and ask for another place, as WinForms asks again when a read cannot be saved.
                while (true)
                {
                    try
                    {
                        await using var source = File.OpenRead(tempPath);
                        await using var target = await destination.OpenWriteAsync();
                        await source.CopyToAsync(target);
                        break;
                    }
                    catch (Exception ex)
                    {
                        _logger.AddUserMessage($"Failed to save read file: {ex.Message}");

                        // That file is empty or half written, so it goes whether or not another place is chosen.
                        await DeleteUnsavedReadFileAsync(destination);
                        destinationRemoved = true;
                        bool again = await PcmFlasher.PromptForYesNo(
                            "The read could not be saved: " + ex.Message + Environment.NewLine +
                            "Do you want to choose another place to save it?",
                            "PCM Hammer");
                        if (!again)
                        {
                            throw;
                        }

                        var other = await _fileDialogService.PickBinSaveFileAsync($"PCM_Read_{DateTime.Now:yyyyMMdd_HHmmss}");
                        if (other == null)
                        {
                            throw;
                        }

                        destination = other;
                        destinationRemoved = false;
                    }
                }

                saved = true;
                _logger.AddUserMessage($"Saved read to: {destination.Name}");
            }
        }
        catch (Exception ex)
        {
            _logger.AddUserMessage($"Failed to save read file: {ex.Message}");
            StatusText = "Error occurred.";
        }
        finally
        {
            // The picker creates the file as soon as a place is chosen, before the read starts, so a read
            // that fails or is cancelled would otherwise leave an empty file in the user's folder. (A save
            // picker on Android always creates a new document, so this never removes one the user had.)
            if (!saved && !destinationRemoved)
            {
                await DeleteUnsavedReadFileAsync(destination);
            }

            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { /* best effort cleanup */ }
        }
#else
        // Await the dialog directly on the UI thread to prevent deadlocks
        string? selectedFilePath = await _fileDialogService.SaveBinFileDialog();

        if (string.IsNullOrWhiteSpace(selectedFilePath))
        {
            _logger.AddUserMessage("Read operation canceled by user (no file selected).");
            StatusText = string.Empty;
            return;
        }

        await RunReadAsync(selectedFilePath, useAutoPcmType, selectedPcmType);
#endif
    }

#if ANDROID
    // Removes a read destination the read never reached. Best effort: a file that cannot be removed is
    // only an empty file left behind, which is no reason to report the read itself as failing.
    private async Task DeleteUnsavedReadFileAsync(Avalonia.Platform.Storage.IStorageFile file)
    {
        // The name is looked up from the document, so it has to be taken before the document is gone.
        string name = file.Name;
        try
        {
            await file.DeleteAsync();
            _logger.AddDebugMessage($"Removed {name}, which the read did not reach.");
        }
        catch (Exception ex)
        {
            _logger.AddDebugMessage($"Could not remove {name}, which the read did not reach: {ex.Message}");
        }
    }
#endif

    // Core read loop shared by desktop (writes straight to the chosen path) and Android (writes to a
    // temp path that is then streamed into the content:// destination). Returns whether the read
    // completed successfully.
    // Waits out the remainder of the PCM settle time since the last kernel operation. The previous op's
    // kernel exit reboots the PCM; starting the next op too soon gets a refused kernel upload (7F 34). A
    // first op, or one after the PCM has sat past the window, does not wait. Proven on a bench P01: gaps
    // of 10s+ always worked, ~2s was refused (ported from the Linux CLI's 86147d78).
    private async Task WaitForPcmReadyAsync()
    {
        double remaining = PcmReadySeconds - (DateTime.UtcNow - _lastKernelOperationUtc).TotalSeconds;
        if (remaining <= 0)
        {
            return;
        }

        _logger.AddUserMessage($"Waiting {Math.Ceiling(remaining):0} seconds for the PCM to be ready after the previous operation...");
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(remaining), _cancellationTokenSource?.Token ?? CancellationToken.None);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task<bool> RunReadAsync(string path, bool useAutoPcmType, PcmType selectedPcmType)
    {
        bool success = false;
        try
        {
            IsOperationRunning = true;
            _cancellationTokenSource = new CancellationTokenSource();

            await WaitForPcmReadyAsync();

            StatusText = "Reading PCM Contents...";

            // On a worker thread: J2534 reads block, and on the UI thread they froze the window for
            // the whole read. The reader's prompts come back to the UI thread themselves.
            PcmReader reader = PcmReader!;
            CancellationToken token = _cancellationTokenSource.Token;
            success = await Task.Run(() => reader.ReadPcmAsync(
                path,
                useAutoPcmType,
                selectedPcmType,
                token));

            StatusText = success ? "Read Completed Successfully!" : "Read Failed.";
            if (success) RememberConnectionVerified();
        }
        catch (OperationCanceledException)
        {
            _logger.AddUserMessage("Read operation canceled by user.");
            StatusText = "Canceled";
        }
        catch (Exception ex)
        {
            _logger.AddUserMessage($"Critical error during read: {ex.Message}");
            StatusText = "Error occurred.";
        }
        finally
        {
            _lastKernelOperationUtc = DateTime.UtcNow;
            IsOperationRunning = false;
            _cancellationTokenSource?.Dispose();
            _cancellationTokenSource = null;
        }
        return success;
    }
    private async Task ExecuteReadPCMAsyncWithDialog()
    {
        var dialog = new WriteOperationDialogBox();
        var viewModel = new WriteTypeViewModel()
        {
            SelectedWriteType = WriteType.Full,
            SelectedPCMType = PcmType.Undefined
        };

        dialog.DataContext = viewModel;

        // Resolve the active desktop main window as the owner
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            Window? parentWindow = desktop.MainWindow;

            if (parentWindow != null)
            {
                bool? result = await dialog.ShowDialog<bool?>(parentWindow);

                if (result == true)
                {
                    bool useAutoPcmType = viewModel.SelectedPCMType == PcmType.Undefined;
                    await ExecuteReadPCMAsync(useAutoPcmType, viewModel.SelectedPCMType);
                }
            }
        }
    }
    private async Task ExecuteVerificationAsync()
    {
        if (Vehicle == null || PcmFlasher == null || IsOperationRunning)
            return;

        bool useAutoPcmType;
        PcmType selectedPcmType;

#if ANDROID
        var pickerViewModel = new PcmSelectViewModel();
        pickerViewModel.SelectedPCMType = pickerViewModel.PCMTypes[0];

        var pickerContent = new Views.DialogBoxes.PcmTypeSelectView { DataContext = pickerViewModel };
        var typeDialog = new FluentAvalonia.UI.Controls.FAContentDialog
        {
            Title = "PCM Type",
            Content = pickerContent,
        };

        bool typeAccepted = false;
        pickerViewModel.RequestClose += () => typeDialog.Hide();
        pickerViewModel.RequestAcceptandClose += () =>
        {
            typeAccepted = true;
            typeDialog.Hide();
        };

        TopLevel? typeTopLevel = Views.MainView.Current is { } tv ? TopLevel.GetTopLevel(tv) : null;
        if (typeTopLevel != null)
            await typeDialog.ShowAsync(typeTopLevel);
        else
            await typeDialog.ShowAsync();

        if (!typeAccepted)
        {
            _logger.AddUserMessage("Comparison canceled by user (dialog closed).");
            StatusText = string.Empty;
            return;
        }

        useAutoPcmType = pickerViewModel.SelectedPCMType == PcmType.Undefined;
        selectedPcmType = pickerViewModel.SelectedPCMType;
#else
        // Resolve owner window for modal presentation
        Window? activeWindow = (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;
        if (activeWindow == null)
        {
            _logger.AddUserMessage("Verification error: Unable to locate main window host.");
            return;
        }

        PcmTypeSelectDialogBox desktopTypeDialog = new();
        bool? dialogResult = await desktopTypeDialog.ShowDialog<bool?>(activeWindow);

        if (dialogResult != true)
        {
            _logger.AddUserMessage("Comparison canceled by user (dialog closed).");
            StatusText = string.Empty;
            return;
        }

        useAutoPcmType = desktopTypeDialog.SelectedPCMType == PcmType.Undefined;
        selectedPcmType = desktopTypeDialog.SelectedPCMType;
#endif
        StatusText = "Preparing for Comparison...";

        // FIX: Await the async file picker call
        string? selectedFilePath = await _fileDialogService.OpenBinFileDialog();

        if (string.IsNullOrWhiteSpace(selectedFilePath))
        {
            _logger.AddUserMessage("Comparison canceled.");
            StatusText = string.Empty;
            return;
        }

        try
        {
            IsOperationRunning = true;
            StatusText = "Comparing PCM Blocks...";
            _cancellationTokenSource = new CancellationTokenSource();
            _currentWriteType = WriteType.Compare;

            PcmType forcedPcmType = useAutoPcmType ? PcmType.Undefined : selectedPcmType;

            // On a worker thread, as for a read: the device calls block.
            PcmFlasher flasher = PcmFlasher;
            CancellationToken token = _cancellationTokenSource.Token;
            bool success = await Task.Run(() => flasher.WritePcmAsync(
                WriteType.Compare,
                selectedFilePath,
                useAutoPcmType,
                forcedPcmType,
                suppressOSIDWarning: false,
                token));

            StatusText = success ? "Comparison Complete!" : "Comparison Found Differences or Failed.";
            if (success) RememberConnectionVerified();
        }
        catch (OperationCanceledException)
        {
            _logger.AddUserMessage("Comparison operation canceled by user.");
            StatusText = "Canceled";
        }
        catch (Exception ex)
        {
            _logger.AddUserMessage($"Critical error during verification: {ex.Message}");
            StatusText = "Error occurred.";
        }
        finally
        {
            _currentWriteType = WriteType.None;
            IsOperationRunning = false;
            _cancellationTokenSource?.Dispose();
            _cancellationTokenSource = null;
        }
    }
    private async Task ExecuteChangeVINAsync()
    {
        if (IsOperationRunning) return;

        try
        {
            IsOperationRunning = true;

            // One shared flow detects the bus (VPW or CAN) and reads the VIN; the UI only shows the
            // dialog and reports the outcome, same as WinForms.
            VinReadResult? current = await Vehicle!.ReadVin(CancellationToken.None);
            if (current == null)
            {
                return;
            }

            _logger.AddUserMessage("VIN: " + current.Vin);

            var vinViewModel = new ChangeVinViewModel(current.Vin);
            bool accepted = false;
#if ANDROID
            // Android is single-view: there is no Window to own a modal dialog, so host the VIN
            // form in a ContentDialog overlay on the mobile view's TopLevel instead. The overlay
            // is closed (ShowAsync has returned) before any result pop-up opens: the phone can
            // only show one dialog at a time.
            var dialog = new FluentAvalonia.UI.Controls.FAContentDialog
            {
                Title = "Change VIN",
                Content = new Views.DialogBoxes.ChangeVinView { DataContext = vinViewModel },
            };

            vinViewModel.RequestClose += success =>
            {
                accepted = success;
                dialog.Hide();
            };

            TopLevel? topLevel = Views.MainView.Current is { } view ? TopLevel.GetTopLevel(view) : null;
            if (topLevel != null) await dialog.ShowAsync(topLevel);
            else await dialog.ShowAsync();
#else
            // Resolve the active window host for modals
            Window? ownerWindow = _parentWindow;
            if (ownerWindow == null && Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                ownerWindow = desktop.MainWindow;
            }

            if (ownerWindow == null)
            {
                _logger.AddUserMessage("VIN change error: Unable to locate parent window host.");
                return;
            }

            var vinDialog = new ChangeVinDialogBox(vinViewModel);

            // ShowDialog is asynchronous in Avalonia
            accepted = await vinDialog.ShowDialog<bool?>(ownerWindow) == true;
#endif

            if (accepted)
            {
                string cleanVin = vinViewModel.Vin.Trim().ToUpperInvariant();
                if (cleanVin.Length != 17)
                {
                    _logger.AddUserMessage("The VIN must be 17 characters.");
                    await AlertPopup.ShowAsync("The VIN must be 17 characters.", "VIN");
                    return;
                }

                bool success = await Vehicle.WriteVin(cleanVin, current.Bus, current.PcmInfo, CancellationToken.None);
                if (success)
                {
                    await AlertPopup.ShowAsync("VIN updated to " + cleanVin + " successfully.\n\n" + Vehicle.VinWriteFollowUp, "Good news.");
                }
                else
                {
                    await AlertPopup.ShowAsync("Unable to change the VIN to " + cleanVin + ".", "Bad news.");
                }
            }
        }
        catch (Exception exception)
        {
            _logger.AddUserMessage($"VIN change failed with exception: {exception.Message}");
        }
        finally
        {
            IsOperationRunning = false;
        }
    }
    private async Task TestFileChecksumsAsync()
    {
        if (IsOperationRunning) return;

        StatusText = "Selecting file for validation...";

        // FIX 1: Await the file picker task cleanly
        string? selectedFilePath = await _fileDialogService.OpenBinFileDialog();

        if (string.IsNullOrWhiteSpace(selectedFilePath))
        {
            StatusText = string.Empty;
            return;
        }

        StatusText = "Validating binary checksums...";

        try
        {
            IsOperationRunning = true;

            // The shared library loads the file (.bin or .phz), identifies it, validates it and logs
            // the report, so every front end shows the same result. Run it off the UI thread.
            bool valid = await Task.Run(() => FileValidator.TestFileChecksums(selectedFilePath, _logger));

            StatusText = valid ? "Validation Complete." : "Error verifying file.";
        }
        catch (Exception ex)
        {
            _logger.AddUserMessage($"Unable to open file: {ex.Message}");
            StatusText = "Error verifying file.";
        }
        finally
        {
            IsOperationRunning = false;
        }
    }
    private async Task<bool> TrySilentDeviceConnectionAsync()
    {
        // Double check safety guards
        if (string.IsNullOrEmpty(_settingsService.Settings.SavedDeviceType))
        {
            return false;
        }

        IsRestoringDevice = true;
        try
        {
            StatusText = "Restoring saved device configuration...";

            // This reconnect has no dialog open and the user did not ask for it, so a device that does not
            // answer is reported quietly (the log and the "Select another device." text), as WinForms does,
            // and not with the pop-ups the picker shows for a failed OK.
            var backgroundViewModel = new DevicePickerViewModel(_logger, _settingsService)
            {
                DeviceCategory = _settingsService.Settings.SavedDeviceType,
                ShowWarningAlertAsync = null,
                ShowErrorAlertAsync = null,
            };

            // Load the port and device lists, or there is nothing to match the saved names against.
            await backgroundViewModel.InitializeAsync();

            if (backgroundViewModel.DeviceCategory.Equals("Serial", StringComparison.Ordinal))
            {
                backgroundViewModel.SerialPort = backgroundViewModel.SerialPorts.FirstOrDefault(p => p.PortName == _settingsService.Settings.SavedSerialPort);
                backgroundViewModel.SerialPortDeviceType = _settingsService.Settings.SavedSerialDevice;
            }
            else
            {
                backgroundViewModel.J2534DeviceType = _settingsService.Settings.SavedJ2534Device;
            }

            backgroundViewModel.Enable4xReadWrite = _settingsService.Settings.SavedDevice4xCommunicationEnabled;

            await backgroundViewModel.TestSelectedDeviceAsync();

            if (backgroundViewModel.SelectedDevice != null)
            {
                InitializeDeviceAndVehicle(
                    backgroundViewModel.SelectedDevice,
                    backgroundViewModel.Enable4xReadWrite
                );
                StatusText = string.Empty;
                return true;
            }
        }
        catch (Exception ex)
        {
            _logger.AddDebugMessage($"Silent hardware restore failed: {ex.Message}");
        }
        finally
        {
            IsRestoringDevice = false;
        }

        StatusText = string.Empty;
        SetDeviceFailed(true);

        return false; // Failed or timed out; needs UI fallback
    }
    private async Task ExecuteWritePCMAsync(WriteType writeType, PcmType pcmType = PcmType.Undefined, bool suppressOSIDWarning = false)
    {
        if (Vehicle == null || PcmFlasher == null || IsOperationRunning)
            return;

        // As in WinForms, there is no "powered for 10 seconds?" question before a write: it goes straight to
        // choosing the file. (The automatic wait for the PCM to be ready, below, is separate.)
        // FIX 1: Await the file dialog picker
        string? selectedFilePath = await _fileDialogService.OpenBinFileDialog();

        if (string.IsNullOrWhiteSpace(selectedFilePath))
        {
            _logger.AddUserMessage("Flash operation canceled by user (no file selected).");
            StatusText = string.Empty;
            return;
        }

        if (!await ConfirmBeforeWriteAsync(writeType))
        {
            StatusText = string.Empty;
            return;
        }

        try
        {
            IsOperationRunning = true;
            _cancellationTokenSource = new CancellationTokenSource();
            _currentWriteType = writeType;

            await WaitForPcmReadyAsync();

            StatusText = "Writing to PCM...";

            bool useAuto = pcmType == PcmType.Undefined;

            // On a worker thread, as for a read: the device calls block. The write's questions come
            // back to the UI thread themselves.
            PcmFlasher flasher = PcmFlasher;
            CancellationToken token = _cancellationTokenSource.Token;
            bool success = await Task.Run(() => flasher.WritePcmAsync(
                writeType,
                selectedFilePath,
                useAutoPcmType: useAuto,
                selectedPcmType: pcmType,
                cancellationToken: token,
                suppressOSIDWarning: suppressOSIDWarning));

            StatusText = success ? "Write Operation Completed." : "Write Operation Failed.";
            if (success) RememberConnectionVerified();
        }
        catch (OperationCanceledException)
        {
            _logger.AddUserMessage("Write operation canceled by user.");
            StatusText = "Canceled";
        }
        catch (Exception ex)
        {
            _logger.AddUserMessage($"Critical error: {ex.Message}");
            StatusText = "Error occurred.";
        }
        finally
        {
            _lastKernelOperationUtc = DateTime.UtcNow;
            _currentWriteType = WriteType.None;
            IsOperationRunning = false;
            _cancellationTokenSource?.Dispose();
            _cancellationTokenSource = null;
        }
    }
    // Shown before a write until a read or write has succeeded once. Wording as in the WinForms app.
    private const string UnverifiedConnectionWarning =
        "{0}\n\n" +
        "If this doesn't work, your vehicle will not be driveable.\n\n" +
        "You should read the contents of your PCM before you try this. " +
        "A successful read will prove that you have a good connection to your PCM.\n\n" +
        "A successful read will also give you a file that you can use to replace your current PCM with a new one if something goes wrong.";

    // The last chance to back out before anything is sent to the PCM, as in the WinForms app.
    private async Task<bool> ConfirmBeforeWriteAsync(WriteType writeType)
    {
        bool verified = _settingsService.Settings.ConnectionVerified;
        string description = OperationOptions.DescribeWrite(writeType);
        string text = verified ? description : string.Format(UnverifiedConnectionWarning, description);
        string title = verified ? "Click OK to continue." : "Are you sure you want to do this?";

#if ANDROID
        var dialog = new FluentAvalonia.UI.Controls.FAContentDialog
        {
            Title = title,
            Content = new TextBlock { Text = text, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
            PrimaryButtonText = verified ? "OK" : "Yes",
            CloseButtonText = verified ? "Cancel" : "No",
        };

        TopLevel? topLevel = Views.MainView.Current is { } view ? TopLevel.GetTopLevel(view) : null;
        var answer = topLevel != null ? await dialog.ShowAsync(topLevel) : await dialog.ShowAsync();
        bool proceed = answer == FluentAvalonia.UI.Controls.FAContentDialogResult.Primary;
        bool declined = !proceed && !verified;
#else
        MessageBoxResult answer = await MessageBox.ShowAsync(
            text, title, verified ? MessageBoxButton.OKCancel : MessageBoxButton.YesNo);
        bool proceed = answer is MessageBoxResult.OK or MessageBoxResult.Yes;
        bool declined = answer == MessageBoxResult.No;
#endif

        if (declined) _logger.AddUserMessage("You have made a wise choice. Try a full read first.");
        return proceed;
    }

    // A successful read or write proves the connection, so later writes get the short question.
    private void RememberConnectionVerified()
    {
        _settingsService.Settings.ConnectionVerified = true;
        _settingsService.SaveSettings();
    }

    // As in WinForms: ask the PCM what it is first, so the picker offers only what it supports.
    private async Task<OSIDInfo?> DetectPcmForWriteAsync(Vehicle vehicle)
    {
        try
        {
            IsOperationRunning = true;
            StatusText = "Detecting PCM...";
            _logger.AddUserMessage("Detecting PCM...");

            DetectedModule? pcm = await Task.Run(() => vehicle.DetectAndSelectPcm(CancellationToken.None));
            if (pcm == null)
            {
                _logger.AddUserMessage("No PCM detected. Choose the options manually.");
                return null;
            }

            _logger.AddUserMessage($"Detected {pcm.Info.HardwareType} on {pcm.Bus}");
            return pcm.Info;
        }
        catch (Exception exception)
        {
            _logger.AddUserMessage("Could not detect the PCM. Choose the options manually. " + exception.Message);
            return null;
        }
        finally
        {
            IsOperationRunning = false;
        }
    }

    private async Task ExecuteWritePCMAsyncWithDialog(WriteType requested)
    {
        if (Vehicle == null || IsOperationRunning)
            return;

        OSIDInfo? detected = await DetectPcmForWriteAsync(Vehicle);

#if ANDROID
        await ExecuteWritePCMAndroidWithDialogAsync(detected, requested);
#else
        Window? owner = null;
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            owner = desktop.MainWindow;

        var dialog = new WriteOperationDialogBox(detected, requested);

        // Pass 'this' (the current parent window) to make it modal
        bool? result = await dialog.ShowDialog<bool?>(owner!);

        if (result == true)
        {
            await ExecuteWritePCMAsync(dialog.SelectedWriteType, dialog.SelectedPCMType, dialog.SuppressOSIDWarning);
        }
#endif
    }

#if ANDROID
    // Mobile write-type picker: the same WriteTypeViewModel + WriteOperationView content the desktop
    // Window hosts, shown in a FluentAvalonia ContentDialog over the view's TopLevel.
    private async Task ExecuteWritePCMAndroidWithDialogAsync(OSIDInfo? detected, WriteType requested)
    {
        var pickerViewModel = new WriteTypeViewModel(detected, requested);

        var content = new Views.DialogBoxes.WriteOperationView { DataContext = pickerViewModel };
        var dialog = new FluentAvalonia.UI.Controls.FAContentDialog
        {
            Title = "Write Type",
            Content = content,
        };

        bool accepted = false;
        pickerViewModel.RequestClose += () => dialog.Hide();
        pickerViewModel.RequestAcceptandClose += () =>
        {
            accepted = true;
            dialog.Hide();
        };

        TopLevel? topLevel = Views.MainView.Current is { } view ? TopLevel.GetTopLevel(view) : null;
        if (topLevel != null)
        {
            await dialog.ShowAsync(topLevel);
        }
        else
        {
            await dialog.ShowAsync();
        }

        if (accepted)
        {
            await ExecuteWritePCMAsync(
                pickerViewModel.SelectedWriteType,
                pickerViewModel.SelectedPCMType,
                pickerViewModel.SuppressOSIDWarning);
        }
    }
#endif
    #endregion

    #region Private Helpers
    /// <summary>
    /// Disconnect and free the serial or J2534 port. Vehicle.Dispose only disposes the device once
    /// ShutdownSignalSource has been cancelled, as WinForms does.
    /// </summary>
    private void ReleaseVehicle()
    {
        if (Vehicle == null) return;

        try
        {
            Vehicle.ShutdownSignalSource.Cancel();
            Vehicle.Dispose();
        }
        catch (Exception ex)
        {
            _logger.AddDebugMessage($"Error while releasing the device: {ex}");
        }

        Vehicle = null;
        PcmFlasher = null;
        PcmReader = null;
        SelectedDevice = null;
        OnPropertyChanged(nameof(IsUserDefinedKeySet));
    }

    // Open the current device again. A device that cannot be opened is released, as in WinForms.
    private async Task ConnectCurrentDeviceAsync()
    {
        if (Vehicle == null) return;

        string description = Vehicle.DeviceDescription;
        bool connected = false;
        IsOperationRunning = true;
        try
        {
            Task<bool> reset = Vehicle.ResetConnection();
            if (!await reset.AwaitWithTimeout(TimeSpan.FromSeconds(5)))
            {
                _logger.AddUserMessage($"Unable to connect to {description}: the device did not answer.");
            }
            else if (!(connected = await reset))
            {
                _logger.AddUserMessage($"Unable to initialize {description}");
            }
        }
        catch (Exception ex)
        {
            // A missing, in-use or unresponsive port is expected (the adapter was unplugged, or another program has
            // the port), so say what happened in plain words. Anything else is unexpected, and its text would only
            // confuse, so the user sees the short form and the details go to the debug log, as in WinForms.
            if (ex is IOException || ex is UnauthorizedAccessException || ex is TimeoutException)
            {
                _logger.AddUserMessage($"Unable to connect to {description}: {ex.Message}");
            }
            else
            {
                _logger.AddUserMessage($"Unable to initialize {description}");
            }

            _logger.AddDebugMessage(ex.ToString());
        }
        finally
        {
            IsOperationRunning = false;
        }

        if (!connected)
        {
            ReleaseVehicle();
            SetDeviceFailed(true);
        }
    }

    // The device in use is the one the picker saved, so it can be created again from the settings.
    private async Task ReconnectSavedDeviceAsync(bool enable4x)
    {
        AppSettings saved = _settingsService.Settings;
        Device? device = null;

        // Choosing "None" in the picker is a choice to stay disconnected, not a lost device.
        if (saved.SavedDeviceType == DeviceConfiguration.Constants.DeviceCategoryNone)
        {
            SetDeviceFailed(false);
            return;
        }

        if (saved.SavedDeviceType == DeviceConfiguration.Constants.DeviceCategorySerial)
        {
#if !ANDROID
            device = await DesktopBluetoothPorts.CreateSerialDevice(saved.SavedSerialPort, saved.SavedSerialDevice, _logger);
#else
            device = DeviceFactory.CreateSerialDevice(saved.SavedSerialPort, saved.SavedSerialDevice, _logger);
#endif
        }
#if !LINUX_CLI && !ANDROID
        else if (saved.SavedDeviceType == DeviceConfiguration.Constants.DeviceCategoryJ2534)
        {
            device = DeviceFactory.CreateJ2534Device(saved.SavedJ2534Device, _logger);
        }
#endif

        if (device == null)
        {
            _logger.AddUserMessage("The previous device could not be reconnected. Use Select Device.");
            return;
        }

        InitializeDeviceAndVehicle(device, enable4x);
        await ConnectCurrentDeviceAsync();
    }

    /// <summary>
    /// The core factory mechanism for establishing the bus topology.
    /// </summary>
    private void InitializeDeviceAndVehicle(Device workingDevice, bool Enable4xCom)
    {
        // The key belongs to the selected device: Re-Initialize keeps it, selecting a device drops it.
        int userDefinedKey = workingDevice == SelectedDevice && Vehicle != null ? Vehicle.UserDefinedKey : -1;

        SelectedDevice = workingDevice;
        Protocol protocol = new(workingDevice, _logger);

        // Base path for kernels. On desktop this is empty, so the library resolves them from
        // AppContext.BaseDirectory (next to the exe, where BuildAll deploys them), matching WinForms/WPF.
        // On Android there is no exe directory, so the head copies the bundled kernels into the app's
        // files dir at startup and records it in PlatformPaths.KernelDirectory; pass that here.
        string kernelBasePath = PlatformPaths.KernelDirectory ?? string.Empty;
        Vehicle = new Vehicle(protocol, _logger, kernelBasePath)
        {
            Enable4xReadWrite = Enable4xCom,
            UserDefinedKey = userDefinedKey
        };
        OnPropertyChanged(nameof(IsUserDefinedKeySet));

        // A PCM with an external security key (the E92 and similar) asks for it here, as in WinForms.
        Vehicle.SecurityKeyProvider = PromptForSecurityKey;
        SetDeviceFailed(false);

        // As in WinForms: a device without 4x cannot use the setting, so the stored choice goes back to
        // its default, and a later device that has 4x starts with it on.
        if (!Vehicle.Supports4X)
        {
            _settingsService.Settings.SavedDevice4xCommunicationEnabled = true;
            _settingsService.SaveSettings();
            Vehicle.Enable4xReadWrite = true;
        }

        _logger.AddDebugMessage($"Vehicle pipeline established for: {workingDevice.GetDeviceType()}");

        // Refresh your service layer with the updated Vehicle instance
        PcmFlasher = new PcmFlasher(Vehicle, _logger);
        PcmReader = new PcmReader(Vehicle, _logger, _fileDialogService);
    }

    /// <summary>
    /// This method is used to update the UI with the current status of the operation.
    /// </summary>
    private void AddInitialLogMessages()
    {
        // "Build: <date>" unless the exe carries a release file version (see Apps/RELEASE.md).
        string versionLine = AppInfo.GetVersionOrBuildLine(Generated.BuildTime);

        // User messages go to the debug log as well, so these are not added there a second time.
        _logger.AddUserMessage("PCM Hammer");
        _logger.AddUserMessage(AppInfo.CopyrightNotice);
        _logger.AddUserMessage(versionLine);
        _logger.AddUserMessage(AppInfo.GetRunningAtMessage());
        _logger.AddUserMessage("Thanks for using PCM Hammer.");
    }

    /// <summary>
    /// Log file names as WinForms makes them, e.g. "PcmHammer_userLog_20260701@183000.txt". WinForms names its
    /// logs userLog, debugLog and BusMonitor, so the Results and Debug logs are named that way in the file.
    /// </summary>
    private static string GetLogFilename(string logName)
    {
        string name = logName switch
        {
            "UserLog" => "userLog",
            "DebugLog" => "debugLog",
            _ => logName,
        };
        return $"PcmHammer_{name}_{DateTime.Now:yyyyMMdd@HHmmss}.txt";
    }

    /// <summary>
    /// Core I/O helper method to write text directly to disk asynchronously.
    /// </summary>
    private async Task SaveLogFileAsync(string logName, string contents, bool silent = false)
    {
        if (string.IsNullOrWhiteSpace(contents))
        {
            _logger.AddUserMessage($"Save aborted: {logName} is currently empty.");
            return;
        }

        // Plain text: a link's address goes after its line.
        contents = PcmHacking.LogText.ToPlainText(contents);

        try
        {
            string defaultName = GetLogFilename(logName);

            // The phone has no folder the user can reach, so it always asks with the system save picker. The
            // destination is a content:// file with no path, so the text is written into its stream.
            if (OperatingSystem.IsAndroid())
            {
                // Suggest the name without ".txt": the picker adds its default extension itself, so including it gave
                // "...txt.txt" (the read save does the same for ".bin").
                Avalonia.Platform.Storage.IStorageFile? destination =
                    await _fileDialogService.PickLogSaveFileAsync(Path.GetFileNameWithoutExtension(defaultName));
                if (destination == null)
                {
                    _logger.AddUserMessage($"{logName} save operation canceled.");
                    return;
                }

                await using (Stream stream = await destination.OpenWriteAsync())
                await using (StreamWriter writer = new(stream, new System.Text.UTF8Encoding(false)))
                {
                    await writer.WriteAsync(contents);
                }

                _logger.AddUserMessage($"{logName} successfully saved to: {destination.Name}");
                return;
            }

            string? destinationPath;

            // Saving on exit never asks, as in WinForms: it goes to the log directory.
            if (!silent && _settingsService.Settings.UseLogSaveAsDialog)
            {
                // FIX: Await the file picker task
                destinationPath = await _fileDialogService.GetLogSavePath(defaultName);
            }
            else
            {
                string logDir = _settingsService.Settings.LogDirectory;
                if (string.IsNullOrWhiteSpace(logDir))
                {
                    logDir = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                }

                // Guard against missing directory when saving automatically
                if (!Directory.Exists(logDir))
                {
                    Directory.CreateDirectory(logDir);
                }

                destinationPath = Path.Combine(logDir, defaultName);
            }

            if (string.IsNullOrWhiteSpace(destinationPath))
            {
                _logger.AddUserMessage($"{logName} save operation canceled.");
                return;
            }

            // Write log contents asynchronously
            await File.WriteAllTextAsync(destinationPath, contents);

            _logger.AddUserMessage($"{logName} successfully saved to: {destinationPath}");
        }
        catch (Exception ex)
        {
            _logger.AddUserMessage($"Failed to save log: {ex.Message}");
        }
    }
    #endregion
}
