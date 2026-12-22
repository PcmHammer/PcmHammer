using System;
using System.Collections.Generic;
using Android.App;
using Android.Content.PM;
using Android.OS;
using Android.Views;
using Avalonia;
using Avalonia.Android;
using PCMHammerAvalonia.Services;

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
        this.RequestBluetoothPermissions();
    }

    // While an operation runs, keep the screen on: Android dims and locks the phone, which can drop the
    // Bluetooth adapter and abort a read or write part-way (the Windows app does the equivalent with
    // AwayMode). A foreground service with a progress notification keeps the operation alive even if the
    // app is backgrounded outright, which the screen-on flag alone does not protect against.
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

    // Bluetooth needs runtime permission: SCAN/CONNECT on API 31+, otherwise location (required to
    // enumerate Bluetooth devices on older Android). Prompting here is enough; the device picker lists
    // paired adapters once granted.
    private void RequestBluetoothPermissions()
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

        try
        {
            this.RequestPermissions(permissions.ToArray(), 100);
        }
        catch (Exception exception)
        {
            System.Diagnostics.Debug.WriteLine("RequestBluetoothPermissions failed: " + exception);
        }
    }
}
