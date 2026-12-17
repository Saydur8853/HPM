using HPM.Web.Data;
using HPM.Web.Data.Entities;
using HPM.Web.Services;
using Microsoft.EntityFrameworkCore;

namespace HPM.Web.Tests;

public sealed class PatientIdGeneratorTests
{
    private sealed class Factory : IDbContextFactory<HpmDbContext>
    {
        private readonly DbContextOptions<HpmDbContext> options = new DbContextOptionsBuilder<HpmDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning)).Options;
        public HpmDbContext CreateDbContext() => new(options);
    }

    private static async Task<string> RegisterAsync(Factory factory, string name)
    {
        await using var db = factory.CreateDbContext();
        var id = await PatientIdGenerator.NextAsync(db);
        db.Registrations.Add(new() { PatientID = id, Name = name, Sex = "Female" });
        await db.SaveChangesAsync();
        return id;
    }

    [Fact]
    public async Task Running_serial_never_reuses_a_deleted_number_and_keeps_the_deleted_row()
    {
        var factory = new Factory();
        Assert.Equal("P0000000001", await RegisterAsync(factory, "One"));
        Assert.Equal("P0000000002", await RegisterAsync(factory, "Two"));
        await using (var db = factory.CreateDbContext())
        {
            var two = await db.Registrations.SingleAsync(x => x.PatientID == "P0000000002");
            two.IsDeleted = true; two.DeletedAt = DateTime.Now; two.DeletedBy = "admin";
            two.DeleteReason = PatientDeleteReasons.Compose("Wrong entry", "typed twice");
            await db.SaveChangesAsync();
        }
        Assert.Equal("P0000000003", await RegisterAsync(factory, "Three"));

        await using var check = factory.CreateDbContext();
        Assert.Equal(new[] { "P0000000001", "P0000000003" }, await check.Registrations.OrderBy(x => x.PatientID).Select(x => x.PatientID).ToArrayAsync());
        var deleted = await check.Registrations.IgnoreQueryFilters().SingleAsync(x => x.IsDeleted);
        Assert.Equal("Wrong entry: typed twice", deleted.DeleteReason);
        Assert.Equal(3, (await check.NumberCounters.SingleAsync()).LastValue);

        var service = new PatientDocumentService(factory);
        var (active, activeTotal) = await service.PageAsync("", 1, 10);
        Assert.Equal(2, activeTotal); Assert.DoesNotContain(active, x => x.PatientID == "P0000000002");
        var (gone, goneTotal) = await service.DeletedPageAsync("", 1, 10);
        Assert.Equal(1, goneTotal); Assert.Equal("P0000000002", Assert.Single(gone).PatientID);
        Assert.Equal("admin", gone[0].DeletedBy);
        Assert.Equal(1, (await service.DeletedPageAsync("typed", 1, 10)).Total);
        Assert.Equal(1, (await service.DeletedPageAsync("2", 1, 10)).Total); // short serial
        Assert.Equal("P0000000003", Assert.Single((await service.PageAsync("3", 1, 10)).Rows).PatientID);
    }

    [Fact]
    public async Task Generator_skips_a_number_an_older_record_holds_and_counts_within_one_save()
    {
        var factory = new Factory();
        await using (var db = factory.CreateDbContext())
        {
            db.Registrations.Add(new() { PatientID = "P0000000001", Name = "Imported", Sex = "Male" });
            await db.SaveChangesAsync();
        }
        await using var work = factory.CreateDbContext();
        var first = await PatientIdGenerator.NextAsync(work);
        work.Registrations.Add(new() { PatientID = first, Name = "A", Sex = "Male" });
        var second = await PatientIdGenerator.NextAsync(work);
        Assert.Equal("P0000000002", first);
        Assert.Equal("P0000000003", second);
    }

    [Theory]
    [InlineData("25", "P0000000025")]
    [InlineData("P25", "P0000000025")]
    [InlineData("p0000000025", "P0000000025")]
    [InlineData("0", null)]
    [InlineData("P2612170001", "P2612170001")] // a full ID maps to itself
    [InlineData("Rahim", null)]
    [InlineData("", null)]
    public void Short_serial_expands_to_the_full_id(string text, string? expected) =>
        Assert.Equal(expected, PatientIdGenerator.FromShortSerial(text));

    [Fact]
    public void Delete_reason_needs_a_preset_and_other_needs_words()
    {
        Assert.Null(PatientDeleteReasons.Compose("", "anything"));
        Assert.Null(PatientDeleteReasons.Compose("Made up", ""));
        Assert.Equal("Management request", PatientDeleteReasons.Compose("Management request", " "));
        Assert.Equal("Patient / customer request: moved abroad", PatientDeleteReasons.Compose("Patient / customer request", " moved abroad "));
        Assert.Null(PatientDeleteReasons.Compose(PatientDeleteReasons.Other, "  "));
        Assert.Equal("Registered at the wrong branch", PatientDeleteReasons.Compose(PatientDeleteReasons.Other, "Registered at the wrong branch"));
    }
}
