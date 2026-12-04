using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace PCMLoggerAvalonia.Services;

/// <summary>
/// The logger's saved settings (for now just the recent-profiles list), kept as JSON in the user's
/// application-data folder, as the flasher does for its settings. Reading or writing is best effort:
/// a missing or unreadable file means defaults, and a failed save is ignored, so settings can never
/// stop the logger from starting or working.
/// </summary>
public class LoggerSettings
{
    public const int MaxRecentProfiles = 10;

    private static readonly string SettingsFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "PCMLogger");

    private static readonly string SettingsFilePath = Path.Combine(SettingsFolder, "settings.json");

    /// <summary>Where dashboards are kept; the Load and Save pickers start here, and the built-in
    /// dashboard is written here as Default.plz so it can be picked like any other.</summary>
    public static string DashboardsFolder { get; } = Path.Combine(SettingsFolder, "Dashboards");

    /// <summary>The file name the built-in dashboard is written under.</summary>
    public const string DefaultDashboardFileName = "Default.plz";

    /// <summary>The saved dashboard to reopen at startup; empty means the built-in one.</summary>
    public string LastDashboard { get; set; } = string.Empty;

    /// <summary>Full paths of recently opened or saved profiles, newest first.</summary>
    public List<string> RecentProfiles { get; set; } = new();

    /// <summary>The profile opened or saved last, so the next connect starts with it, as the WinForms logger does.
    /// Empty means the built-in default.</summary>
    public string LastProfile { get; set; } = string.Empty;

    // Auto-save: record only while the chosen condition holds. Which of them are ticked is remembered.
    public bool AutoSaveAccelerator { get; set; }
    public bool AutoSaveKnockRetard { get; set; }
    public bool AutoSaveCruiseButton { get; set; }

    /// <summary>Whether to read an auxiliary CAN bus (a SeeedStudio USB-CAN analyzer) while logging.</summary>
    public bool AuxiliaryBusEnabled { get; set; }

    /// <summary>The serial port the auxiliary interface is on, when one has been chosen.</summary>
    public string AuxiliaryPort { get; set; } = string.Empty;

    // The auxiliary interface is an ordinary interface choice, like the PCM's. Empty category means none.
    // Settings saved before this existed hold only AuxiliaryPort, which was always the SeeedStudio analyzer.

    /// <summary>"Serial", "J2534", or empty for none.</summary>
    public string AuxiliaryDeviceCategory { get; set; } = string.Empty;

    /// <summary>The serial device type of the auxiliary interface.</summary>
    public string AuxiliaryDeviceType { get; set; } = string.Empty;

    public string AuxiliaryJ2534Device { get; set; } = string.Empty;

    /// <summary>The units chosen for each auxiliary-bus parameter, by parameter name. Parameters not listed
    /// use their first conversion.</summary>
    public Dictionary<string, string> AuxiliaryUnits { get; set; } = new();

    // The interface chosen in Select Device, so it survives a restart (the WinForms logger keeps the same
    // choices in its application settings). Null/empty port or type means "first found" / auto-detect.

    /// <summary>The user chose "None": there is no interface to connect to.</summary>
    public bool NoInterface { get; set; }

    public bool UseJ2534 { get; set; }

    /// <summary>The serial port (a COM port, a tty, or a Bluetooth address on Android).</summary>
    public string DevicePort { get; set; } = string.Empty;

    /// <summary>The serial device type; empty means auto-detect.</summary>
    public string DeviceType { get; set; } = string.Empty;

    public string J2534Device { get; set; } = string.Empty;

    /// <summary>VPW 4x communication; on by default, as in the WinForms logger.</summary>
    public bool Enable4x { get; set; } = true;

    // The Configuration tab: which views are shown, the theme, auto start and the log folder. The WinForms
    // logger remembers the same choices in its application settings.
    public bool ShowDebug { get; set; } = true;
    public bool ShowDashboard { get; set; } = true;
    public bool ShowMonitors { get; set; } = true;
    public bool ShowPids { get; set; }
    public bool ShowZoom { get; set; }

    /// <summary>"System", "Light" or "Dark".</summary>
    public string Theme { get; set; } = "System";

    /// <summary>Start reading as soon as the PCM is found, as the WinForms logger does by default.</summary>
    public bool AutoStartLogging { get; set; } = true;

    /// <summary>Where recordings are written; empty means the default (the user's Documents folder).</summary>
    public string LogFolder { get; set; } = string.Empty;

    public static LoggerSettings Load()
    {
        try
        {
            if (File.Exists(SettingsFilePath))
            {
                string json = File.ReadAllText(SettingsFilePath);
                return JsonSerializer.Deserialize<LoggerSettings>(json) ?? new LoggerSettings();
            }
        }
        catch
        {
            // Fall back to defaults on a read error.
        }

        return new LoggerSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(SettingsFolder);
            string json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(SettingsFilePath, json);
        }
        catch
        {
            // Nothing useful to do; the list just won't survive a restart.
        }
    }

    /// <summary>Move a profile to the top of the recent list, dropping duplicates and the oldest entries.</summary>
    public void AddRecentProfile(string path)
    {
        this.RecentProfiles.RemoveAll(existing => string.Equals(existing, path, StringComparison.OrdinalIgnoreCase));
        this.RecentProfiles.Insert(0, path);
        if (this.RecentProfiles.Count > MaxRecentProfiles)
        {
            this.RecentProfiles.RemoveRange(MaxRecentProfiles, this.RecentProfiles.Count - MaxRecentProfiles);
        }
    }

    public void RemoveRecentProfile(string path)
    {
        this.RecentProfiles.RemoveAll(existing => string.Equals(existing, path, StringComparison.OrdinalIgnoreCase));
    }
}
