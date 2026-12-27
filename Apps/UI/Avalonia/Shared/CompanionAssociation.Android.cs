// SPDX-License-Identifier: GPL-3.0-only
#if ANDROID
using System;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading.Tasks;
using Android.App;
using Android.Companion;
using Android.Content;

namespace PcmHacking;

public static class CompanionAssociation
{
    private const int RequestCode = 9021;
    private static Activity? activity;
    private static TaskCompletionSource<bool>? pending;
    private static string? pendingAddress;
    private static CompanionDeviceManager.Callback? callback;

    public static void Attach(Activity owner)
    {
        if (activity != null && activity != owner)
        {
            Complete(new InvalidOperationException("The activity changed during companion device association. Try connecting again."));
        }

        activity = owner;
    }

    public static void Detach(Activity owner)
    {
        if (activity != owner)
        {
            return;
        }

        activity = null;
        Complete(new InvalidOperationException("The activity closed during companion device association. Try connecting again."));
    }

    public static Task EnsurePortAssociatedAsync(string? portName) =>
        portName != null && System.Text.RegularExpressions.Regex.IsMatch(portName, "^([0-9A-Fa-f]{2}:){5}[0-9A-Fa-f]{2}$")
            ? EnsureAssociatedAsync(portName) : Task.CompletedTask;

    public static Task EnsureAssociatedAsync(string address)
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(26))
        {
            return Task.CompletedTask;
        }

        Activity owner = activity ?? throw new InvalidOperationException("No activity is available to associate the Bluetooth device.");
        TaskCompletionSource<bool> result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        owner.RunOnUiThread(() =>
        {
            if (OperatingSystem.IsAndroidVersionAtLeast(26))
            {
                Begin(owner, address, result);
            }
        });
        return result.Task;
    }

    [SupportedOSPlatform("android26.0")]
    private static void Begin(Activity owner, string address, TaskCompletionSource<bool> result)
    {
        try
        {
            if (activity != owner || owner.IsFinishing)
            {
                throw new InvalidOperationException("The activity is no longer available to associate the Bluetooth device.");
            }

            if (owner.PackageManager?.HasSystemFeature("android.software.companion_device_setup") != true)
            {
                const string message = "Companion device setup is unavailable; Bluetooth background protection is limited.";
                System.Diagnostics.Debug.WriteLine(message);
                Android.Widget.Toast.MakeText(owner, message, Android.Widget.ToastLength.Long)?.Show();
                result.TrySetResult(true);
                return;
            }

            CompanionDeviceManager manager = (CompanionDeviceManager?)owner.GetSystemService(Context.CompanionDeviceService)
                ?? throw new InvalidOperationException("Android companion device manager is unavailable.");
            if (IsAssociated(manager, address))
            {
                result.TrySetResult(true);
                return;
            }

            if (pending != null)
            {
                throw new InvalidOperationException("Another companion device association is already in progress.");
            }

            pending = result;
            pendingAddress = address;
            callback = new AssociationCallback(owner);
            BluetoothDeviceFilter filter = new BluetoothDeviceFilter.Builder().SetAddress(address).Build();
            AssociationRequest request = new AssociationRequest.Builder().AddDeviceFilter(filter).SetSingleDevice(true).Build();
#pragma warning disable CS0618
            manager.Associate(request, callback, null);
#pragma warning restore CS0618
        }
        catch (Exception exception)
        {
            if (pending == result)
            {
                Complete(exception);
            }
            else
            {
                result.TrySetException(exception);
            }
        }
    }

    public static bool HandleActivityResult(int requestCode, Result resultCode)
    {
        if (requestCode != RequestCode || pending == null)
        {
            return false;
        }

        try
        {
            if (resultCode != Result.Ok || activity == null || !OperatingSystem.IsAndroidVersionAtLeast(26))
            {
                throw new InvalidOperationException("Companion device association was not approved. Connect again to retry.");
            }

            CompanionDeviceManager manager = (CompanionDeviceManager?)activity.GetSystemService(Context.CompanionDeviceService)
                ?? throw new InvalidOperationException("Android companion device manager is unavailable.");
            if (!IsAssociated(manager, pendingAddress!))
            {
                throw new InvalidOperationException("Android did not associate the selected Bluetooth device. Connect again to retry.");
            }

            Complete(null);
        }
        catch (Exception exception)
        {
            Complete(exception);
        }

        return true;
    }

    [SupportedOSPlatform("android26.0")]
    private static bool IsAssociated(CompanionDeviceManager manager, string address)
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(33))
        {
            return IsAssociatedModern(manager, address);
        }

#pragma warning disable CS0618, CA1422
        return manager.Associations.Any(existing => string.Equals(existing, address, StringComparison.OrdinalIgnoreCase));
#pragma warning restore CS0618, CA1422
    }

    [SupportedOSPlatform("android33.0")]
    private static bool IsAssociatedModern(CompanionDeviceManager manager, string address) =>
        manager.MyAssociations.Any(existing => string.Equals(existing.DeviceMacAddress?.ToString(), address, StringComparison.OrdinalIgnoreCase));

    private static void Complete(Exception? exception)
    {
        TaskCompletionSource<bool>? result = pending;
        pending = null;
        pendingAddress = null;
        callback = null;
        if (exception == null)
        {
            result?.TrySetResult(true);
        }
        else
        {
            result?.TrySetException(exception);
        }
    }

    [SupportedOSPlatform("android26.0")]
    private sealed class AssociationCallback(Activity owner) : CompanionDeviceManager.Callback
    {
        public override void OnDeviceFound(IntentSender chooserLauncher) => Launch(chooserLauncher);

        public override void OnAssociationPending(IntentSender intentSender) => Launch(intentSender);

        public override void OnFailure(Java.Lang.ICharSequence? error)
        {
            if (callback == this)
            {
                Complete(new InvalidOperationException("Companion device association failed: " + error));
            }
        }

        private void Launch(IntentSender sender)
        {
            if (callback != this)
            {
                return;
            }

            try
            {
                owner.StartIntentSenderForResult(sender, RequestCode, null, 0, 0, 0);
            }
            catch (Exception exception)
            {
                Complete(exception);
            }
        }
    }
}
#endif
