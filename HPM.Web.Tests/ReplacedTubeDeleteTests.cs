using HPM.Web.Services;
using Microsoft.EntityFrameworkCore;

namespace HPM.Web.Tests;

// Sample collection: a replaced tube is history only, so the lab may delete it.
public sealed class ReplacedTubeDeleteTests
{
    private static async Task<(LabSpecimenWorkflowTests.Factory F, LabSpecimenService S, long Old, long New)> ReplacedAsync()
    {
        var f = await LabSpecimenWorkflowTests.SeedAsync();
        var s = new LabSpecimenService(f);
        var old = await s.CreateAsync(5201, "Serum", [new(11, 1), new(12, 1)], 7);
        await s.TransitionAsync(old, "Collect", 7);
        await s.TransitionAsync(old, "Reject", 7, "Haemolysed");
        var replacement = await s.CreateAsync(5201, "Serum", [new(11, 1), new(12, 1)], 7, replacesId: old);
        return (f, s, old, replacement);
    }

    [Fact]
    public async Task Deleting_a_replaced_tube_removes_it_and_keeps_its_replacement()
    {
        var (f, s, old, replacement) = await ReplacedAsync();
        string oldCode;
        await using (var db = f.CreateDbContext()) oldCode = (await db.LabSpecimens.SingleAsync(x => x.ID == old)).Barcode;

        Assert.Equal(oldCode, await s.DeleteReplacedAsync(old, 7, "lab1"));

        await using var check = f.CreateDbContext();
        Assert.False(await check.LabSpecimens.AnyAsync(x => x.ID == old));
        Assert.False(await check.LabSpecimenTests.AnyAsync(x => x.SpecimenID == old));
        Assert.False(await check.LabSpecimenEvents.AnyAsync(x => x.SpecimenID == old));
        var kept = await check.LabSpecimens.Include(x => x.Tests).SingleAsync(x => x.ID == replacement);
        Assert.Null(kept.ReplacesID);
        Assert.Equal(2, kept.Tests.Count);
        var audit = await check.AuditLogs.SingleAsync(x => x.Action == "Delete replaced tube");
        Assert.Equal(oldCode, audit.EntityID);
        Assert.Contains("Haemolysed", audit.ChangedFields);
        Assert.Equal("lab1", audit.UserName);
    }

    [Fact]
    public async Task Deleting_the_middle_of_a_chain_links_the_last_tube_to_the_first()
    {
        var (f, s, first, middle) = await ReplacedAsync();
        await s.TransitionAsync(middle, "Collect", 7);
        await s.TransitionAsync(middle, "Reject", 7, "Clotted");
        var last = await s.CreateAsync(5201, "Serum", [new(11, 1)], 7, replacesId: middle);

        await s.DeleteReplacedAsync(middle, 7, "lab1");

        await using var check = f.CreateDbContext();
        Assert.Equal(first, (await check.LabSpecimens.SingleAsync(x => x.ID == last)).ReplacesID);
    }

    [Fact]
    public async Task Only_a_replaced_tube_can_be_deleted()
    {
        var (_, s, _, replacement) = await ReplacedAsync();
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => s.DeleteReplacedAsync(replacement, 7, "lab1"));
        Assert.Contains("Only a replaced tube", ex.Message);
    }

    [Fact]
    public async Task A_replaced_tube_with_results_is_kept()
    {
        var (f, s, old, _) = await ReplacedAsync();
        await using (var db = f.CreateDbContext())
        {
            db.LabTestResults.Add(new() { MemoID = 5201, ServiceID = 41, ParameterName = "ALT", ResultValue = "", SpecimenID = old });
            await db.SaveChangesAsync();
        }
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => s.DeleteReplacedAsync(old, 7, "lab1"));
        Assert.Contains("Results came from this tube", ex.Message);
        await using var check = f.CreateDbContext();
        Assert.True(await check.LabSpecimens.AnyAsync(x => x.ID == old));
    }
}
