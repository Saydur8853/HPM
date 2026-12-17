using HPM.Web.Data;
using HPM.Web.Data.Entities;
using HPM.Web.Security;
using HPM.Web.Services;
using Microsoft.EntityFrameworkCore;

namespace HPM.Web.Tests;

public sealed class SampleCollectorLogTests
{
    private sealed class Factory : IDbContextFactory<HpmDbContext>
    {
        private readonly DbContextOptions<HpmDbContext> options = new DbContextOptionsBuilder<HpmDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning)).Options;
        public HpmDbContext CreateDbContext() => new(options);
    }

    [Fact]
    public async Task Counts_per_collector_and_lists_their_tubes_latest_first()
    {
        var factory = new Factory();
        var day = new DateTime(2026, 12, 17);
        await using (var db = factory.CreateDbContext())
        {
            db.Users.AddRange(new AppUser { Id = 7, UserName = "rakib", DisplayName = "Rakib" }, new AppUser { Id = 8, UserName = "mitu", DisplayName = "Mitu" });
            db.EmergencyMemos.AddRange(new CashMemoDInvestigation { ID = 100, PatientName = "Farzana Yasmin", PatientID = "P0000000001" },
                new CashMemoDInvestigation { ID = 101, PatientName = "Ayan Ahmed", PatientID = "P0000000002" });
            LabSpecimen Tube(long id, long memo, int? by, DateTime? at, int? recBy = null, DateTime? recAt = null) => new()
            {
                ID = id, Barcode = $"26121700{id:00}", MemoID = memo, PatientID = memo == 100 ? "P0000000001" : "P0000000002",
                SpecimenType = "Blood", Status = recAt is null ? "Collected" : "Received", CollectedBy = by, CollectedAt = at, ReceivedBy = recBy, ReceivedAt = recAt
            };
            db.LabSpecimens.AddRange(
                Tube(1, 100, 7, day.AddHours(9)),
                Tube(2, 100, 7, day.AddHours(11), 8, day.AddHours(12)),
                Tube(3, 101, 8, day.AddHours(10)),
                Tube(4, 101, null, day.AddHours(13)),
                Tube(5, 101, 7, day.AddDays(-1).AddHours(23)), // the day before: outside the range
                Tube(6, 101, null, null));                      // not collected yet
            await db.SaveChangesAsync();
        }
        var log = new SampleCollectorLog(factory);

        var counts = await log.CountsAsync(SampleCollectorLog.Collected, day, day);
        Assert.Equal(new[] { ("Rakib", 2), ("Mitu", 1), ("Not recorded", 1) }, counts.Select(x => (x.UserName, x.Count)));

        var (rakib, rakibTotal) = await log.PageAsync(SampleCollectorLog.Collected, day, day, 7, false, null, 1, 20);
        Assert.Equal(2, rakibTotal);
        Assert.Equal(new[] { "2612170002", "2612170001" }, rakib.Select(x => x.Barcode)); // latest first
        Assert.Equal("Farzana Yasmin", rakib[0].PatientName);
        Assert.Equal("Rakib", rakib[0].UserName);

        var (all, allTotal) = await log.PageAsync(SampleCollectorLog.Collected, day, day, null, false, null, 1, 2);
        Assert.Equal(4, allTotal); Assert.Equal(new[] { "2612170004", "2612170002" }, all.Select(x => x.Barcode));
        Assert.Equal("Not recorded", all[0].UserName);
        Assert.Equal(1, (await log.PageAsync(SampleCollectorLog.Collected, day, day, null, true, null, 1, 20)).Total);
        Assert.Equal(2, (await log.PageAsync(SampleCollectorLog.Collected, day, day, null, false, "Ayan", 1, 20)).Total);
        Assert.Equal(2, (await log.PageAsync(SampleCollectorLog.Collected, day, day, null, false, "B00000100", 1, 20)).Total);
        Assert.Equal(3, (await log.PageAsync(SampleCollectorLog.Collected, day.AddDays(-1), day, 7, false, null, 1, 20)).Total);

        var received = await log.CountsAsync(SampleCollectorLog.Received, day, day);
        Assert.Equal(("Mitu", 1), (Assert.Single(received).UserName, received[0].Count));
        var (got, _) = await log.PageAsync(SampleCollectorLog.Received, day, day, 8, false, null, 1, 20);
        Assert.Equal(day.AddHours(12), Assert.Single(got).At);
    }
}
