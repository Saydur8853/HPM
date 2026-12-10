using HPM.Web.Services;

namespace HPM.Web.Tests;

public sealed class LabTubeLabelPreferencesTests
{
    [Fact]
    public async Task Saved_sizes_are_reusable_selectable_and_deletable()
    {
        var folder = Path.Combine(Path.GetTempPath(), "hpm-label-size-tests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(folder, "sizes.json");
        try
        {
            var preferences = new LabTubeLabelPreferences(path);
            var defaults = await preferences.LoadAsync();
            var standard = Assert.Single(defaults.Presets);
            Assert.Equal((50, 28), (standard.WidthMm, standard.HeightMm));

            var saved = await preferences.SavePresetAsync("Small EDTA tube", 44, 26);
            Assert.Equal("Small EDTA tube", saved.SelectedPresetName);
            Assert.Contains(saved.Presets, x => x.Name == "Small EDTA tube" && x.WidthMm == 44 && x.HeightMm == 26);

            var reloaded = await new LabTubeLabelPreferences(path).LoadAsync();
            Assert.Equal("Small EDTA tube", reloaded.SelectedPresetName);
            var selected = await preferences.SelectAsync(LabTubeLabelPreferences.DefaultPresetName);
            Assert.Equal(LabTubeLabelPreferences.DefaultPresetName, selected.SelectedPresetName);

            var deleted = await preferences.DeleteAsync("Small EDTA tube");
            Assert.DoesNotContain(deleted.Presets, x => x.Name == "Small EDTA tube");
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    [Theory]
    [InlineData("", 50, 28)]
    [InlineData("Too narrow", 39, 28)]
    [InlineData("Too short", 50, 24)]
    [InlineData("Too wide", 76, 28)]
    [InlineData("Too tall", 50, 61)]
    public async Task Invalid_physical_sizes_are_rejected(string name, int width, int height)
    {
        var path = Path.Combine(Path.GetTempPath(), $"hpm-label-size-invalid-{Guid.NewGuid():N}.json");
        var preferences = new LabTubeLabelPreferences(path);
        await Assert.ThrowsAsync<ArgumentException>(() => preferences.SavePresetAsync(name, width, height));
    }
}
