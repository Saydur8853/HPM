using System.Text.Json;

namespace HPM.Web.Services;

/// <summary>Hospital-wide, reusable physical tube-label stock sizes.</summary>
public sealed class LabTubeLabelPreferences(string settingsPath)
{
    public const int MinWidthMm = 40;
    public const int MaxWidthMm = 75;
    public const int MinHeightMm = 25;
    public const int MaxHeightMm = 60;
    public const string DefaultPresetName = "Standard tube";

    private readonly SemaphoreSlim gate = new(1, 1);
    private static readonly Settings DefaultSettings = new(
        [new Preset(DefaultPresetName, 50, 28)], DefaultPresetName);

    public sealed record Preset(string Name, int WidthMm, int HeightMm);
    public sealed record Settings(List<Preset> Presets, string SelectedPresetName);

    public async Task<Settings> LoadAsync()
    {
        await gate.WaitAsync();
        try { return await ReadAsync(); }
        finally { gate.Release(); }
    }

    public async Task<Settings> SavePresetAsync(string name, int widthMm, int heightMm)
    {
        name = Validate(name, widthMm, heightMm);
        await gate.WaitAsync();
        try
        {
            var settings = await ReadAsync();
            var existing = settings.Presets.FindIndex(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
            var preset = new Preset(name, widthMm, heightMm);
            if (existing >= 0) settings.Presets[existing] = preset;
            else settings.Presets.Add(preset);
            return await WriteAsync(settings with { SelectedPresetName = preset.Name });
        }
        finally { gate.Release(); }
    }

    public async Task<Settings> SelectAsync(string name)
    {
        await gate.WaitAsync();
        try
        {
            var settings = await ReadAsync();
            var preset = settings.Presets.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase))
                ?? throw new ArgumentException("Choose a saved tube-label size.");
            return await WriteAsync(settings with { SelectedPresetName = preset.Name });
        }
        finally { gate.Release(); }
    }

    public async Task<Settings> DeleteAsync(string name)
    {
        await gate.WaitAsync();
        try
        {
            var settings = await ReadAsync();
            settings.Presets.RemoveAll(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
            if (settings.Presets.Count == 0) settings.Presets.Add(DefaultSettings.Presets[0]);
            var selected = settings.Presets.Any(x => string.Equals(x.Name, settings.SelectedPresetName, StringComparison.OrdinalIgnoreCase))
                ? settings.SelectedPresetName : settings.Presets[0].Name;
            return await WriteAsync(settings with { SelectedPresetName = selected });
        }
        finally { gate.Release(); }
    }

    private async Task<Settings> ReadAsync()
    {
        if (!File.Exists(settingsPath)) return CloneDefault();
        try
        {
            var raw = JsonSerializer.Deserialize<Settings>(await File.ReadAllTextAsync(settingsPath));
            var presets = (raw?.Presets ?? [])
                .Where(x => !string.IsNullOrWhiteSpace(x.Name)
                    && x.WidthMm is >= MinWidthMm and <= MaxWidthMm
                    && x.HeightMm is >= MinHeightMm and <= MaxHeightMm)
                .Select(x => new Preset(x.Name.Trim(), x.WidthMm, x.HeightMm))
                .DistinctBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (presets.Count == 0) return CloneDefault();
            var selected = presets.Any(x => string.Equals(x.Name, raw?.SelectedPresetName, StringComparison.OrdinalIgnoreCase))
                ? presets.First(x => string.Equals(x.Name, raw!.SelectedPresetName, StringComparison.OrdinalIgnoreCase)).Name
                : presets[0].Name;
            return new(presets, selected);
        }
        catch (JsonException) { return CloneDefault(); }
    }

    private async Task<Settings> WriteAsync(Settings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(settingsPath))!);
        var temporaryPath = settingsPath + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temporaryPath, JsonSerializer.Serialize(settings));
            File.Move(temporaryPath, settingsPath, overwrite: true);
            return new(settings.Presets.ToList(), settings.SelectedPresetName);
        }
        finally { if (File.Exists(temporaryPath)) File.Delete(temporaryPath); }
    }

    private static string Validate(string name, int widthMm, int heightMm)
    {
        name = name?.Trim() ?? "";
        if (name.Length is < 1 or > 60) throw new ArgumentException("Enter a preset name up to 60 characters.");
        if (widthMm is < MinWidthMm or > MaxWidthMm || heightMm is < MinHeightMm or > MaxHeightMm)
            throw new ArgumentException($"Choose width {MinWidthMm}–{MaxWidthMm} mm and height {MinHeightMm}–{MaxHeightMm} mm.");
        return name;
    }

    private static Settings CloneDefault() => new(DefaultSettings.Presets.ToList(), DefaultSettings.SelectedPresetName);
}
