using HPM.Web.Services;
using Microsoft.EntityFrameworkCore;

namespace HPM.Web.Tests;

public sealed class TubeScanReceiveTests
{
    [Fact]
    public async Task Collected_tube_is_received_by_the_person_scanning()
    {
        var f = await LabSpecimenWorkflowTests.SeedAsync(); var s = new LabSpecimenService(f);
        var tube = await s.CreateAsync(5201, "Serum", [new(11, 1), new(12, 1)], 7);
        await s.TransitionAsync(tube, "Collect", 7);

        var outcome = await s.ScanReceiveAsync(" " + await BarcodeAsync(f, tube) + " ", 9);

        Assert.Equal(TubeScanResult.Received, outcome.Result);
        Assert.Equal(5201, outcome.MemoID);
        Assert.Equal(2, outcome.ServiceIDs.Count);
        await using var db = f.CreateDbContext();
        var row = await db.LabSpecimens.SingleAsync(x => x.ID == tube);
        Assert.Equal("Received", row.Status);
        Assert.Equal(7, row.CollectedBy);
        Assert.Equal(9, row.ReceivedBy);
        Assert.All(await db.LabSampleCollections.Where(x => x.MemoID == 5201).ToListAsync(), x => Assert.Equal(9, x.ReceivedBy));
    }

    [Fact]
    public async Task Pending_tube_is_collected_and_received_together()
    {
        var f = await LabSpecimenWorkflowTests.SeedAsync(); var s = new LabSpecimenService(f);
        var tube = await s.CreateAsync(5201, "Serum", [new(11, 1)], 7);

        var outcome = await s.ScanReceiveAsync(await BarcodeAsync(f, tube), 9);

        Assert.Equal(TubeScanResult.CollectedAndReceived, outcome.Result);
        await using var db = f.CreateDbContext();
        var row = await db.LabSpecimens.SingleAsync(x => x.ID == tube);
        Assert.Equal("Received", row.Status);
        Assert.Equal(9, row.CollectedBy);
        Assert.Equal(9, row.ReceivedBy);
        Assert.Equal(["Allocated", "Collect", "Receive"], await db.LabSpecimenEvents.Where(x => x.SpecimenID == tube).OrderBy(x => x.ID).Select(x => x.Action).ToListAsync());
        Assert.Single(await db.LabSampleCollections.Where(x => x.MemoID == 5201 && x.ServiceID == 41).ToListAsync());
    }

    [Fact]
    public async Task Received_tube_is_left_unchanged_and_reports_who_received_it()
    {
        var f = await LabSpecimenWorkflowTests.SeedAsync(); var s = new LabSpecimenService(f);
        var tube = await s.CreateAsync(5201, "Serum", [new(11, 1)], 7);
        await s.TransitionAsync(tube, "Collect", 7); await s.TransitionAsync(tube, "Receive", 8);
        DateTime? receivedAt;
        await using (var db = f.CreateDbContext()) receivedAt = (await db.LabSpecimens.SingleAsync(x => x.ID == tube)).ReceivedAt;

        var outcome = await s.ScanReceiveAsync(await BarcodeAsync(f, tube), 9);

        Assert.Equal(TubeScanResult.AlreadyReceived, outcome.Result);
        Assert.Equal(8, outcome.ReceivedBy);
        Assert.Equal(receivedAt, outcome.ReceivedAt);
        await using var verify = f.CreateDbContext();
        Assert.Equal(8, (await verify.LabSpecimens.SingleAsync(x => x.ID == tube)).ReceivedBy);
        Assert.Equal(3, await verify.LabSpecimenEvents.CountAsync(x => x.SpecimenID == tube));
    }

    [Fact]
    public async Task Rejected_and_unknown_tubes_change_nothing()
    {
        var f = await LabSpecimenWorkflowTests.SeedAsync(); var s = new LabSpecimenService(f);
        var tube = await s.CreateAsync(5201, "Serum", [new(11, 1)], 7);
        await s.TransitionAsync(tube, "Reject", 7, "Haemolysed");

        var rejected = await s.ScanReceiveAsync(await BarcodeAsync(f, tube), 9);
        var unknown = await s.ScanReceiveAsync("2612319999", 9);

        Assert.Equal(TubeScanResult.Unusable, rejected.Result);
        Assert.Equal("Rejected", rejected.Status);
        Assert.Equal(TubeScanResult.NotFound, unknown.Result);
        await using var db = f.CreateDbContext();
        var row = await db.LabSpecimens.SingleAsync(x => x.ID == tube);
        Assert.Equal("Rejected", row.Status);
        Assert.Null(row.ReceivedBy);
    }

    private static async Task<string> BarcodeAsync(LabSpecimenWorkflowTests.Factory f, long tube)
    {
        await using var db = f.CreateDbContext();
        return await db.LabSpecimens.Where(x => x.ID == tube).Select(x => x.Barcode).SingleAsync();
    }
}
