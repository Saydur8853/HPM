using HPM.Web.Services;

namespace HPM.Web.Tests;

public sealed class LabTechnologistDirectoryTests
{
    [Fact]
    public void Old_name_only_file_still_reads()
    {
        var list = LabTechnologistDirectory.Parse("[\"Saddam hosain\", \"  \", \"Rahim\"]");
        Assert.Equal(["Rahim", "Saddam hosain"], list.Select(x => x.Name));
        Assert.All(list, x => Assert.Null(x.Designation));
    }

    [Fact]
    public void Details_round_trip_and_duplicate_names_keep_the_last()
    {
        var list = LabTechnologistDirectory.Parse("""
            [{"Name":"Rahim","Designation":"Old"},
             {"Name":"rahim","Designation":" Senior Technologist ","Department":"Pathology","Others":"Reg 12","Signature":"AAAA"}]
            """);
        var t = Assert.Single(list);
        Assert.Equal("Senior Technologist", t.Designation);
        Assert.Equal("Pathology", t.Department);
        Assert.Equal("Reg 12", t.Others);
        Assert.Equal("data:image/png;base64,AAAA", t.SignatureDataUrl);
    }

    [Fact]
    public async Task Write_then_read_keeps_every_field()
    {
        var path = Path.Combine(Path.GetTempPath(), $"tech-{Guid.NewGuid():N}.json");
        try
        {
            await LabTechnologistDirectory.WriteAsync(path, [new LabTechnologist { Name = "Saddam", Designation = "MT", Department = "Lab", Others = "x", Signature = "QUJD" }]);
            var t = Assert.Single((await LabTechnologistDirectory.ReadAsync(path))!);
            Assert.Equal(("Saddam", "MT", "Lab", "x", "QUJD"), (t.Name, t.Designation, t.Department, t.Others, t.Signature));
        }
        finally { File.Delete(path); }
    }
}
