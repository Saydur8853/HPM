using HPM.Web.Data;
using HPM.Web.Data.Entities;
using HPM.Web.Services;
using Microsoft.EntityFrameworkCore;

namespace HPM.Web.Tests;

public sealed class SampleCollectionHistoryTests
{
    private static HpmDbContext Database(bool seedServices = true)
    {
        var db = new HpmDbContext(new DbContextOptionsBuilder<HpmDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning)).Options);
        if (seedServices)
        {
            db.Services.AddRange(new Service { ID = 1, Name = "CBC" }, new Service { ID = 2, Name = "ESR" });
            db.SaveChanges();
            db.ChangeTracker.Clear();
        }
        return db;
    }

    // The page passes the pathology IDs as a SQL sub-query; tests pick the IDs explicitly.
    private static IQueryable<int> Ids(HpmDbContext db, params int[] ids) =>
        db.Services.Where(s => ids.Contains(s.ID)).Select(s => s.ID);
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
        var query = SampleCollectionHistoryQuery.Apply(db, Ids(db, 1), "Collected", "", null, null);
        Assert.Equal(new long[] { 3, 2, 1 }, await query.OrderByDescending(x => x.ID).Take(50).Select(x => x.ID).ToArrayAsync());
        Assert.Equal(1, await SampleCollectionHistoryQuery.Apply(db, Ids(db, 1), "Completed", "", null, null).CountAsync());
        Assert.Equal(1, await SampleCollectionHistoryQuery.Apply(db, Ids(db, 1), "Received", "", null, null).CountAsync());
        Assert.Equal(302, await SampleCollectionHistoryQuery.Apply(db, Ids(db, 1), "Pending", "", null, null).CountAsync());
        // Uses collection date rather than November's bill date; the To date includes the whole day.
        Assert.Equal(1, await SampleCollectionHistoryQuery.Apply(db, Ids(db, 1), "Collected", "", new(2026, 12, 1), new(2026, 12, 1)).CountAsync());
        Assert.Empty(await SampleCollectionHistoryQuery.Apply(db, Ids(db, 2), "all", "", null, null).ToListAsync());
    }

    [Fact]
    public async Task Tube_only_collections_and_patient_bill_barcode_search_remain_available()
    {
        await using var db = Database();
        db.EmergencyMemos.Add(Bill(10));
        db.LabSpecimens.Add(new() { ID = 20, Barcode = LabTubeCode.Legacy(20), MemoID = 10, PatientID = "P001", SpecimenType = "EDTA", Status = "Received",
            CollectedAt = new(2026, 12, 2), Tests = [new() { ID = 1, MemoItemID = 100, ServiceID = 1 }] });
        await db.SaveChangesAsync();
        foreach (var term in new[] { "D10", "example", "P001", "01700000000", LabTubeCode.Legacy(20), "SMP-10-1" })
            Assert.Equal(10, (await SampleCollectionHistoryQuery.Apply(db, Ids(db, 1), "Collected", term, null, null).SingleAsync()).ID);
        Assert.Empty(await SampleCollectionHistoryQuery.Apply(db, Ids(db, 1), "Pending", "", null, null).ToListAsync());
        Assert.Empty(await SampleCollectionHistoryQuery.Apply(db, Ids(db, 1), "Collected", "other patient", null, null).ToListAsync());
    }

    [Theory]
    [InlineData("all")]
    [InlineData("Collected")]
    [InlineData("Completed")]
    [InlineData("Pending")]
    [InlineData("AwaitingReceipt")]
    [InlineData("Rejected")]
    [InlineData("Replaced")]
    public void History_filters_translate_to_sql_server_without_connecting(string status)
    {
        using var db = new HpmDbContext(new DbContextOptionsBuilder<HpmDbContext>()
            .UseSqlServer("Server=localhost;Database=TranslationOnly;Integrated Security=true;TrustServerCertificate=true").Options);
        var sql = SampleCollectionHistoryQuery.Apply(db, Ids(db, 1, 2), status, "Example", null, null)
            .OrderByDescending(x => x.ID).Skip(50).Take(50).ToQueryString();
        Assert.Contains("OFFSET", sql);
        Assert.Contains("EXISTS", sql);
    }

    [Fact]
    public async Task Queue_groups_tests_per_tube_and_keeps_unallocated_repeats_visible()
    {
        await using var db = Database();
        var bill = Bill(10);
        bill.Items[0].Quantity = 2;
        bill.Items.Add(new() { ID = 101, TestID = 2, Quantity = 1 });
        db.EmergencyMemos.Add(bill);
        var tube = new LabSpecimen { ID = 20, Barcode = LabTubeCode.Legacy(20), MemoID = 10, PatientID = "P001", SpecimenType = "Serum", Status = "Collected",
            CollectedAt = new(2026, 12, 2), Tests = [
                new() { ID = 1, MemoItemID = 100, ServiceID = 1, Occurrence = 1 },
                new() { ID = 2, MemoItemID = 101, ServiceID = 2, Occurrence = 1 }] };
        db.LabSpecimens.Add(tube);
        db.LabSampleCollections.Add(new() { MemoID = 10, ServiceID = 1, Status = "Collected", CollectedAt = tube.CollectedAt });
        await db.SaveChangesAsync();
        var rows = SampleCollectionQueue.Build([bill], Services(), [tube], await db.LabSampleCollections.ToListAsync());
        Assert.Equal(2, rows.Count);
        var grouped = Assert.Single(rows.Where(x => x.TubeID != null));
        Assert.Equal(2, grouped.Tests.Count);
        Assert.Equal(bill.TransDate, grouped.TransDate);
        Assert.Contains("tube=20", grouped.DetailsUrl);
        var pending = Assert.Single(rows.Where(x => x.Status == "Pending"));
        Assert.Equal(2, Assert.Single(pending.Tests).Occurrence);
        Assert.Equal(10, (await SampleCollectionHistoryQuery.Apply(db, Ids(db, 1, 2), "Pending", "", null, null).SingleAsync()).ID);
        Assert.True(grouped.Matches("AwaitingReceipt", tube.Barcode, new(2026, 12, 2), new(2026, 12, 2)));
        Assert.False(grouped.Matches("all", "", new(2026, 11, 1), new(2026, 11, 1)));
    }

    [Fact]
    public async Task Rejected_and_replacement_tubes_override_stale_legacy_status_in_rows_and_sql_filters()
    {
        await using var db = Database();
        var bill = Bill(10);
        db.EmergencyMemos.Add(bill);
        var rejected = new LabSpecimen { ID = 20, Barcode = LabTubeCode.Legacy(20), MemoID = 10, PatientID = "P001", SpecimenType = "Serum", Status = "Rejected",
            CollectedAt = new(2026, 12, 2), Tests = [new() { ID = 1, MemoItemID = 100, ServiceID = 1, Occurrence = 1 }] };
        db.LabSpecimens.Add(rejected);
        var stale = new LabSampleCollection { MemoID = 10, ServiceID = 1, Status = "Completed", CollectedAt = new(2026, 12, 2), CompletedAt = new(2026, 12, 2) };
        db.LabSampleCollections.Add(stale);
        await db.SaveChangesAsync();
        var row = Assert.Single(SampleCollectionQueue.Build([bill], Services(), [rejected], [stale]));
        Assert.Equal("Rejected", row.Status);
        Assert.Null(row.CompletedAt);
        Assert.False(row.Matches("Collected", "", null, null));
        Assert.False(row.Matches("Completed", "", null, null));
        Assert.Single(await SampleCollectionHistoryQuery.Apply(db, Ids(db, 1), "Rejected", "", null, null).ToListAsync());
        Assert.Empty(await SampleCollectionHistoryQuery.Apply(db, Ids(db, 1), "Completed", "", null, null).ToListAsync());
        Assert.Empty(await SampleCollectionHistoryQuery.Apply(db, Ids(db, 1), "Collected", "", null, null).ToListAsync());

        rejected.Status = "Replaced";
        var replacement = new LabSpecimen { ID = 21, Barcode = LabTubeCode.Legacy(21), MemoID = 10, PatientID = "P001", ReplacesID = 20, SpecimenType = "Serum",
            Tests = [new() { ID = 2, MemoItemID = 100, ServiceID = 1, Occurrence = 1 }] };
        db.LabSpecimens.Add(replacement);
        await db.SaveChangesAsync();
        var rows = SampleCollectionQueue.Build([bill], Services(), [replacement, rejected], [stale]);
        Assert.Equal("Pending", Assert.Single(rows.Where(x => x.TubeID == 21)).Status);
        Assert.Single(await SampleCollectionHistoryQuery.Apply(db, Ids(db, 1), "Pending", "", null, null).ToListAsync());
        Assert.Empty(await SampleCollectionHistoryQuery.Apply(db, Ids(db, 1), "Completed", "", null, null).ToListAsync());
    }

    [Fact]
    public async Task Sql_pathology_subquery_matches_the_routing_rule()
    {
        await using var db = Database(seedServices: false);
        ServiceCategory[] categories =
        [
            new() { ID = 8, Name = "Biochemistry" },                            // legacy pathology id
            new() { ID = 500, Name = "Clinical Laboratory" },                    // name rule
            new() { ID = 501, Name = "X-Ray" },                                  // imaging
            new() { ID = 502, Name = "Hormone", DiagnosticType = "Pathology" },  // explicit category type
            new() { ID = 41, Name = "Old pathology", DiagnosticType = "Imaging" } // explicit type wins over id
        ];
        string?[] types = [null, "", "Pathology", "Imaging", "Procedure", "Material", "Other"];
        int?[] categoryIds = [null, 8, 500, 501, 502, 41, 999];
        var id = 0;
        var services = (from t in types from c in categoryIds select new Service { ID = ++id, Name = $"S{id}", DiagnosticType = t, CategoryID = c }).ToList();
        db.ServiceCategories.AddRange(categories);
        db.Services.AddRange(services);
        await db.SaveChangesAsync();

        var byId = categories.ToDictionary(x => x.ID);
        var expected = services.Where(s => DiagnosticTestRouting.IsPathology(s, s.CategoryID.HasValue ? byId.GetValueOrDefault(s.CategoryID.Value) : null))
            .Select(s => s.ID).OrderBy(x => x).ToArray();
        var pathologyCategoryIds = categories.Where(c => DiagnosticTestRouting.ResolveCategoryType(c) == DiagnosticTestRouting.Pathology).Select(c => c.ID).ToArray();
        var actual = await SampleCollectionHistoryQuery.PathologyServiceIds(db, pathologyCategoryIds).OrderBy(x => x).ToArrayAsync();
        Assert.NotEmpty(expected);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Pathology_subquery_is_sent_as_sql_not_an_inline_id_list()
    {
        using var db = new HpmDbContext(new DbContextOptionsBuilder<HpmDbContext>()
            .UseSqlServer("Server=localhost;Database=TranslationOnly;Integrated Security=true;TrustServerCertificate=true",
                sql => sql.UseCompatibilityLevel(110)).Options);
        var ids = SampleCollectionHistoryQuery.PathologyServiceIds(db, [8, 41]);
        var sql = SampleCollectionHistoryQuery.Apply(db, ids, "all", "", null, null)
            .OrderByDescending(x => x.ID).Skip(0).Take(50).ToQueryString();
        Assert.Contains("FROM [Service]", sql);
        Assert.True(sql.Length < 12000, $"SQL is {sql.Length} characters");
    }

    private static Dictionary<int, Service> Services() => new()
    {
        [1] = new() { ID = 1, Name = "CBC", DiagnosticType = "Pathology" },
        [2] = new() { ID = 2, Name = "ESR", DiagnosticType = "Pathology" }
    };
}
