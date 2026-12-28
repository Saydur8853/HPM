using HPM.Web.Services;
using Microsoft.EntityFrameworkCore;

namespace HPM.Web.Tests;

// Sample collection: correct the specimen type of a tube already made.
public sealed class SpecimenTypeChangeTests
{
    [Fact]
    public async Task Changing_the_type_keeps_the_tube_number_and_updates_the_collection_record()
    {
        var f = await LabSpecimenWorkflowTests.SeedAsync();
        var s = new LabSpecimenService(f);
        var tube = await s.CreateAsync(5201, "EDTA", [new(11, 1), new(12, 1)], 7);
        await s.TransitionAsync(tube, "Collect", 7);
        string code;
        await using (var db = f.CreateDbContext()) code = (await db.LabSpecimens.SingleAsync(x => x.ID == tube)).Barcode;

        Assert.True(await s.ChangeTypeAsync(tube, "  Serum ", 7));

        await using var check = f.CreateDbContext();
        var changed = await check.LabSpecimens.SingleAsync(x => x.ID == tube);
        Assert.Equal("Serum", changed.SpecimenType);
        Assert.Equal(code, changed.Barcode);
        Assert.All(await check.LabSampleCollections.Where(x => x.MemoID == 5201).ToListAsync(), x => Assert.Equal("Serum", x.SpecimenType));
        var history = await check.LabSpecimenEvents.SingleAsync(x => x.SpecimenID == tube && x.Action == "Type changed");
        Assert.Equal("EDTA -> Serum", history.Reason);
    }

    [Fact]
    public async Task The_same_type_changes_nothing()
    {
        var f = await LabSpecimenWorkflowTests.SeedAsync();
        var s = new LabSpecimenService(f);
        var tube = await s.CreateAsync(5201, "Serum", [new(11, 1)], 7);
        Assert.False(await s.ChangeTypeAsync(tube, "Serum", 7));
    }

    [Fact]
    public async Task A_published_report_or_a_rejected_tube_blocks_the_change()
    {
        var f = await LabSpecimenWorkflowTests.SeedAsync();
        var s = new LabSpecimenService(f);
        var tube = await s.CreateAsync(5201, "Serum", [new(11, 1)], 7);
        await using (var db = f.CreateDbContext())
        {
            db.LabTestResults.Add(new() { MemoID = 5201, ServiceID = 41, ParameterName = "ALT", ResultValue = "25", IsVerified = true });
            await db.SaveChangesAsync();
        }
        var published = await Assert.ThrowsAsync<InvalidOperationException>(() => s.ChangeTypeAsync(tube, "Plasma", 7));
        Assert.Contains("published", published.Message);

        var other = await s.CreateAsync(5201, "EDTA", [new(12, 1)], 7);
        await s.TransitionAsync(other, "Reject", 7, "Clotted");
        var rejected = await Assert.ThrowsAsync<InvalidOperationException>(() => s.ChangeTypeAsync(other, "Serum", 7));
        Assert.Contains("rejected or replaced", rejected.Message);
        await Assert.ThrowsAsync<ArgumentException>(() => s.ChangeTypeAsync(tube, "  ", 7));
    }
}
