using HPM.Web.Data;
using HPM.Web.Data.Entities;
using HPM.Web.Services;
using Microsoft.EntityFrameworkCore;

namespace HPM.Web.Tests;

public sealed class SampleCollectionHistoryTests
{
    private static HpmDbContext Database() => new(new DbContextOptionsBuilder<HpmDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString())
        .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning)).Options);
    private static CashMemoDInvestigation Bill(long id) => new()
    {
        ID = id, ModuleID = 2, PatientID = "P001", PatientName = "Example Patient", Contact = "01700000000",
        TransDate = new(2026, 11, 1), Items = [new() { ID = id * 10, TestID = 1, Quantity = 1, Rate = 100 }]
    };

    [Fact]
    public async Task Collected_finds_old_received_and_published_records_before_paging()
    {
        await using var db = Database();
        db.EmergencyMemos.AddRange(Enumerable.Range(1, 305).Select(i => Bill(i)));
        db.LabSampleCollections.AddRange(
            new() { ID = 1, MemoID = 1, ServiceID = 1, Status = "Completed", CollectedAt = new(2026, 12, 1, 23, 59, 59) },
            new() { ID = 2, MemoID = 2, ServiceID = 1, Status = "Received", CollectedAt = new(2026, 12, 2) },
            new() { ID = 3, MemoID = 3, ServiceID = 1, Status = "Collected", CollectedAt = new(2026, 12, 2) });
        await db.SaveChangesAsync();
        var query = SampleCollectionHistoryQuery.Apply(db, [1], "Collected", "", null, null);
        Assert.Equal(new long[] { 3, 2, 1 }, await query.OrderByDescending(x => x.ID).Take(50).Select(x => x.ID).ToArrayAsync());
        Assert.Equal(1, await SampleCollectionHistoryQuery.Apply(db, [1], "Completed", "", null, null).CountAsync());
        Assert.Equal(1, await SampleCollectionHistoryQuery.Apply(db, [1], "Received", "", null, null).CountAsync());
        Assert.Equal(302, await SampleCollectionHistoryQuery.Apply(db, [1], "Pending", "", null, null).CountAsync());
        // Uses collection date rather than November's bill date; the To date includes the whole day.
        Assert.Equal(1, await SampleCollectionHistoryQuery.Apply(db, [1], "Collected", "", new(2026, 12, 1), new(2026, 12, 1)).CountAsync());
        Assert.Empty(await SampleCollectionHistoryQuery.Apply(db, [2], "all", "", null, null).ToListAsync());
    }

    [Fact]
    public async Task Tube_only_collections_and_patient_bill_barcode_search_remain_available()
    {
        await using var db = Database();
        db.EmergencyMemos.Add(Bill(10));
        db.LabSpecimens.Add(new() { ID = 20, MemoID = 10, PatientID = "P001", SpecimenType = "EDTA", Status = "Received",
            CollectedAt = new(2026, 12, 2), Tests = [new() { ID = 1, MemoItemID = 100, ServiceID = 1 }] });
        await db.SaveChangesAsync();
        foreach (var term in new[] { "D10", "example", "P001", "01700000000", LabTubeCode.Encode(20), "SMP-10-1" })
            Assert.Equal(10, (await SampleCollectionHistoryQuery.Apply(db, [1], "Collected", term, null, null).SingleAsync()).ID);
        Assert.Empty(await SampleCollectionHistoryQuery.Apply(db, [1], "Pending", "", null, null).ToListAsync());
        Assert.Empty(await SampleCollectionHistoryQuery.Apply(db, [1], "Collected", "other patient", null, null).ToListAsync());
    }

    [Theory]
    [InlineData("all")]
    [InlineData("Collected")]
    [InlineData("Completed")]
    [InlineData("Pending")]
    public void History_filters_translate_to_sql_server_without_connecting(string status)
    {
        using var db = new HpmDbContext(new DbContextOptionsBuilder<HpmDbContext>()
            .UseSqlServer("Server=localhost;Database=TranslationOnly;Integrated Security=true;TrustServerCertificate=true").Options);
        var sql = SampleCollectionHistoryQuery.Apply(db, [1, 2], status, "Example", null, null)
            .OrderByDescending(x => x.ID).Skip(50).Take(50).ToQueryString();
        Assert.Contains("OFFSET", sql);
        Assert.Contains("EXISTS", sql);
    }
}
