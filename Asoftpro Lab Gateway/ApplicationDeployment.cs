using System.Diagnostics;

namespace Asoftpro.LabGateway;

public static class ApplicationDeployment
{
    public const string ExecutableName = "Asoftpro Lab Gateway.exe";

    public static bool IsExternalRelease(string executable, string installed) =>
        File.Exists(installed) && File.Exists(executable)
        && string.Equals(Path.GetFileName(executable), ExecutableName, StringComparison.OrdinalIgnoreCase)
        && !SameDirectory(Path.GetDirectoryName(executable)!, Path.GetDirectoryName(installed)!)
        && !File.Exists(Path.ChangeExtension(executable, ".dll"));

    public static bool IsNewerRelease(string executable, string installed) =>
        IsExternalRelease(executable, installed)
        && ReadVersion(executable) is { } incoming && ReadVersion(installed) is { } current && incoming > current;

    private static Version? ReadVersion(string path)
    {
        var info = FileVersionInfo.GetVersionInfo(path);
        return string.IsNullOrWhiteSpace(info.FileVersion) ? null
            : new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart, info.FilePrivatePart);
    }

    private static bool SameDirectory(string source, string destination) =>
        Path.GetFullPath(source).TrimEnd(Path.DirectorySeparatorChar).Equals(
            Path.GetFullPath(destination).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<string> Files(string source) => Directory.EnumerateFiles(source)
        .Where(file => Path.GetFileName(file).StartsWith("Asoftpro Lab Gateway", StringComparison.OrdinalIgnoreCase)
            && Path.GetExtension(file).ToLowerInvariant() is ".exe" or ".dll" or ".json" or ".config");

    private static InvalidOperationException CopyError(string file, Exception error) => new(
        $"Cannot update {Path.GetFileName(file)}. Close Lab Gateway using the tray icon > Exit portal (the X button only hides it). " +
        "Close any other gateway windows, then click Install and start again. " +
        "If it still fails, run the extracted new EXE with --setup as administrator. Existing database and results are preserved.", error);

    public static void CheckWritable(string source, string destination)
    {
        if (SameDirectory(source, destination)) return;
        foreach (var file in Files(source))
        {
            var target = Path.Combine(destination, Path.GetFileName(file));
            if (!File.Exists(target)) continue;
            try { using var probe = new FileStream(target, FileMode.Open, FileAccess.Write, FileShare.Read); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { throw CopyError(file, error); }
        }
    }

    public static void Copy(string source, string destination, Action<string> progress)
    {
        if (SameDirectory(source, destination)) return;
        Directory.CreateDirectory(destination);
        CheckWritable(source, destination);
        foreach (var file in Files(source))
        {
            progress("COPY " + Path.GetFileName(file));
            try { File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { throw CopyError(file, error); }
        }
    }
}
