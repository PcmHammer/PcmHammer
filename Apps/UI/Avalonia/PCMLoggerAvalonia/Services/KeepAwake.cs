namespace PCMLoggerAvalonia.Services;

/// <summary>
/// Asks the platform to keep the screen on while a logging session is running. On Windows PcmLibrary's
/// AwayMode does this; Android has no equivalent there, so the Android head sets <see cref="Handler"/>
/// to turn its screen-on window flag on and off. Everywhere else it does nothing. Mirrors
/// PCMHammerAvalonia's KeepAwake - logging sessions typically run far longer than a single read/write,
/// so this matters here too.
/// </summary>
public static class KeepAwake
{
    public static Action<bool>? Handler { get; set; }

    public static void Set(bool keepAwake) => Handler?.Invoke(keepAwake);
}
