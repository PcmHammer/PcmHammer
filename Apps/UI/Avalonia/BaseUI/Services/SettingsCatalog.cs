using Avalonia.Controls;

namespace PcmSuite.Base.UI.Services;

/// <summary>One box on the Settings page, added from code: a title, its place in the order, and a way to build what goes in it.</summary>
public sealed record SettingsSectionEntry(string Title, int Order, Func<Control> Build);

/// <summary>
/// The sections the Settings page shows besides the ones a screen declares itself. The Base brings the common ones (the device and
/// the look); each module adds its own through <see cref="Add"/> before the page opens, so a host only chooses which sections to
/// show and each module's settings live with that module.
/// </summary>
public static class SettingsCatalog
{
    /// <summary>The Base's own sections come first (10 and 20); module sections use 100 and up.</summary>
    public const int DeviceOrder = 10;
    public const int AppearanceOrder = 20;

    private static readonly List<SettingsSectionEntry> Entries = new()
    {
        new SettingsSectionEntry("Device", DeviceOrder, Views.SettingsSections.BuildDevice),
        new SettingsSectionEntry("Appearance", AppearanceOrder, Views.SettingsSections.BuildAppearance),
    };

    public static IReadOnlyList<SettingsSectionEntry> All => Entries;

    /// <summary>Adds a section. A section with the same title is replaced, so registering twice is harmless.</summary>
    public static void Add(SettingsSectionEntry entry)
    {
        Entries.RemoveAll(e => e.Title == entry.Title);
        Entries.Add(entry);
    }
}

/// <summary>What the Settings page's Device section needs from the screen it sits in.</summary>
public interface IDeviceSettingsHost
{
    /// <summary>A short description of the chosen interface.</summary>
    string DeviceSummary { get; }

    /// <summary>Opens the Device Connection dialog.</summary>
    System.Windows.Input.ICommand ShowDeviceConnectionCommand { get; }
}
