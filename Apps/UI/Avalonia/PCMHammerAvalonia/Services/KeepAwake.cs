namespace PCMHammerAvalonia.Services;

/// <summary>
/// Asks the platform to keep the screen on while a read, write or other operation is running.
/// On Windows PcmLibrary's AwayMode does this; Android has no equivalent there, so the Android head
/// sets <see cref="Handler"/> to turn its screen-on window flag on and off. Everywhere else it does nothing.
/// </summary>
public static class KeepAwake
{
    public static Action<bool>? Handler { get; set; }

    public static void Set(bool keepAwake) => Handler?.Invoke(keepAwake);
}
