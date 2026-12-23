// SPDX-License-Identifier: GPL-3.0-only
// Foreground service that keeps a logging session alive if the app is backgrounded. Modeled on
// PcmHacking.UnoUI's DataService and PCMHammerAvalonia's OperationService: Android can suspend or kill a
// backgrounded process within seconds, which would silently end a recording part-way through. A
// foreground service with a visible, ongoing notification is the documented way to tell the OS
// "user-visible work is still happening, don't kill this."
using Android.App;
using Android.Content;
using Android.OS;
using AndroidX.Core.App;

namespace PCMLoggerAvalonia.Android;

[Service(Exported = false, ForegroundServiceType = global::Android.Content.PM.ForegroundService.TypeDataSync)]
public class OperationService : Service
{
    private const string ChannelId = "pcmlogger-operation";
    private const string ChannelName = "Logging progress";
    private const int NotificationId = 1;

    private static string _progress = "Starting...";

    public static void Start(Context context)
    {
        Intent intent = new Intent(context, typeof(OperationService));
        intent.SetAction("START");
        context.StartForegroundService(intent);
    }

    public static void Stop(Context context)
    {
        Intent intent = new Intent(context, typeof(OperationService));
        intent.SetAction("STOP");
        context.StartForegroundService(intent);
    }

    public static void UpdateProgress(Context context, string details)
    {
        _progress = details;

        // The session can report progress before the service has finished starting, in which case
        // there is nothing to update yet; the service's own StartForeground call shows the first
        // notification instead.
        if (GetManager(context) is NotificationManager manager)
        {
            manager.Notify(NotificationId, BuildNotification(context).Build());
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
        builder.SetContentTitle("PCM Logger session running");
        builder.SetContentText(_progress);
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
            if (Build.VERSION.SdkInt >= BuildVersionCodes.O)
            {
                CreateNotificationChannel();
            }

            Notification notification = BuildNotification(this).Build();
            if (Build.VERSION.SdkInt >= BuildVersionCodes.UpsideDownCake)
            {
                StartForeground(NotificationId, notification, global::Android.Content.PM.ForegroundService.TypeDataSync);
            }
            else
            {
                StartForeground(NotificationId, notification);
            }
        }
        else if (intent?.Action == "STOP")
        {
            StopForeground(StopForegroundFlags.Remove);
            StopSelfResult(startId);
        }

        return StartCommandResult.Sticky;
    }

    private void CreateNotificationChannel()
    {
        if (GetManager(this) is NotificationManager manager)
        {
            manager.CreateNotificationChannel(new NotificationChannel(ChannelId, ChannelName, NotificationImportance.Low));
        }
    }
}
