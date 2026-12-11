namespace PCMHammerAvalonia.Models;

public class AppSettings
{
    public string SavedDeviceType { get; set; } = string.Empty;
    public bool SaveResultsLogOnExit { get; set; } = false;
    public bool SaveDebugLogOnExit { get; set; } = false;
    public string SavedSerialPort { get; set; } = string.Empty;
    public string SavedSerialDevice { get; set; } = string.Empty;
    public string SavedJ2534Device { get; set; } = string.Empty;
    // On unless the user turns it off, as in WinForms (Enable4xReadWrite defaults to True).
    public bool SavedDevice4xCommunicationEnabled { get; set; } = true;
    public bool UseLogSaveAsDialog { get; set; } = true;
    public string LogDirectory { get; set; } = string.Empty;
    public string BinDirectory { get; set; } = string.Empty;
    public bool ConnectionVerified { get; set; } = false;
}
