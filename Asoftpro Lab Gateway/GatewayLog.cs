using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace Asoftpro.LabGateway;

public sealed record GatewayLogEntry(DateTimeOffset Time, string Level, string Device, string Source, string Code,
    string Message, string Detail, string Action)
{
    public DateTime LocalTime => Time.LocalDateTime;
}

// Local files keep diagnostics available when the database cannot be reached.
// Each process writes its own file; the portal and Windows service never contend for an append handle.
public sealed class GatewayLog(string directory, long maxFileBytes = 4 * 1024 * 1024, long maxTotalBytes = 64 * 1024 * 1024,
    int retentionDays = 30, Func<DateTimeOffset>? clock = null)
{
    private readonly object gate = new();
    private readonly Dictionary<string, DateTimeOffset> recent = [];
    private readonly Queue<GatewayLogEntry> problems = new();
    public const int ProblemsKept = 30;
    private readonly SetupLog sanitizer = new(new NullProgress());
    private string? currentFile;
    private DateTime currentDate;
    private DateTimeOffset lastCleanup;
    public string DirectoryPath => directory;
    public string? LastFailure { get; private set; }

    public void AddSecrets(params string[] secrets) { foreach (var secret in secrets) sanitizer.AddSecret(secret); }

    public bool Write(string level, string device, string source, string code, string message, string detail = "", string action = "")
    {
        lock (gate)
        {
            try
            {
                var now = clock?.Invoke() ?? DateTimeOffset.UtcNow;
                string Clean(string value)
                {
                    var clean = sanitizer.Sanitize(value).Replace('\0', ' ');
                    return clean[..Math.Min(clean.Length, 4000)];
                }
                var entry = new GatewayLogEntry(now, Clean(level), Clean(device), Clean(source), Clean(code), Clean(message), Clean(detail), Clean(action));
                var key = $"{entry.Level}|{entry.Device}|{entry.Source}|{entry.Code}|{entry.Message}|{entry.Detail}";
                if (recent.TryGetValue(key, out var previous) && now - previous < TimeSpan.FromMinutes(1)) return true;
                Directory.CreateDirectory(directory);
                var rotated = false;
                if (currentFile == null || !File.Exists(currentFile) || new FileInfo(currentFile).Length >= maxFileBytes
                    || currentDate != now.UtcDateTime.Date)
                {
                    currentFile = Path.Combine(directory, $"gateway-{now:yyyyMMdd-HHmmss}-{Environment.ProcessId}-{Guid.NewGuid():N}.jsonl");
                    currentDate = now.UtcDateTime.Date;
                    rotated = true;
                }
                using (var stream = new FileStream(currentFile, FileMode.Append, FileAccess.Write, FileShare.Read))
                using (var writer = new StreamWriter(stream, new UTF8Encoding(false))) writer.WriteLine(JsonSerializer.Serialize(entry));
                recent[key] = now;
                if (recent.Count > 2048) recent.Clear();
                if (entry.Level is "Warning" or "Error")
                {
                    problems.Enqueue(entry);
                    while (problems.Count > ProblemsKept) problems.Dequeue();
                }
                if (rotated || now - lastCleanup > TimeSpan.FromMinutes(1)) { Cleanup(now); lastCleanup = now; }
                LastFailure = null;
                return true;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            { LastFailure = "Check free disk space and write access to the Logs folder. " + SafeError.Describe(error); return false; } // A log failure must not break analyzer reception.
        }
    }

    /// <summary>The latest warnings and errors this process wrote, newest last; sent to HPM with the health report.</summary>
    public IReadOnlyList<GatewayLogEntry> RecentProblems()
    {
        lock (gate) return problems.ToArray();
    }

    private void Cleanup(DateTimeOffset now)
    {
        var files = new DirectoryInfo(directory).GetFiles("gateway-*.jsonl").OrderByDescending(f => f.LastWriteTimeUtc).ToArray();
        long total = 0;
        foreach (var file in files)
        {
            total += file.Length;
            if (file.FullName == currentFile) continue;
            if (file.LastWriteTimeUtc >= now.UtcDateTime.AddDays(-retentionDays) && total <= maxTotalBytes) continue;
            try { file.Delete(); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    public IReadOnlyList<GatewayLogEntry> ReadLatest(string device = "All", string level = "All", string search = "", int take = 500)
    {
        take = Math.Clamp(take, 1, 2000);
        if (!Directory.Exists(directory)) return [];
        var entries = new List<GatewayLogEntry>();
        foreach (var path in Directory.EnumerateFiles(directory, "gateway-*.jsonl"))
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);
                while (reader.ReadLine() is { } line)
                {
                    GatewayLogEntry? entry;
                    try { entry = JsonSerializer.Deserialize<GatewayLogEntry>(line); } catch (JsonException) { continue; }
                    if (entry == null || string.IsNullOrWhiteSpace(entry.Code) || string.IsNullOrWhiteSpace(entry.Message)
                        || (device != "All" && entry.Device != device) || (level != "All" && entry.Level != level)) continue;
                    if (search.Length > 0 && !$"{entry.Code} {entry.Source} {entry.Message} {entry.Detail} {entry.Action}".Contains(search, StringComparison.OrdinalIgnoreCase)) continue;
                    entries.Add(entry);
                    if (entries.Count > take * 2) entries = entries.OrderByDescending(e => e.Time).Take(take).ToList();
                }
            }
            catch (FileNotFoundException) { } // Retention may remove a file while it is being listed.
        }
        return entries.OrderByDescending(e => e.Time).Take(take).ToArray();
    }

    private sealed class NullProgress : IProgress<string> { public void Report(string value) { } }
}

public static class GatewayDiagnostics
{
    public static string DirectoryPath => Path.Combine(GatewayConfig.Root, "Logs");
    public static GatewayLog? Current { get; private set; }
    public static void Configure(GatewayConfig? config = null)
    {
        Current ??= new GatewayLog(DirectoryPath);
        if (config != null) Current.AddSecrets(config.Password, config.HpmSync.ApiToken);
        try
        {
            Directory.CreateDirectory(DirectoryPath);
            if (Program.IsAdministrator() && !string.IsNullOrEmpty(config?.SetupUserSid))
            {
                var acl = new DirectorySecurity();
                acl.SetAccessRuleProtection(true, false);
                foreach (var sid in new[] { "S-1-5-18", "S-1-5-32-544", config.SetupUserSid })
                    acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid), FileSystemRights.Modify | FileSystemRights.Synchronize,
                        InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
                new DirectoryInfo(DirectoryPath).SetAccessControl(acl);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
    }

    public static void Write(string level, string device, string source, string code, string message, string detail = "", string action = "")
        => Current?.Write(level, device, source, code, message, detail, action);

    public static void Error(string device, string source, string code, Exception error, string action)
        => Write("Error", device, source, code, SafeError.Describe(error), $"Exception: {error.GetType().Name}" +
            (error is Npgsql.PostgresException pg ? $"; SQLSTATE: {pg.SqlState}" : "") +
            (error is System.Net.Sockets.SocketException socket ? $"; Socket: {socket.SocketErrorCode}" : ""), action);
}
