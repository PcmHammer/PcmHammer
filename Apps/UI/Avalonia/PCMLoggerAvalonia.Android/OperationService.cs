// SPDX-License-Identifier: GPL-3.0-only
// Foreground service that keeps a logging session alive if the app is backgrounded. Modeled on
// PcmHacking.UnoUI's DataService and PCMHammerAvalonia's OperationService: Android can suspend or kill a
// backgrounded process within seconds, which would silently end a recording part-way through. A
// foreground service with a visible, ongoing notification is the documented way to tell the OS
// "user-visible work is still happening, don't kill this."
using System;
using System.Runtime.Versioning;
using Android.App;
using Android.Content;
using Android.OS;
using AndroidX.Core.App;

namespace PCMLoggerAvalonia.Android;

[Service(Exported = false, ForegroundServiceType = global::Android.Content.PM.ForegroundService.TypeDataSync)]
public class OperationService : Service
{
    private const string ChannelId = "pcmlogger-operation";
    private const string ChannelName = "Logging";
    private const int NotificationId = 1;

    public static void Start(Context context)
    {
        Intent intent = new Intent(context, typeof(OperationService));
        intent.SetAction("START");
        try
        {
            // StartForegroundService arrived in Android 8 (API 26); before that a started service may
            // call StartForeground without it.
            if (OperatingSystem.IsAndroidVersionAtLeast(26))
            {
                context.StartForegroundService(intent);
            }
            else
            {
                context.StartService(intent);
            }
        }
        catch (Exception exception)
        {
            // Android can refuse (for example while the app is in the background); the session still
            // runs, just without the protection.
            System.Diagnostics.Debug.WriteLine("OperationService.Start failed: " + exception);
        }
    }

    // StartService, not StartForegroundService: a stop request must not oblige the service to call
    // StartForeground again, and Android allows it with the phone locked because the running foreground
    // service makes the app count as in use. It is queued behind START, so a start followed at once by a
    // stop still reaches StartForeground first, as Android requires.
    public static void Stop(Context context)
    {
        Intent intent = new Intent(context, typeof(OperationService));
        intent.SetAction("STOP");
        try
        {
            context.StartService(intent);
        }
        catch (Exception exception)
        {
            System.Diagnostics.Debug.WriteLine("OperationService.Stop failed: " + exception);
        }
    }

    private static NotificationManager? GetManager(Context context) =>
        context.GetSystemService(Context.NotificationService) as NotificationManager;

    private static NotificationCompat.Builder BuildNotification(Context context)
    {
        NotificationCompat.Builder builder = new NotificationCompat.Builder(context, ChannelId);
        builder.SetAutoCancel(false);
        builder.SetOngoing(true);
        builder.SetOnlyAlertOnce(true);
        builder.SetSmallIcon(GetSmallIconId(context));
        builder.SetContentTitle("PCM Logger is logging");
        return builder;
    }

    // Resolved at runtime rather than through the generated Resource class, so this does not depend on
    // the exact designer field name/casing the build produces. Falls back to a stock system icon if
    // nothing else is found (always present, never fails).
    private static int GetSmallIconId(Context context)
    {
        int id = context.Resources?.GetIdentifier("ic_launcher", "mipmap", context.PackageName) ?? 0;
        if (id == 0)
        {
            id = context.Resources?.GetIdentifier("icon", "drawable", context.PackageName) ?? 0;
        }

        return id != 0 ? id : global::Android.Resource.Drawable.IcDialogInfo;
    }

    public override IBinder? OnBind(Intent? intent) => null;

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        if (intent?.Action == "START")
        {
            if (OperatingSystem.IsAndroidVersionAtLeast(26))
            {
                CreateNotificationChannel();
            }

            Notification notification = BuildNotification(this).Build()!;
            try
            {
                if (OperatingSystem.IsAndroidVersionAtLeast(34))
                {
                    StartForeground(NotificationId, notification, global::Android.Content.PM.ForegroundService.TypeDataSync);
                }
                else
                {
                    StartForeground(NotificationId, notification);
                }
            }
            catch (Exception exception)
            {
                System.Diagnostics.Debug.WriteLine("OperationService.StartForeground failed: " + exception);
                StopSelfResult(startId);
            }
        }
        else if (intent?.Action == "STOP")
        {
            this.RemoveNotification();
            StopSelfResult(startId);
        }

        // Not sticky: if Android ends the process, the session is gone and there is nothing to resume.
        return StartCommandResult.NotSticky;
    }

    // Android 15 and later allow a data-sync foreground service six hours a day, then call this; the
    // service must stop within seconds or Android ends the app. Logging itself carries on.
    public override void OnTimeout(int startId, global::Android.Content.PM.ForegroundService fgsType)
    {
        this.RemoveNotification();
        StopSelf();
    }

    private void RemoveNotification()
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(24))
        {
            StopForeground(StopForegroundFlags.Remove);
        }
        else
        {
            StopForeground(true);
        }
    }

    [SupportedOSPlatform("android26.0")]
    private void CreateNotificationChannel()
    {
        if (GetManager(this) is NotificationManager manager)
        {
            manager.CreateNotificationChannel(new NotificationChannel(ChannelId, ChannelName, NotificationImportance.Low));
        }
    }
}
