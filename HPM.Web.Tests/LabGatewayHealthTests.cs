using Hpm.LabIntegration;
using HPM.Web.Data;
using HPM.Web.Data.Entities;
using HPM.Web.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace HPM.Web.Tests;

public sealed class LabGatewayHealthTests
{
    private static readonly Guid GatewayId = Guid.Parse("2cb05c55-b263-4b04-b8ef-13cf5d66f36e");

    private static GatewayHealthReport Report(DateTimeOffset at, string overall = GatewayHealthStatus.Ok) => new()
    {
        Version = "0.3.0", MachineName = "LAB-PC", GeneratedAt = at, Overall = overall,
        Checks = [new() { Key = "sync", Title = "HPM Sync", Status = overall, Detail = "Off" }],
        Devices = [new() { DeviceId = "MAGLUMI800", Name = "MAGLUMI 800", Listener = "192.168.10.5:2001", Connected = true }],
        Sync = new() { Enabled = false, Pending = 1 }
    };

    [Fact]
    public void A_report_outside_the_limits_or_with_an_unknown_status_is_refused()
    {
        Assert.True(Report(DateTimeOffset.UtcNow).IsValid());
        Assert.False(Report(DateTimeOffset.UtcNow, "Broken").IsValid());

        var unknownCheck = Report(DateTimeOffset.UtcNow);
        unknownCheck.Checks[0].Status = "Maybe";
        Assert.False(unknownCheck.IsValid());

        var tooMany = Report(DateTimeOffset.UtcNow);
        tooMany.Checks = Enumerable.Range(0, 41).Select(i => new GatewayHealthCheck { Key = $"k{i}", Title = "t" }).ToList();
        Assert.False(tooMany.IsValid());

        var longDetail = Report(DateTimeOffset.UtcNow);
        longDetail.Checks[0].Detail = new string('x', 601);
        Assert.False(longDetail.IsValid());

        var nullItem = Report(DateTimeOffset.UtcNow);
        nullItem.Devices.Add(null!);
        Assert.False(nullItem.IsValid());
    }

    [Fact]
    public void The_worst_status_decides_the_overall_one()
    {
        Assert.Equal(GatewayHealthStatus.Ok, GatewayHealthStatus.Worst([]));
        Assert.Equal(GatewayHealthStatus.Warning, GatewayHealthStatus.Worst([GatewayHealthStatus.Ok, GatewayHealthStatus.Warning]));
        Assert.Equal(GatewayHealthStatus.Error, GatewayHealthStatus.Worst([GatewayHealthStatus.Error, GatewayHealthStatus.Warning, GatewayHealthStatus.Ok]));
    }

    [Fact]
    public async Task The_latest_report_is_kept_and_a_late_older_one_does_not_replace_it()
    {
        var factory = await SeedAsync();
        var service = new LabGatewayService(factory);
        var now = DateTimeOffset.UtcNow;

        await service.SaveHealthAsync(GatewayId, Report(now.AddMinutes(-1), GatewayHealthStatus.Warning), "103.30.29.103");
        await service.SaveHealthAsync(GatewayId, Report(now, GatewayHealthStatus.Error), "103.30.29.103");
        await service.SaveHealthAsync(GatewayId, Report(now.AddMinutes(-5)), "103.30.29.103");

        var status = Assert.Single(await service.ListStatusAsync());
        Assert.Equal(GatewayHealthStatus.Error, status.Health!.Overall);
        Assert.Equal("LAB-PC", status.Health.MachineName);
        Assert.Equal("103.30.29.103", status.Health.RemoteAddress);
        Assert.Equal(now, status.Report!.GeneratedAt);
        Assert.Equal("MAGLUMI800", Assert.Single(status.Report.Devices).DeviceId);
        Assert.Equal(1, status.Report.Sync.Pending);
    }

    [Fact]
    public async Task Status_lists_every_lab_pc_with_the_last_result_hpm_received_per_analyzer()
    {
        var factory = await SeedAsync();
        var older = DateTime.UtcNow.AddHours(-3);
        var newer = DateTime.UtcNow.AddMinutes(-2);
        await using (var db = factory.CreateDbContext())
        {
            db.LabGatewayClients.Add(new() { ID = Guid.NewGuid(), Name = "Spare PC", TokenHash = new string('B', 64) });
            db.LabGatewayIncomingResults.AddRange(
                Result("BC760", older), Result("BC760", newer), Result("BS240", older));
            await db.SaveChangesAsync();
        }

        var rows = await new LabGatewayService(factory).ListStatusAsync();
        Assert.Equal(2, rows.Count);
        var lab = Assert.Single(rows, x => x.Client.ID == GatewayId);
        Assert.Null(lab.Health);
        Assert.Equal(newer, lab.LastResultByDevice["BC760"]);
        Assert.Equal(older, lab.LastResultByDevice["BS240"]);
        Assert.Empty(Assert.Single(rows, x => x.Client.Name == "Spare PC").LastResultByDevice);
    }

    [Fact]
    public async Task An_invalid_report_is_not_stored()
    {
        var factory = await SeedAsync();
        await Assert.ThrowsAsync<ArgumentException>(() => new LabGatewayService(factory).SaveHealthAsync(GatewayId, Report(DateTimeOffset.UtcNow, "Broken"), null));
        await using var db = factory.CreateDbContext();
        Assert.Empty(db.LabGatewayHealth);
    }

    private static LabGatewayIncomingResult Result(string device, DateTime at) => new()
    {
        GatewayID = GatewayId, EventID = Guid.NewGuid(), PayloadHash = new string('C', 64), DeviceID = device,
        SampleID = "1000000009", TestCode = "TSH", Value = "1.03", Status = "Received", ReceivedAt = at
    };

    private static async Task<TestFactory> SeedAsync()
    {
        var factory = new TestFactory();
        await using var db = factory.CreateDbContext();
        db.LabGatewayClients.Add(new() { ID = GatewayId, Name = "Lab PC", TokenHash = new string('A', 64) });
        await db.SaveChangesAsync();
        return factory;
    }

    private sealed class TestFactory : IDbContextFactory<HpmDbContext>
    {
        private readonly string name = Guid.NewGuid().ToString();
        public HpmDbContext CreateDbContext() => new(new DbContextOptionsBuilder<HpmDbContext>().UseInMemoryDatabase(name)
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options);
    }
}
