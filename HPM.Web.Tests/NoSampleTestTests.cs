using HPM.Web.Data;
using HPM.Web.Data.Entities;
using HPM.Web.Services;

namespace HPM.Web.Tests;

public sealed class NoSampleTestTests
{
    private static CashMemoDInvestigation Bill() => new()
    {
        ID = 7, ModuleID = 2, PatientID = "P001", PatientName = "Example Patient", TransDate = new(2026, 12, 18),
        Items = [new() { ID = 70, TestID = 1, Quantity = 1, Rate = 400 }, new() { ID = 71, TestID = 2, Quantity = 1, Rate = 700 }]
    };

    [Fact]
    public void A_test_that_takes_no_sample_never_waits_in_sample_collection()
    {
        var services = new Dictionary<int, Service>
        {
            [1] = new() { ID = 1, Name = "CBC", SpecimenType = null },
            [2] = new() { ID = 2, Name = "MT (MANTOUX TEST)", SpecimenType = "No sample" }
        };

        var rows = SampleCollectionQueue.Build([Bill()], services, [], []);

        var row = Assert.Single(rows);
        Assert.Equal([1], row.Tests.Select(x => x.ServiceID));
    }

    [Theory]
    [InlineData("No sample", true)]
    [InlineData(" no sample ", true)]
    [InlineData("Skin", false)]
    [InlineData(null, false)]
    public void Only_the_no_sample_type_skips_collection(string? type, bool skips) =>
        Assert.Equal(skips, DiagnosticTestRouting.TakesNoSample(new Service { SpecimenType = type }));
}
