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
    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        _ = this.RequestAppPermissionsAsync();
    }

    // Closes the loop after RequestPermissions above: if anything asked for didn't come back granted -
    // declined once, or left in a partial/restricted state some Android versions use (e.g. a sideloaded
    // app's Nearby devices permission not reaching a fully-allowed state on its own) - re-run the very
    // same explain-then-request flow used everywhere else in this app. Android only refuses to show its
    // own permission dialog again once the user has permanently denied it ("Don't ask again"); that one
    // case cannot be resolved by any in-app API, so only then is the user pointed at this app's Settings
    // page instead.
    public override void OnRequestPermissionsResult(int requestCode, string[] permissions, Permission[] grantResults)
    {
        base.OnRequestPermissionsResult(requestCode, permissions, grantResults);

        if (Array.TrueForAll(grantResults, result => result == Permission.Granted))
        {
            return;
        }

        bool canAskAgain = Array.Exists(permissions, permission => this.ShouldShowRequestPermissionRationale(permission));
        if (canAskAgain)
        {
            _ = requestCode == 101 ? this.RequestNotificationPermissionAsync() : this.RequestBluetoothPermissionsAsync();
        }
        else
        {
            string label = requestCode == 101 ? "Notification" : "Bluetooth";
            _ = this.OfferAppSettingsAsync(label);
        }
    }

    private async Task OfferAppSettingsAsync(string permissionLabel)
    {
        bool openSettings = await AlertPopup.AskYesNoAsync(
            $"{permissionLabel} permission was permanently denied, so Android will not show its own " +
            "request dialog again - only this app's settings can grant it now.\r\n\r\n" +
            "Open Android settings for PCM Hammer now?",
            $"{permissionLabel} permission needed");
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

    // Explains, then requests, each permission PCM Hammer needs: Bluetooth to reach the OBD2 interface,
    // then (API 33+) notifications for the progress notice the foreground service above shows while a
    // read/write keeps running in the background. Each is skippable - declining just means that one
    // feature degrades (no device list, or no progress notice) rather than the whole app being blocked.
    private async Task RequestAppPermissionsAsync()
    {
        await this.RequestBluetoothPermissionsAsync();
        await this.RequestNotificationPermissionAsync();
    }

    // Bluetooth needs runtime permission: SCAN/CONNECT on API 31+, otherwise location (required to
    // enumerate Bluetooth devices on older Android). Prompting here is enough; the device picker lists
    // paired adapters once granted.
    private async Task RequestBluetoothPermissionsAsync()
    {
        List<string> permissions = new();
        if (OperatingSystem.IsAndroidVersionAtLeast(31))
        {
            permissions.Add(global::Android.Manifest.Permission.BluetoothConnect);
            permissions.Add(global::Android.Manifest.Permission.BluetoothScan);
        }
        else
        {
            permissions.Add(global::Android.Manifest.Permission.AccessFineLocation);
        }

        // Already granted - e.g. a prior launch, or the user accepted last time - so there is nothing
        // to ask about. Without this check the explanatory dialog below re-appeared on every launch.
        if (permissions.TrueForAll(permission => this.CheckSelfPermission(permission) == Permission.Granted))
        {
            return;
        }

        bool proceed = await AlertPopup.AskYesNoAsync(
            "PCM Hammer talks to your OBD2 interface over Bluetooth. Android calls this \"Nearby devices\" " +
            "access. It is used only to list and connect to your paired interface.\r\n\r\n" +
            "Continue to the permission request?",
            "Bluetooth permission");
        if (!proceed)
        {
            return;
        }

        try
        {
            this.RequestPermissions(permissions.ToArray(), 100);
        }
        catch (Exception exception)
        {
            System.Diagnostics.Debug.WriteLine("RequestBluetoothPermissions failed: " + exception);
        }
    }

    // Notifications are API 33+; below that, the foreground service's notification shows with no prompt.
    private async Task RequestNotificationPermissionAsync()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(33))
        {
            return;
        }

        // Already granted - skip the dialog so it does not re-appear on every launch.
        if (this.CheckSelfPermission(global::Android.Manifest.Permission.PostNotifications) == Permission.Granted)
        {
            return;
        }

        bool proceed = await AlertPopup.AskYesNoAsync(
            "A read or write keeps running in a background service so it can finish even if the screen " +
            "turns off or the app is backgrounded. Android requires a notification while that service " +
            "runs, and this one shows progress.\r\n\r\n" +
            "Continue to the permission request?",
            "Notification permission");
        if (!proceed)
        {
            return;
        }

        try
        {
            this.RequestPermissions(new[] { global::Android.Manifest.Permission.PostNotifications }, 101);
        }
        catch (Exception exception)
        {
            System.Diagnostics.Debug.WriteLine("RequestNotificationPermission failed: " + exception);
        }
    }
}
