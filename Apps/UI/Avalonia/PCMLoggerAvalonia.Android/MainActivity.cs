using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Provider;
using Android.Views;
using Avalonia;
using Avalonia.Android;
using PCMLoggerAvalonia.Services;

namespace PCMLoggerAvalonia.Android;

[Activity(
    Label = "PCM Logger",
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
            "Open Android settings for PCM Logger now?",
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

    // While a logging session runs, keep the screen on: Android dims and locks the phone, which can
    // drop the Bluetooth adapter and end a session early (the Windows app does the equivalent with
    // AwayMode). A foreground service with a progress notification keeps the session alive even if the
    // app is backgrounded outright, which the screen-on flag alone does not protect against. (Previously
    // missing here entirely - PCMHammerAvalonia had the screen-on flag, the logger had neither.)
    protected override void OnResume()
    {
        base.OnResume();
        KeepAwake.Handler = keepAwake => RunOnUiThread(() =>
        {
            if (keepAwake)
            {
                Window?.AddFlags(WindowManagerFlags.KeepScreenOn);
            }
            else
            {
                Window?.ClearFlags(WindowManagerFlags.KeepScreenOn);
            }
        });

        OperationNotifier.Handler = running => RunOnUiThread(() =>
        {
            if (running)
            {
                OperationService.Start(this);
            }
            else
            {
                OperationService.Stop(this);
            }
        });
        OperationNotifier.ProgressHandler = details => RunOnUiThread(() => OperationService.UpdateProgress(this, details));
    }

    // Explains, then requests, each permission PCM Logger needs: Bluetooth to reach the OBD2 interface,
    // then (API 33+) notifications for the progress notice the foreground service above shows while a
    // logging session keeps running in the background. Each is skippable - declining just means that
    // one feature degrades (no device list, or no progress notice) rather than the whole app being
    // blocked.
    private async Task RequestAppPermissionsAsync()
    {
        await this.RequestBluetoothPermissionsAsync();
        await this.RequestNotificationPermissionAsync();
    }

    // Bluetooth needs runtime permission: SCAN/CONNECT on API 31+, otherwise location (required to
    // enumerate Bluetooth devices on older Android). Prompting here is enough; the picker works once
    // granted.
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
            "PCM Logger talks to your OBD2 interface over Bluetooth. Android calls this \"Nearby devices\" " +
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
            "A logging session keeps running in a background service so it can continue even if the " +
            "screen turns off or the app is backgrounded. Android requires a notification while that " +
            "service runs, and this one shows progress.\r\n\r\n" +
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
