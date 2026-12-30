namespace PcmSuite.Base.UI.Services;

/// <summary>An interface the user picked in the Base's device dialog: the serial adapter and port, or the J2534 device, or none.</summary>
public sealed record DeviceChoice(bool NoInterface, bool UseJ2534, string? PortName, string? SerialDeviceType, string? J2534Device, bool Enable4x);

/// <summary>
/// One choice of interface for the whole program. The Logger and the flasher each remember the interface they were given, in their own settings, but they drive the same adapter,
/// so a choice made in one is passed to the other here. Only the remembered choice moves; nobody connects or lets go because of it. A program with just one of them has nobody
/// listening, and nothing changes.
/// </summary>
public static class DeviceChoices
{
    /// <summary>Raised on <see cref="Publish"/>; the first value is who chose (so it can ignore its own choice).</summary>
    public static event Action<object, DeviceChoice>? Chosen;

    /// <summary>Tell the other parts of the program which interface <paramref name="source"/> has just been given.</summary>
    public static void Publish(object source, DeviceChoice choice) => Chosen?.Invoke(source, choice);
}
