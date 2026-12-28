using HPM.Web.Services;

namespace HPM.Web.Tests;

public sealed class LabPrintPreferencesTests
{
    [Fact]
    public async Task Gap_survives_a_new_service_instance_and_rejects_values_outside_paper_limit()
    {
        var directory = Path.Combine(Path.GetTempPath(), "hpm-pad-tests-" + Guid.NewGuid());
        var path = Path.Combine(directory, "preferences.json");
        try
        {
            var preferences = new LabPrintPreferences(path);
            // Nothing saved yet: the pad defaults, 3.5 cm header and 3 cm footer.
            Assert.Equal(new LabPrintPreferences.Settings(3.5m, 3m), await preferences.LoadGapsAsync());
            await preferences.SaveAsync(3.5m);
            Assert.Equal(3.5m, await new LabPrintPreferences(path).LoadAsync());
            await preferences.SaveFooterAsync(2.5m);
            Assert.Equal(new LabPrintPreferences.Settings(3.5m, 2.5m), await new LabPrintPreferences(path).LoadGapsAsync());
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => preferences.SaveFooterAsync(5.1m));
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => preferences.SaveFooterAsync(-0.1m));
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => preferences.SaveAsync(7.1m));
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => preferences.SaveAsync(-0.1m));
            Assert.Equal(3.5m, await preferences.LoadAsync());
            await preferences.SaveAsync(0m);
            Assert.Equal(0m, await new LabPrintPreferences(path).LoadAsync());
            await preferences.SaveAsync(7m);
            Assert.Equal(7m, await new LabPrintPreferences(path).LoadAsync());
            Assert.Equal(2.5m, (await preferences.LoadGapsAsync()).FooterGapCm);
            await preferences.SaveFooterAsync(0m);
            Assert.Equal(new LabPrintPreferences.Settings(7m, 0m), await preferences.LoadGapsAsync());
            await preferences.SaveFooterAsync(5m);
            Assert.Equal(new LabPrintPreferences.Settings(7m, 5m), await new LabPrintPreferences(path).LoadGapsAsync());
            // Existing header-only records remain readable without losing the saved header; the footer takes its default.
            await File.WriteAllTextAsync(path, "{\"HeaderGapCm\":4.5}");
            Assert.Equal(new LabPrintPreferences.Settings(4.5m, 3m), await preferences.LoadGapsAsync());
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public void Css_uses_centimeters_with_a_culture_independent_decimal_and_clamps_parameters()
    {
        var original = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new("fr-FR");
            Assert.Equal("--lab-pad-header-gap:3.5cm;--lab-pad-footer-gap:2.5cm", LabPrintPreferences.CssValue(3.5m, 2.5m));
            Assert.Equal("--lab-pad-header-gap:7cm;--lab-pad-footer-gap:5cm", LabPrintPreferences.CssValue(9m, 6m));
            Assert.Equal("--lab-pad-header-gap:0cm;--lab-pad-footer-gap:0cm", LabPrintPreferences.CssValue(-1m, -1m));
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = original; }
    }
}
