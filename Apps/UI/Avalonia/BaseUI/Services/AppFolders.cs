namespace PcmSuite.Base.UI.Services;

/// <summary>
/// Where every PcmSuite program keeps its own small files (the look you chose, and what each module saves beside it). A host may
/// point <see cref="DataFolderOverride"/> somewhere else before the first window opens (the PcmSuite does, so it keeps its own copy);
/// otherwise the usual folder is used. PCMTUNER_DATA still wins for test runs.
/// </summary>
public static class AppFolders
{
    /// <summary>Set by a host to use its own folder. Null means the usual one.</summary>
    public static string? DataFolderOverride { get; set; }

    public static string DataFolder =>
        Environment.GetEnvironmentVariable("PCMTUNER_DATA") is { Length: > 0 } test ? test
        : DataFolderOverride is { Length: > 0 } host ? host
        : System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PcmTuner");
}
