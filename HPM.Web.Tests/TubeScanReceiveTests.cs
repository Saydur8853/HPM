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
    public async Task Pending_tube_scanned_in_the_lab_must_be_collected_first()
    {
        var f = await LabSpecimenWorkflowTests.SeedAsync(); var s = new LabSpecimenService(f);
        var tube = await s.CreateAsync(5201, "Serum", [new(11, 1)], 7);

        var outcome = await s.ScanReceiveAsync(await BarcodeAsync(f, tube), 9);

        Assert.Equal(TubeScanResult.NotCollected, outcome.Result);
        Assert.Equal(5201, outcome.MemoID);
        await using var db = f.CreateDbContext();
        var row = await db.LabSpecimens.SingleAsync(x => x.ID == tube);
        Assert.Equal("Pending", row.Status);
        Assert.Null(row.CollectedBy);
        Assert.Null(row.ReceivedBy);
        Assert.Equal(["Allocated"], await db.LabSpecimenEvents.Where(x => x.SpecimenID == tube).Select(x => x.Action).ToListAsync());
    }

    [Fact]
    public async Task Pending_tube_scanned_at_collection_is_collected_by_the_person_scanning()
    {
        var f = await LabSpecimenWorkflowTests.SeedAsync(); var s = new LabSpecimenService(f);
        var tube = await s.CreateAsync(5201, "Serum", [new(11, 1)], 7);

        var outcome = await s.ScanCollectAsync(" " + await BarcodeAsync(f, tube) + " ", 9);

        Assert.Equal(TubeScanResult.Collected, outcome.Result);
        Assert.Equal(9, outcome.CollectedBy);
        Assert.NotNull(outcome.CollectedAt);
        await using var db = f.CreateDbContext();
        var row = await db.LabSpecimens.SingleAsync(x => x.ID == tube);
        Assert.Equal("Collected", row.Status);
        Assert.Equal(9, row.CollectedBy);
        Assert.Null(row.ReceivedBy);
        Assert.Equal(["Allocated", "Collect"], await db.LabSpecimenEvents.Where(x => x.SpecimenID == tube).OrderBy(x => x.ID).Select(x => x.Action).ToListAsync());
        var tracking = await db.LabSampleCollections.SingleAsync(x => x.MemoID == 5201 && x.ServiceID == 41);
        Assert.Equal("Collected", tracking.Status);
        Assert.Equal(9, tracking.CollectedBy);

        var received = await s.ScanReceiveAsync(await BarcodeAsync(f, tube), 8);
        Assert.Equal(TubeScanResult.Received, received.Result);
        Assert.Equal(8, received.ReceivedBy);
    }

    [Fact]
    public async Task Collected_tube_scanned_again_at_collection_is_left_unchanged()
    {
        var f = await LabSpecimenWorkflowTests.SeedAsync(); var s = new LabSpecimenService(f);
        var tube = await s.CreateAsync(5201, "Serum", [new(11, 1)], 7);
        var code = await BarcodeAsync(f, tube);
        await s.ScanCollectAsync(code, 7);

        var again = await s.ScanCollectAsync(code, 9);

        Assert.Equal(TubeScanResult.AlreadyCollected, again.Result);
        Assert.Equal(7, again.CollectedBy);
        await s.TransitionAsync(tube, "Receive", 8);
        Assert.Equal(TubeScanResult.AlreadyCollected, (await s.ScanCollectAsync(code, 9)).Result);
        await using var db = f.CreateDbContext();
        var row = await db.LabSpecimens.SingleAsync(x => x.ID == tube);
        Assert.Equal("Received", row.Status);
        Assert.Equal(7, row.CollectedBy);
        Assert.Equal(3, await db.LabSpecimenEvents.CountAsync(x => x.SpecimenID == tube));
    }

    [Fact]
    public async Task Rejected_tube_scanned_at_collection_is_collected_again_with_the_new_time_and_collector()
    {
        var f = await LabSpecimenWorkflowTests.SeedAsync(); var s = new LabSpecimenService(f);
        var tube = await s.CreateAsync(5201, "Serum", [new(11, 1)], 7);
        var code = await BarcodeAsync(f, tube);
        await s.ScanCollectAsync(code, 7);
        await s.TransitionAsync(tube, "Receive", 8);
        await s.TransitionAsync(tube, "Reject", 8, "Haemolysed");
        DateTime? firstAt;
        await using (var before = f.CreateDbContext()) firstAt = (await before.LabSpecimens.SingleAsync(x => x.ID == tube)).CollectedAt;
        await Task.Delay(20);

        var outcome = await s.ScanCollectAsync(code, 9);

        Assert.Equal(TubeScanResult.Recollected, outcome.Result);
        await using var db = f.CreateDbContext();
        var row = await db.LabSpecimens.SingleAsync(x => x.ID == tube);
        Assert.Equal("Collected", row.Status);
        Assert.Equal(9, row.CollectedBy);
        Assert.True(row.CollectedAt > firstAt);
        Assert.Null(row.ReceivedAt);
        Assert.Null(row.ReceivedBy);
        var tracking = await db.LabSampleCollections.SingleAsync(x => x.MemoID == 5201 && x.ServiceID == 41);
        Assert.Equal(9, tracking.CollectedBy);
        Assert.Null(tracking.ReceivedBy);
        Assert.Equal("Recollect", await db.LabSpecimenEvents.Where(x => x.SpecimenID == tube).OrderByDescending(x => x.ID).Select(x => x.Action).FirstAsync());
    }

    [Fact]
    public async Task Replaced_tube_or_one_whose_tests_moved_to_another_tube_is_not_collected_again()
    {
        var f = await LabSpecimenWorkflowTests.SeedAsync(); var s = new LabSpecimenService(f);
        var replaced = await s.CreateAsync(5201, "Serum", [new(11, 1)], 7);
        await s.TransitionAsync(replaced, "Reject", 7, "Clotted");
        await s.CreateAsync(5201, "Serum", [new(11, 1)], 7, replacesId: replaced);
        var moved = await s.CreateAsync(5201, "Serum", [new(12, 1)], 7);
        await s.TransitionAsync(moved, "Reject", 7, "Clotted");
        await s.CreateAsync(5201, "Serum", [new(12, 1)], 7);

        var a = await s.ScanCollectAsync(await BarcodeAsync(f, replaced), 9);
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await s.ScanCollectAsync(await BarcodeAsync(f, moved), 9));

        Assert.Equal(TubeScanResult.Unusable, a.Result);
        Assert.Equal("Replaced", a.Status);
        await using var db = f.CreateDbContext();
        Assert.Equal("Rejected", (await db.LabSpecimens.SingleAsync(x => x.ID == moved)).Status);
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
