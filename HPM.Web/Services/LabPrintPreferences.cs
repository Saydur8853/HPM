using System.Text.Json;

namespace HPM.Web.Services;

// Shared hospital print preference, persisted independently of individual reports.
public sealed class LabPrintPreferences(string settingsPath)
{
    public const decimal DefaultHeaderGapCm = 3.5m;
    public const decimal DefaultFooterGapCm = 3m;
    private readonly SemaphoreSlim gate = new(1, 1);
    public sealed record Settings(decimal HeaderGapCm, decimal FooterGapCm = DefaultFooterGapCm);

    public async Task<decimal> LoadAsync() => (await LoadGapsAsync()).HeaderGapCm;

    public async Task<Settings> LoadGapsAsync()
    {
        await gate.WaitAsync();
        try
        {
            return await ReadAsync();
        }
        finally { gate.Release(); }
    }

    private async Task<Settings> ReadAsync()
    {
        if (!File.Exists(settingsPath)) return new(DefaultHeaderGapCm);
        var settings = JsonSerializer.Deserialize<Settings>(await File.ReadAllTextAsync(settingsPath));
        return new(settings is { HeaderGapCm: >= 0 and <= 7 } ? settings.HeaderGapCm : DefaultHeaderGapCm,
            settings is { FooterGapCm: >= 0 and <= 5 } ? settings.FooterGapCm : DefaultFooterGapCm);
    }

    public Task SaveAsync(decimal gapCm) => SaveGapAsync(gapCm, footer: false);
    public Task SaveFooterAsync(decimal gapCm) => SaveGapAsync(gapCm, footer: true);

    private async Task SaveGapAsync(decimal gapCm, bool footer)
    {
        if (gapCm < 0 || gapCm > (footer ? 5 : 7)) throw new ArgumentOutOfRangeException(nameof(gapCm));
        await gate.WaitAsync();
        var temporaryPath = settingsPath + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(settingsPath))!);
            var settings = await ReadAsync();
            settings = footer ? settings with { FooterGapCm = gapCm } : settings with { HeaderGapCm = gapCm };
            await File.WriteAllTextAsync(temporaryPath, JsonSerializer.Serialize(settings));
            File.Move(temporaryPath, settingsPath, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(temporaryPath)) File.Delete(temporaryPath); }
            finally { gate.Release(); }
        }
    }

    public static string CssValue(decimal gapCm, decimal footerGapCm = 0m) =>
        $"--lab-pad-header-gap:{Math.Clamp(gapCm, 0m, 7m).ToString(System.Globalization.CultureInfo.InvariantCulture)}cm;" +
        $"--lab-pad-footer-gap:{Math.Clamp(footerGapCm, 0m, 5m).ToString(System.Globalization.CultureInfo.InvariantCulture)}cm";
}
