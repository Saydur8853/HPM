using HPM.Web.Services;
using Microsoft.EntityFrameworkCore;

namespace HPM.Web.Tests;

public sealed class LabTechnologistDirectoryTests
{
    [Fact]
    public void Old_file_names_are_read_from_strings_or_objects()
    {
        Assert.Equal(["Saddam hosain", "Rahim"], LabTechnologistDirectory.ParseLegacyNames("[\"Saddam hosain\", \"  \", \"Rahim\", \"rahim\"]"));
        Assert.Equal(["Karim"], LabTechnologistDirectory.ParseLegacyNames("[{\"Name\":\" Karim \",\"Designation\":\"MT\"}]"));
    }

    [Fact]
    public async Task Old_file_is_copied_once_into_an_empty_table()
    {
        var root = Path.Combine(Path.GetTempPath(), $"tech-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(root, "App_Data"));
        try
        {
            await File.WriteAllTextAsync(LabTechnologistDirectory.LegacyFilePath(root), "[\"Saddam hosain\",\"Rahim\"]");
            var factory = new LabSpecimenWorkflowTests.Factory();
            await using (var db = factory.CreateDbContext()) await LabTechnologistDirectory.ImportLegacyFileAsync(db, root);
            await using (var db = factory.CreateDbContext()) await LabTechnologistDirectory.ImportLegacyFileAsync(db, root); // second start: no duplicates
            await using var check = factory.CreateDbContext();
            var names = await check.LabTechnologists.OrderBy(x => x.Name).Select(x => x.Name).ToListAsync();
            Assert.Equal(["Rahim", "Saddam hosain"], names);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Signature_becomes_a_data_url()
    {
        Assert.Null(LabTechnologistDirectory.SignatureDataUrl(new() { Name = "X" }));
        Assert.Equal("data:image/png;base64,AQID", LabTechnologistDirectory.SignatureDataUrl(new() { Name = "X", Signature = [1, 2, 3] }));
    }
}
