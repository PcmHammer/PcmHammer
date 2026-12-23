namespace PCMLoggerAvalonia.Services;

/// <summary>
/// Tells the platform when a logging session starts and stops, so Android can run a foreground service
/// with a progress notification for its length. Without this, backgrounding the app mid-session lets
/// Android suspend or kill the process within seconds, silently ending the recording. Everywhere else
/// this does nothing.
/// </summary>
public static class OperationNotifier
{
    public static Action<bool>? Handler { get; set; }

    public static Action<string>? ProgressHandler { get; set; }

    public static void Set(bool running) => Handler?.Invoke(running);

    public static void SetProgress(string details) => ProgressHandler?.Invoke(details);
}
