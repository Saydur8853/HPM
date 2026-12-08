using HPM.Web.Services;

namespace HPM.Web.Tests;

public sealed class LabSpecimenPreferencesTests
{
    [Fact]
    public async Task Defaults_survive_restart_and_updating_one_test_preserves_other_defaults()
    {
        var directory = Path.Combine(Path.GetTempPath(), "hpm-container-tests-" + Guid.NewGuid());
        var path = Path.Combine(directory, "defaults.json");
        try
        {
            var preferences = new LabSpecimenPreferences(path);
            Assert.Empty(await preferences.LoadAsync());
            await preferences.SaveAsync([1, 2], " Container A ");
            await preferences.SaveAsync([3], "Container B");
            var defaults = await new LabSpecimenPreferences(path).LoadAsync();
            Assert.Equal("Container A", LabSpecimenPreferences.DefaultFor([1, 2], defaults));
            Assert.Equal("Container B", LabSpecimenPreferences.DefaultFor([3], defaults));
            await preferences.SaveAsync([1], "Updated container");
            defaults = await preferences.LoadAsync();
            Assert.Equal("Updated container", defaults[1]);
            Assert.Equal("Container A", defaults[2]);
            await Assert.ThrowsAsync<ArgumentException>(() => preferences.SaveAsync([], "Container A"));
            await Assert.ThrowsAsync<ArgumentException>(() => preferences.SaveAsync([1], " "));
            Assert.Equal(defaults, await preferences.LoadAsync());
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public void Unknown_or_mixed_containers_do_not_silently_select_a_container()
    {
        var defaults = new Dictionary<int, string> { [1] = "Container A", [2] = "Container B", [3] = "Container A" };
        Assert.Equal("", LabSpecimenPreferences.DefaultFor([], defaults));
        Assert.Equal("", LabSpecimenPreferences.DefaultFor([1, 99], defaults));
        Assert.Equal("", LabSpecimenPreferences.DefaultFor([1, 2], defaults));
        Assert.Equal("Container A", LabSpecimenPreferences.DefaultFor([1, 3], defaults));
    }
}
