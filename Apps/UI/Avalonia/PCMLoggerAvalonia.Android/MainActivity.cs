using System;
using System.Collections.Generic;
using Android.App;
using Android.Content.PM;
using Android.OS;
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
        this.RequestBluetoothPermissions();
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

    // Bluetooth needs runtime permission: SCAN/CONNECT on API 31+, otherwise location (required to
    // enumerate Bluetooth devices on older Android). Prompting here is enough; the picker works once
    // granted.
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
