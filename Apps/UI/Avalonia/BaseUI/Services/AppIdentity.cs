namespace PcmSuite.Base.UI.Services;

/// <summary>What the program calls itself in its window title, its header and the About box. The host sets it before the first window opens ("PcmTuner" on its own, "PcmSuite" in the suite).</summary>
public static class AppIdentity
{
    public static string Name { get; set; } = "PcmTuner";

    /// <summary>The second header line: "ENGINE CONTROL // CALIBRATION" plus what this program is for (tuner, logger, flasher, or the whole suite), chosen from the name.</summary>
    public static string Subtitle => "ENGINE CONTROL // CALIBRATION " + Name switch
    {
        "PcmSuite" => "SUITE",
        "PcmLogger" => "LOGGER",
        "PcmHammer" => "FLASHER",
        _ => "TUNER",
    };

    public static string NameUpper => Name.ToUpperInvariant();

    /// <summary>True once the host can read or write a PCM's flash. Neither host can yet, so those buttons and menu items are greyed out.</summary>
    public static bool CanFlash { get; set; }

    /// <summary>Whether this program shows the read and write commands at all. The standalone PcmTuner has no use for them, so it hides them; PcmSuite and PcmHammer show them (greyed out until <see cref="CanFlash"/>).</summary>
    public static bool ShowFlashCommands => Name is "PcmSuite" or "PcmHammer";

    /// <summary>The tool tip on the greyed-out read and write commands.</summary>
    public static string FlashHint => Name == "PcmSuite"
        ? "Use the Flasher page (Read PCM, Write PCM) to read or write the PCM."
        : "Reading and writing the PCM is available only in the standalone PCM Hammer or in PcmSuite.";
}
