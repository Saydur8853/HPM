using System.Text.Json;

namespace HPM.Web.Services;

// Lab-configured container names. No specimen requirements are inferred from test names.
public sealed class LabSpecimenPreferences(string settingsPath)
{
    private readonly SemaphoreSlim gate = new(1, 1);

    public async Task<Dictionary<int, string>> LoadAsync()
    {
        await gate.WaitAsync();
        try { return await ReadAsync(); }
        finally { gate.Release(); }
    }

    private async Task<Dictionary<int, string>> ReadAsync() => File.Exists(settingsPath)
        ? JsonSerializer.Deserialize<Dictionary<int, string>>(await File.ReadAllTextAsync(settingsPath)) ?? [] : [];

    public async Task SaveAsync(IEnumerable<int> serviceIds, string container)
    {
        var ids = serviceIds.Distinct().ToArray();
        if (ids.Length is < 1 or > 100 || ids.Any(x => x <= 0) || string.IsNullOrWhiteSpace(container) || container.Trim().Length > 100)
            throw new ArgumentException("Select tests and enter the lab-approved container name (up to 100 characters).");
        await gate.WaitAsync();
        var temporaryPath = settingsPath + ".tmp";
        try
        {
            var settings = await ReadAsync();
            foreach (var id in ids) settings[id] = container.Trim();
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(settingsPath))!);
            await File.WriteAllTextAsync(temporaryPath, JsonSerializer.Serialize(settings));
            File.Move(temporaryPath, settingsPath, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(temporaryPath)) File.Delete(temporaryPath); }
            finally { gate.Release(); }
        }
    }

    public static string DefaultFor(IEnumerable<int> selectedIds, IReadOnlyDictionary<int, string> defaults)
    {
        var ids = selectedIds.Distinct().ToArray();
        if (ids.Length == 0 || ids.Any(id => !defaults.TryGetValue(id, out var value) || string.IsNullOrWhiteSpace(value))) return "";
        var names = ids.Select(id => defaults[id]).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return names.Length == 1 ? names[0] : "";
    }
}
