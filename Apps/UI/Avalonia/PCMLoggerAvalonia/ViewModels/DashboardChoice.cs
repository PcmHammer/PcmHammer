namespace PCMLoggerAvalonia.ViewModels;

/// <summary>What an entry in the Dashboard list does when picked.</summary>
public enum DashboardChoiceKind
{
    /// <summary>Load a saved dashboard from the Dashboards folder.</summary>
    Dashboard,

    /// <summary>Open the file picker, for a dashboard anywhere else or a TunerPro .adx import.</summary>
    LoadFromFile,

    /// <summary>Show the Dashboards folder in the file manager.</summary>
    OpenFolder,
}

/// <summary>One entry in the Dashboard list on the Dashboard tab.</summary>
public sealed class DashboardChoice
{
    public DashboardChoice(string display, DashboardChoiceKind kind, string path = "")
    {
        this.Display = display;
        this.Kind = kind;
        this.Path = path;
    }

    public string Display { get; }

    public DashboardChoiceKind Kind { get; }

    /// <summary>The file, for <see cref="DashboardChoiceKind.Dashboard"/>; empty otherwise.</summary>
    public string Path { get; }
}
