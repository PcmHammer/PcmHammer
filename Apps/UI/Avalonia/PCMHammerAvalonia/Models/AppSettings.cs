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

    // "Main Window Persistence", as in WinForms: off unless the user turns it on. When on, the main window
    // is saved at close and put back at start. The state is "Normal" or "Maximized"; the position and size
    // are those of the normal (restored) window, even when it was closed maximized.
    public bool MainWindowPersistence { get; set; } = false;
    public string MainWindowState { get; set; } = "Normal";
    public int MainWindowX { get; set; }
    public int MainWindowY { get; set; }
    public double MainWindowWidth { get; set; }
    public double MainWindowHeight { get; set; }
}
