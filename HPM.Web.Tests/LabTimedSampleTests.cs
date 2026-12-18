using HPM.Web.Data.Entities;
using HPM.Web.Services;
using Microsoft.EntityFrameworkCore;

namespace HPM.Web.Tests;

// A test taken in several samples (OGTT: Fasting, 1 hr, 2 hrs): a tube per sample, and the analyzer's one code (GLU)
// goes to the sample's own result row.
public sealed class LabTimedSampleTests
{
    private const long Bill = 5300, Item = 21;
    private const int Ogtt = 43, Gray = 90;

    private static async Task<LabSpecimenWorkflowTests.Factory> SeedAsync()
    {
        var f = await LabSpecimenWorkflowTests.SeedAsync();
        await using var db = f.CreateDbContext();
        db.Services.Add(new Service { ID = Ogtt, Name = "OGTT (3 sample)", DiagnosticType = "Pathology" });
        db.EmergencyMemos.Add(new CashMemoDInvestigation { ID = Bill, ModuleID = 2, PatientID = "P000125", PatientName = "Test Rahim", Items = [new() { ID = Item, TestID = Ogtt, Quantity = 1 }] });
        db.LabTestSamples.AddRange(
            new LabTestSample { ServiceID = Ogtt, SortOrder = 1, Label = "Fasting", MaterialID = Gray },
            new LabTestSample { ServiceID = Ogtt, SortOrder = 2, Label = "1 hr after 75 g glucose", MaterialID = Gray },
            new LabTestSample { ServiceID = Ogtt, SortOrder = 3, Label = "2 hrs after 75 g glucose", MaterialID = Gray });
        // Stored out of order on purpose: the report order (SortOrder) decides which sample a mapping is for.
        db.LabTestParameters.AddRange(
            new LabTestParameter { ID = 33, ServiceID = Ogtt, ParameterName = "Plasma Glucose 2 hours after 75 g", Unit = "mg/dL", SortOrder = 3 },
            new LabTestParameter { ID = 31, ServiceID = Ogtt, ParameterName = "Fasting Plasma Glucose", Unit = "mg/dL", SortOrder = 1 },
            new LabTestParameter { ID = 32, ServiceID = Ogtt, ParameterName = "Plasma Glucose 1 hour after 75 g", Unit = "mg/dL", SortOrder = 2 });
        var gateway = Guid.Parse("881aab05-d7dc-4df7-98e5-0dcc1f109020");
        foreach (var p in new[] { 31, 32, 33 })
            db.LabGatewayMappings.Add(new LabGatewayMapping { GatewayID = gateway, DeviceID = "BS240", TestCode = "GLU", ParameterID = p, ServiceID = Ogtt, ExpectedUnit = "mg/dL" });
        await db.SaveChangesAsync();
        return f;
    }

    [Fact]
    public async Task Each_sample_takes_its_own_tube_once()
    {
        var f = await SeedAsync(); var specimens = new LabSpecimenService(f);

        await specimens.CreateAsync(Bill, "Plasma", [new(Item, 1, 1)], 7);
        await specimens.CreateAsync(Bill, "Plasma", [new(Item, 1, 2)], 7);

        await Assert.ThrowsAsync<InvalidOperationException>(() => specimens.CreateAsync(Bill, "Plasma", [new(Item, 1, 1)], 7));
        await Assert.ThrowsAsync<InvalidOperationException>(() => specimens.CreateAsync(Bill, "Plasma", [new(Item, 1, 3), new(Item, 1, 2)], 7));
        await Assert.ThrowsAsync<InvalidOperationException>(() => specimens.CreateAsync(Bill, "Plasma", [new(Item, 1, 4)], 7));
        // A test without samples has only sample 1.
        await Assert.ThrowsAsync<InvalidOperationException>(() => specimens.CreateAsync(5201, "Serum", [new(11, 1, 2)], 7));

        await using var db = f.CreateDbContext();
        Assert.Equal([1, 2], await db.LabSpecimenTests.Where(x => x.MemoItemID == Item).OrderBy(x => x.SampleNo).Select(x => x.SampleNo).ToListAsync());
    }

    [Fact]
    public async Task The_queue_waits_for_the_samples_still_without_a_tube()
    {
        var f = await SeedAsync(); var specimens = new LabSpecimenService(f);
        await specimens.CreateAsync(Bill, "Plasma", [new(Item, 1, 1)], 7);
        await using var db = f.CreateDbContext();
        var bill = await db.EmergencyMemos.AsNoTracking().Include(x => x.Items).SingleAsync(x => x.ID == Bill);
        var tubes = await db.LabSpecimens.AsNoTracking().Include(x => x.Tests).Where(x => x.MemoID == Bill).ToListAsync();
        var samples = LabTestSampleText.ByService(await db.LabTestSamples.AsNoTracking().ToListAsync());
        var services = await db.Services.AsNoTracking().Where(x => x.ID == Ogtt).ToDictionaryAsync(x => x.ID);

        var rows = SampleCollectionQueue.Build([bill], services, tubes, [], samples, id => id == Gray ? "Plasma" : null);

        Assert.Equal("OGTT (3 sample) · Fasting", Assert.Single(rows, x => x.TubeID != null).TestName);
        var waiting = Assert.Single(rows, x => x.TubeID == null);
        // The waiting samples show the specimen of their Gray tube, not "Not assigned".
        Assert.Equal("Plasma", waiting.SpecimenType);
        Assert.Equal([2, 3], waiting.Tests.Select(x => x.SampleNo));
        Assert.Equal(["OGTT (3 sample) · 1 hr after 75 g glucose", "OGTT (3 sample) · 2 hrs after 75 g glucose"], waiting.Tests.Select(x => x.Name));
    }

    [Fact]
    public async Task One_analyzer_code_goes_to_the_row_of_the_tubes_sample()
    {
        var f = await SeedAsync(); var specimens = new LabSpecimenService(f);
        var ids = new List<long>();
        for (var s = 1; s <= 3; s++)
        {
            var tube = await specimens.CreateAsync(Bill, "Plasma", [new(Item, 1, s)], 7);
            await specimens.TransitionAsync(tube, "Collect", 7); await specimens.TransitionAsync(tube, "Receive", 7);
            ids.Add(tube);
        }
        await using var db = f.CreateDbContext();
        var links = await db.LabSpecimenTests.AsNoTracking().Where(x => x.MemoItemID == Item).ToListAsync();
        var maps = await db.LabGatewayMappings.AsNoTracking().Where(x => x.ServiceID == Ogtt).ToListAsync();

        foreach (var (tube, expected) in ids.Zip(new[] { 31, 32, 33 }))
        {
            var link = links.Single(x => x.SpecimenID == tube);
            var picked = await LabGatewayService.PickSampleMappingAsync(db, maps.Select(m => (link, m)).ToList(), default);
            Assert.Equal(expected, Assert.Single(picked).map.ParameterID);
        }
    }
}
