namespace HPM.Web.Services;

/// <summary>
/// Where the app keeps files it writes while running: lab print preferences, specimen defaults,
/// analyzer method notes and the lab layout backup.
/// In Docker, HPM_SETTINGS_DIR points at a persistent volume so a redeploy does not reset them.
/// Without it they stay in App_Data, as before.
/// </summary>
public static class AppSettingsFiles
{
    public const string DirectoryVariable = "HPM_SETTINGS_DIR";

    /// <summary>
    /// The path of one settings file. When the settings folder is a separate volume and the file is not
    /// there yet, the copy shipped in App_Data (if any) is placed there first, so it starts from the same content.
    /// </summary>
    public static string PathFor(string contentRoot, string fileName)
    {
        var shipped = Path.Combine(contentRoot, "App_Data", fileName);
        var directory = Environment.GetEnvironmentVariable(DirectoryVariable);
        if (string.IsNullOrWhiteSpace(directory)) return shipped;

        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, fileName);
        if (!File.Exists(path) && File.Exists(shipped))
        {
            try { File.Copy(shipped, path, overwrite: false); }
            catch (IOException) { /* another request placed it first */ }
        }
        return path;
    }
}
