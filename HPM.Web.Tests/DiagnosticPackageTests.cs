using HPM.Web.Data;
using HPM.Web.Data.Entities;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace HPM.Web.Tests;

public sealed class DiagnosticPackageTests
{
    [Fact]
    public void Fixed_fee_preserves_regular_prices_and_refunds_the_net_amount()
    {
        var package = new DiagnosticPackage
        {
            Id = 14, Name = "Whole Body Screening", Fee = 8000m,
            Items = [new() { ServiceId = 1 }, new() { ServiceId = 2, Quantity = 2 }]
        };
        var test = new Service { ID = 1, SaleRate = 9000m, DiagnosticType = DiagnosticTestRouting.Pathology,
            DiscountType = "Percent", DiscountValue = 25m };
        var material = new Service { ID = 2, SaleRate = 1500m, DiagnosticType = DiagnosticTestRouting.Material };

        var lines = DiagnosticPackagePricing.BuildLines(package, new Dictionary<int, Service> { [1] = test, [2] = material });

        Assert.Equal(12000m, lines.Sum(x => x.Rate * x.Quantity));
        Assert.Equal(4000m, lines.Sum(x => x.DiscountAmount));
        Assert.All(lines, line => Assert.Equal("Whole Body Screening", line.PackageName));
        Assert.Equal(8000m, DiagnosticBillDiscount.ReturnValue(lines, 4000m, lines.Select(x => (x, x.Quantity))));
        Assert.Equal(1000m, DiagnosticBillDiscount.ReturnValue(lines, 4000m, [(lines[1], 1)]));
        Assert.True(DiagnosticTestRouting.RequiresSampleCollection(test));
        Assert.False(DiagnosticTestRouting.RequiresSampleCollection(material));
        Assert.False(DiagnosticTestRouting.IsImaging(material));
    }

    [Fact]
    public void Offer_rounding_finishes_at_the_exact_fee_with_many_small_items()
    {
        var package = new DiagnosticPackage { Fee = .05m };
        var services = new Dictionary<int, Service>();
        for (var i = 1; i <= 40; i++)
        {
            package.Items.Add(new() { ServiceId = i });
            services[i] = new() { ID = i, SaleRate = .01m };
        }

        var lines = DiagnosticPackagePricing.BuildLines(package, services);

        Assert.Equal(.05m, lines.Sum(x => x.Rate * x.Quantity - x.DiscountAmount));
        Assert.All(lines, line => Assert.InRange(line.DiscountAmount, 0m, .01m));
    }

    [GatewaySqlFact]
    public async Task Package_migration_persists_snapshots_and_decimal_rates_on_sql_server()
    {
        var connection = new SqlConnectionStringBuilder(Environment.GetEnvironmentVariable("HPM_GATEWAY_TEST_SERVER"))
        {
            InitialCatalog = "HpmPackages_" + Guid.NewGuid().ToString("N") + "_AutomatedTests"
        };
        var options = new DbContextOptionsBuilder<HpmDbContext>().UseSqlServer(connection.ConnectionString).Options;
        await using var db = new HpmDbContext(options);
        try
        {
            await db.Database.MigrateAsync();
            await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO [Service] ([Name], [Diagnostic_Type], [Sale_Rate]) VALUES
                (N'Package CBC', N'Pathology', 150.25), (N'Package Material', N'Material', 10.10)
                """);
            var services = await db.Services.Where(x => x.Name!.StartsWith("Package "))
                .Select(x => new Service { ID = x.ID, DiagnosticType = x.DiagnosticType, SaleRate = x.SaleRate })
                .ToDictionaryAsync(x => x.ID);
            var package = new DiagnosticPackage
            {
                Name = "Screening", Fee = 135.45m,
                Items = services.Keys.Select(x => new DiagnosticPackageItem { ServiceId = x }).ToList()
            };
            db.DiagnosticPackages.Add(package);
            await db.SaveChangesAsync();
            var lines = DiagnosticPackagePricing.BuildLines(package, services);
            for (var i = 0; i < lines.Count; i++) lines[i].SLNo = i + 1;
            var bill = new CashMemoDInvestigation { PatientName = "Package test", Total = 160.35m, Discount = 24.90m, Items = lines };
            db.EmergencyMemos.Add(bill);
            await db.SaveChangesAsync();

            package.Name = "Renamed package";
            package.Fee = 140m;
            await db.SaveChangesAsync();
            var saved = await db.EmergencyMemos.AsNoTracking().Include(x => x.Items).SingleAsync(x => x.ID == bill.ID);
            Assert.All(saved.Items, x => Assert.Equal("Screening", x.PackageName));
            Assert.Contains(saved.Items, x => x.Rate == 150.25m);
            Assert.Contains(saved.Items, x => x.Rate == 10.10m);
            Assert.Equal(24.90m, saved.Items.Sum(x => x.DiscountAmount));
            Assert.Equal(135.45m, saved.Items.Sum(x => x.Rate * x.Quantity - x.DiscountAmount));
        }
        finally { await db.Database.EnsureDeletedAsync(); }
    }
}
