namespace D2RExtractor.Services;

/// <summary>Where the app keeps its own files: settings, preferences and the session log.</summary>
public static class AppPaths
{
    /// <summary>
    /// Points the app at another folder for its own files. It exists so a test or a trial run can
    /// never read or overwrite the list of installations someone really uses.
    /// </summary>
    public const string OverrideVariable = "D2REXTRACTOR_DATA";

    public static string DataDirectory =>
        Environment.GetEnvironmentVariable(OverrideVariable) is { Length: > 0 } custom
            ? Path.GetFullPath(custom)
            : Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "D2RExtractor");
}
