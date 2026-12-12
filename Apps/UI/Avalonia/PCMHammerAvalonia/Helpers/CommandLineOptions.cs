namespace PCMHammerAvalonia.Helpers;

/// <summary>
/// The options the desktop program accepts on its command line, with the same spelling as the WinForms PCM Hammer:
/// <c>-r</c> forgets the saved device, <c>--version</c> prints the name and version, and <c>--writecalibration</c>
/// is recognised but not acted on yet (it flashes a PCM straight after start-up, so it is left for a decision).
/// Anything else is ignored, as it is there when the options do not parse.
/// </summary>
public sealed class CommandLineOptions
{
    /// <summary>The options of this run. Set once at start-up, before the main window is made.</summary>
    public static CommandLineOptions Current { get; set; } = new();

    /// <summary>-r: reset the device configuration, so no device is connected at start-up.</summary>
    public bool ResetDeviceConfiguration { get; private set; }

    /// <summary>--version: write the application name and version to the standard output.</summary>
    public bool ShowVersion { get; private set; }

    /// <summary>--writecalibration was given (with or without a file). Not supported yet.</summary>
    public bool WriteCalibrationRequested { get; private set; }

    public static CommandLineOptions Parse(IEnumerable<string>? args)
    {
        CommandLineOptions options = new();
        foreach (string argument in args ?? [])
        {
            if (argument == "-r")
            {
                options.ResetDeviceConfiguration = true;
            }
            else if (argument == "--version")
            {
                options.ShowVersion = true;
            }
            else if (argument == "--writecalibration" || argument.StartsWith("--writecalibration=", StringComparison.Ordinal))
            {
                options.WriteCalibrationRequested = true;
            }
        }

        return options;
    }
}
