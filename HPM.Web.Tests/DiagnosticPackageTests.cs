using System.Reflection;
using HPM.Web.Components.Pages;
using HPM.Web.Data;
using HPM.Web.Data.Entities;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;

namespace HPM.Web.Tests;

public sealed class DiagnosticPackageTests
{
    private const BindingFlags BillingMembers = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private static readonly Type BillingType = typeof(DiagnosticBilling);

    [Fact]
    public async Task Exact_package_code_in_test_dropdown_adds_breakdown_while_a_single_test_still_uses_add()
    {
        var factory = new PackageTestFactory();
        var test = new Service { ID = 1, Name = "CBC", SaleRate = 500m, DiagnosticType = DiagnosticTestRouting.Pathology };
        var material = new Service { ID = 2, Name = "Tube", SaleRate = 100m, DiagnosticType = DiagnosticTestRouting.Material };
        var extra = new Service { ID = 3, Name = "Glucose", SaleRate = 200m, DiagnosticType = DiagnosticTestRouting.Pathology };
        var package = new DiagnosticPackage
        {
            Id = 1, Name = "Screening", Fee = 400m,
            Items = [new() { ServiceId = test.ID }, new() { ServiceId = material.ID }]
        };
        var otherPackage = new DiagnosticPackage { Id = 10, Name = "Another screening", Fee = 50m };
        await using (var db = factory.CreateDbContext())
        {
            db.Services.AddRange(test, material, extra);
            db.DiagnosticPackages.AddRange(package, otherPackage);
            await db.SaveChangesAsync();
        }

        var (page, editor) = OpenBilling(factory, [otherPackage, package], [test, extra]);

        await ChooseAsync(page, "pkg-1");
        Assert.Equal(new[] { test.ID, material.ID }, editor.Items.Select(x => x.TestID));
        Assert.All(editor.Items, x => Assert.Equal(package.Id, x.PackageId));
        Assert.Equal(600m, editor.Total);
        Assert.Equal(200m, editor.Discount);
        Assert.Equal(400m, editor.Paid);

        await ChooseAsync(page, "Glucose");
        Assert.Equal(2, editor.Items.Count);
        await (Task)BillingType.GetMethod("AddItemAsync", BillingMembers)!.Invoke(page, null)!;
        Assert.Equal(extra.ID, editor.Items[^1].TestID);
        Assert.Null(editor.Items[^1].PackageId);
        Assert.Equal(600m, editor.Paid);
    }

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
    public async Task Choosing_package_adds_and_persists_decimal_lines_on_legacy_sql_server()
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
            await db.Database.ExecuteSqlRawAsync("ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = 110;");
            await db.Database.ExecuteSqlRawAsync("""
                IF COL_LENGTH('dbo.Service', 'Discount_Type') IS NULL
                    ALTER TABLE dbo.Service ADD Discount_Type nvarchar(15) NULL, Discount_Value numeric(18,2) NULL,
                        Discount_Start datetime2 NULL, Discount_End datetime2 NULL;
                INSERT INTO [Service] ([Name], [Diagnostic_Type], [Sale_Rate]) VALUES
                (N'Package CBC', N'Pathology', 150.25), (N'Package Material', N'Material', 10.10)
                """);
            var services = await db.Services.AsNoTracking().Where(x => x.Name!.StartsWith("Package ")).ToListAsync();
            var package = new DiagnosticPackage
            {
                Name = "Screening", Fee = 135.45m,
                Items = services.Select(x => new DiagnosticPackageItem { ServiceId = x.ID }).ToList()
            };
            db.DiagnosticPackages.Add(package);
            await db.SaveChangesAsync();
            var (page, bill) = OpenBilling(new PackageTestFactory(options), [package], services);
            await ChooseAsync(page, DiagnosticPackage.FormatCode(package.Id));
            Assert.Equal(2, bill.Items.Count);
            Assert.Equal(160.35m, bill.Total);
            Assert.Equal(135.45m, bill.Paid);
            var centers = await AccountingSetup.DiagnosticCentersAsync(db, bill.Items.Select(x => x.TestID));
            Assert.Equal(2, centers.Count);

            bill.PatientName = "Package test";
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

    private static (DiagnosticBilling Page, CashMemoDInvestigation Bill) OpenBilling(
        IDbContextFactory<HpmDbContext> factory, List<DiagnosticPackage> packages, List<Service> tests)
    {
        var page = new DiagnosticBilling();
        BillingType.GetProperty("DbFactory", BillingMembers)!.SetValue(page, factory);
        BillingType.GetProperty("Logger", BillingMembers)!.SetValue(page, NullLogger<DiagnosticBilling>.Instance);
        BillingType.GetField("billPackages", BillingMembers)!.SetValue(page, packages);
        BillingType.GetField("availableServices", BillingMembers)!.SetValue(page, tests);
        var bill = (CashMemoDInvestigation)BillingType.GetField("editor", BillingMembers)!.GetValue(page)!;
        return (page, bill);
    }

    private static async Task ChooseAsync(DiagnosticBilling page, string query)
    {
        BillingType.GetMethod("HandleTestSearchInput", BillingMembers)!.Invoke(page, [new ChangeEventArgs { Value = query }]);
        await (Task)BillingType.GetMethod("HandleTestSearchKeyDownAsync", BillingMembers)!.Invoke(page, [new KeyboardEventArgs { Key = "Enter" }])!;
    }

    private sealed class PackageTestFactory(DbContextOptions<HpmDbContext>? configuredOptions = null) : IDbContextFactory<HpmDbContext>
    {
        private readonly DbContextOptions<HpmDbContext> options = configuredOptions ?? new DbContextOptionsBuilder<HpmDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(warnings => warnings.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;

        public HpmDbContext CreateDbContext() => new(options);
    }
}
