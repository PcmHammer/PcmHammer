using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading.Tasks;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Provider;
using Android.Views;
using Avalonia;
using Avalonia.Android;
using PCMHammerAvalonia.Services;
using PCMHammerAvalonia.ViewModels;
using PCMHammerAvalonia.Views;

namespace PCMHammerAvalonia.Android;

[Activity(
    Label = "PCM Hammer",
    Theme = "@style/MyTheme.NoActionBar",
    Icon = "@drawable/icon",
    MainLauncher = true,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.UiMode)]
public class MainActivity : AvaloniaMainActivity
{
    private const int PermissionRequestCode = 100;

    // The permission request Android is showing, if any. OnRequestPermissionsResult completes it.
    private TaskCompletionSource<bool>? pendingRequest;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        PcmHacking.BluetoothSerialPort.RequestPermission = this.RequestBluetoothPermissionAsync;
        _ = this.RequestPermissionsAsync(StartupPermissions());
    }

    // Bluetooth needs a runtime permission on API 31+ to list the paired adapters and connect to one:
    // CONNECT, and SCAN, which Android asks for in the same "Nearby devices" prompt. Below API 31 a
    // paired adapter needs no runtime permission; location is only for scanning, which this app never does.
    private static List<string> BluetoothPermissions()
    {
        List<string> permissions = new();
        if (OperatingSystem.IsAndroidVersionAtLeast(31))
        {
            permissions.Add(global::Android.Manifest.Permission.BluetoothConnect);
            permissions.Add(global::Android.Manifest.Permission.BluetoothScan);
        }

        return permissions;
    }

    // At start-up Android asks for each of these in turn, with its own prompts. Notifications (API 33+)
    // are for the progress notice the foreground service below shows while a read or write runs in the
    // background. Declining one only loses that feature: no device list, or no progress notice.
    private static List<string> StartupPermissions()
    {
        List<string> permissions = BluetoothPermissions();
        if (OperatingSystem.IsAndroidVersionAtLeast(33))
        {
            permissions.Add(global::Android.Manifest.Permission.PostNotifications);
        }

        return permissions;
    }

    // The device picker calls this when the Bluetooth permission is missing. Once the user has declined
    // twice, Android stops showing its prompt and refuses at once; only this app's settings page can
    // allow it then, so offer to open that page.
    private async Task<bool> RequestBluetoothPermissionAsync()
    {
        List<string> permissions = BluetoothPermissions();
        if (await this.RequestPermissionsAsync(permissions))
        {
            return true;
        }

        if (!permissions.Exists(permission => this.ShouldShowRequestPermissionRationale(permission)))
        {
            await this.OfferAppSettingsAsync();
        }

        return false;
    }

    // Shows Android's own prompt for those not granted yet. True once all of them are granted.
    private async Task<bool> RequestPermissionsAsync(List<string> permissions)
    {
        // Android shows one request at a time and cancels a second, so wait for one already showing.
        while (this.pendingRequest != null)
        {
            await this.pendingRequest.Task;
        }

        string[] missing = permissions.FindAll(permission => this.CheckSelfPermission(permission) != Permission.Granted).ToArray();
        if (missing.Length == 0)
        {
            return true;
        }

        TaskCompletionSource<bool> request = new(TaskCreationOptions.RunContinuationsAsynchronously);
        this.pendingRequest = request;
        try
        {
            this.RequestPermissions(missing, PermissionRequestCode);
            await request.Task;
        }
        catch (Exception exception)
        {
            System.Diagnostics.Debug.WriteLine("RequestPermissions failed: " + exception);
        }
        finally
        {
            if (this.pendingRequest == request)
            {
                this.pendingRequest = null;
            }
        }

        return permissions.TrueForAll(permission => this.CheckSelfPermission(permission) == Permission.Granted);
    }

    public override void OnRequestPermissionsResult(int requestCode, string[] permissions, Permission[] grantResults)
    {
        base.OnRequestPermissionsResult(requestCode, permissions, grantResults);

        if (requestCode == PermissionRequestCode)
        {
            TaskCompletionSource<bool>? request = this.pendingRequest;
            this.pendingRequest = null;
            request?.TrySetResult(true);
        }
    }

    private async Task OfferAppSettingsAsync()
    {
        bool openSettings = await AlertPopup.AskYesNoAsync(
            "PCM Hammer needs Android's \"Nearby devices\" permission to list and connect to your " +
            "Bluetooth interface. It was declined before, so Android will not ask again: it can only be " +
            "allowed on PCM Hammer's settings page, under Permissions.\r\n\r\n" +
            "Open that page now?",
            "Bluetooth permission");
        if (!openSettings)
        {
            return;
        }

        try
        {
            Intent intent = new Intent(Settings.ActionApplicationDetailsSettings);
            intent.SetData(global::Android.Net.Uri.FromParts("package", this.PackageName, null));
            intent.AddFlags(ActivityFlags.NewTask);
            this.StartActivity(intent);
        }
        catch (Exception exception)
        {
            System.Diagnostics.Debug.WriteLine("OfferAppSettings failed: " + exception);
        }
    }

    // PcmLibrary's AwayMode keeps Windows and Linux awake; this is Android's part, called when the first
    // AwayMode starts and the last one ends (from whichever thread that happens on). While held, keep the
    // screen on: Android dims and locks the phone, which can drop the Bluetooth adapter and abort a read or
    // write part-way. A foreground service with a progress notification keeps the operation alive even if
    // the app is backgrounded outright, which the screen-on flag alone does not protect against.
    protected override void OnResume()
    {
        base.OnResume();
        PcmHacking.AwayMode.PlatformHold = hold => RunOnUiThread(() => this.SetHold(hold));

        // Going back and reopening the app gives it a new activity, with a new window that has no flags.
        // If a hold is still active the flag has to go onto that window too, or the screen can dim and
        // lock in the middle of the session.
        if (holding)
        {
            try
            {
                Window?.AddFlags(WindowManagerFlags.KeepScreenOn);
            }
            catch (Exception exception)
            {
                System.Diagnostics.Debug.WriteLine("Keeping the screen on failed: " + exception);
            }
        }
    }

    // Whether a hold is active. Static, because the activity is replaced when the app is reopened.
    private static volatile bool holding;

    private MainWindowViewModel? progressSource;

    // A failure here must never stop a read or a write: the operation still runs, unprotected.
    private void SetHold(bool hold)
    {
        holding = hold;

        try
        {
            if (hold)
            {
                Window?.AddFlags(WindowManagerFlags.KeepScreenOn);
                OperationService.Start(this);
                this.WatchProgress(MainView.Current?.DataContext as MainWindowViewModel);
            }
            else
            {
                this.WatchProgress(null);
                Window?.ClearFlags(WindowManagerFlags.KeepScreenOn);
                OperationService.Stop(this);
            }
        }
        catch (Exception exception)
        {
            System.Diagnostics.Debug.WriteLine("SetHold failed: " + exception);
        }
    }

    // The notification shows the time remaining, as the desktop status bar does.
    private void WatchProgress(MainWindowViewModel? source)
    {
        if (this.progressSource != null)
        {
            this.progressSource.PropertyChanged -= this.OnProgressChanged;
        }

        this.progressSource = source;
        if (source != null)
        {
            source.PropertyChanged += this.OnProgressChanged;
        }
    }

    private void OnProgressChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.TimeRemaining) && sender is MainWindowViewModel viewModel)
        {
            OperationService.UpdateProgress(this, viewModel.TimeRemaining);
        }
    }
}
