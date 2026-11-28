namespace LinkControl.Core;

public static class AppPaths
{
    /// <summary>
    /// Settings, profiles and logs: %AppData%\LinkControl, or the folder in the LINKCONTROL_DATA_DIR environment
    /// variable (for a portable setup, testing, or taking screenshots without touching your own profiles).
    /// </summary>
    public static string DataDir { get; } =
        Environment.GetEnvironmentVariable("LINKCONTROL_DATA_DIR") is { Length: > 0 } custom
            ? Path.GetFullPath(custom)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LinkControl");
}
