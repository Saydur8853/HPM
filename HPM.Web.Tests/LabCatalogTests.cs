using HPM.Web.Data;
using HPM.Web.Data.Entities;
using HPM.Web.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace HPM.Web.Tests;

public sealed class LabCatalogTests
{
    private static (LabCatalogService Catalog, string Path) Create(LabSpecimenWorkflowTests.Factory f)
    {
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"hpm-catalog-{Guid.NewGuid():N}.json");
        var services = new ServiceCollection().AddSingleton<IDbContextFactory<HpmDbContext>>(f).BuildServiceProvider();
        return (new LabCatalogService(path, services, NullLogger<LabCatalogService>.Instance), path);
    }

    [Fact]
    public async Task Export_then_restore_brings_back_a_deleted_layout_without_touching_configured_tests()
    {
        var f = await LabSpecimenWorkflowTests.SeedAsync();
        await using (var db = f.CreateDbContext())
        {
            db.LabReportSettings.Add(new LabReportSetting { ServiceID = 41, Department = "Biochemistry", LayoutStatus = "Draft", LayoutNote = "Check kit" });
            db.LabTestParameters.Add(new LabTestParameter { ServiceID = 41, ParameterName = "Comment", SortOrder = 2, IsOptional = true });
            await db.SaveChangesAsync();
        }
        var (catalog, path) = Create(f);
        try
        {
            await catalog.ExportAsync();
            var saved = catalog.Find(41)!;
            Assert.Equal(["ALT", "Comment"], saved.Parameters.Select(x => x.Name));
            Assert.Equal("Biochemistry", saved.Department);
            Assert.Equal("Check kit", saved.ReviewNote);

            await using (var db = f.CreateDbContext())
            {
                db.LabTestParameters.RemoveRange(db.LabTestParameters.Where(x => x.ServiceID == 41));
                (await db.LabTestParameters.SingleAsync(x => x.ServiceID == 42)).Unit = "µmol/L";
                await db.SaveChangesAsync();
            }
            await using (var db = f.CreateDbContext())
                Assert.Equal(1, await catalog.RestoreMissingAsync(db));

            await using var check = f.CreateDbContext();
            var restored = await check.LabTestParameters.Where(x => x.ServiceID == 41).OrderBy(x => x.SortOrder).ToListAsync();
            Assert.Equal(["ALT", "Comment"], restored.Select(x => x.ParameterName));
            Assert.True(restored[1].IsOptional);
            // A test that still has parameters keeps the database version, never the file's.
            Assert.Equal("µmol/L", (await check.LabTestParameters.SingleAsync(x => x.ServiceID == 42)).Unit);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task Saving_a_parameter_through_the_app_updates_the_json_file_automatically()
    {
        var f = await LabSpecimenWorkflowTests.SeedAsync();
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"hpm-catalog-{Guid.NewGuid():N}.json");
        var services = new ServiceCollection().AddSingleton<IDbContextFactory<HpmDbContext>>(f)
            .AddSingleton(sp => new LabCatalogService(path, sp, NullLogger<LabCatalogService>.Instance))
            .AddSingleton<LabCatalogSaveInterceptor>().BuildServiceProvider();
        var catalog = services.GetRequiredService<LabCatalogService>();
        try
        {
            await catalog.ExportAsync();
            var options = new DbContextOptionsBuilder<HpmDbContext>().UseInMemoryDatabase(f.Name, LabSpecimenWorkflowTests.Factory.Root).ConfigureWarnings(x => x.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning))
                .AddInterceptors(services.GetRequiredService<LabCatalogSaveInterceptor>()).Options;
            await using (var db = new HpmDbContext(options))
            {
                (await db.LabTestParameters.SingleAsync(x => x.ServiceID == 42)).ReferenceRange = "0.7 - 1.3";
                await db.SaveChangesAsync();
            }
            for (var i = 0; i < 50 && catalog.Find(42)?.Parameters.Single().ReferenceRange != "0.7 - 1.3"; i++) await Task.Delay(100);
            Assert.Equal("0.7 - 1.3", catalog.Find(42)!.Parameters.Single().ReferenceRange);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task Restore_without_a_catalog_file_changes_nothing()
    {
        var f = await LabSpecimenWorkflowTests.SeedAsync();
        var (catalog, _) = Create(f);
        await using var db = f.CreateDbContext();
        Assert.Equal(0, await catalog.RestoreMissingAsync(db));
        Assert.Null(catalog.Find(41));
    }

    [Fact]
    public void Shipped_catalog_file_is_valid_and_covers_the_lab_tests() => CheckShippedCatalog();

    [Fact]
    public Task Starter_seeds_an_empty_master_and_preserves_hospital_changes_on_reimport() => CheckStarterImportAsync();

    private static async Task CheckStarterImportAsync([System.Runtime.CompilerServices.CallerFilePath] string source = "")
    {
        var file = Path.Combine(Path.GetDirectoryName(source)!, "..", "HPM.Web", "App_Data", LabCatalogService.FileName);
        var factory = new LabSpecimenWorkflowTests.Factory();
        var starter = new DiagnosticStarterCatalogService(file, factory);
        var seeded = await starter.ImportAsync(onlyIfEmpty: true);
        Assert.True(seeded.Categories >= 10);
        Assert.Equal(1246, seeded.Tests);
        Assert.Equal(495, seeded.Layouts);

        await using (var db = factory.CreateDbContext())
        {
            Assert.All(await db.ServiceCategories.ToListAsync(), category => Assert.True(category.ID > 101));
            var iron = await db.Services.SingleAsync(x => x.Sku == "HPM-DIAG-4320");
            Assert.Equal(2500m, iron.SaleRate);
            Assert.Equal(400m, (await db.Services.SingleAsync(x => x.Name == "CBC")).SaleRate);
            Assert.Equal(600m, (await db.Services.SingleAsync(x => x.Sku == "HPM-DIAG-4206")).SaleRate);
            Assert.Contains(await db.LabTestParameters.Where(x => x.ServiceID == iron.ID).ToListAsync(), x => x.ParameterName == "Serum Iron");
            var priced = await db.Services.FirstAsync(x => x.SaleRate.HasValue);
            priced.SaleRate = 12345m;
            await db.SaveChangesAsync();
        }

        Assert.Equal(0, (await starter.ImportAsync(onlyIfEmpty: false)).Tests);
        Assert.Equal(0, (await starter.ImportAsync(onlyIfEmpty: true)).Tests);
        var snapshot = System.Text.Json.JsonSerializer.Deserialize<LabCatalogService.Catalog>(await starter.ExportAsync(),
            new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        Assert.Contains(snapshot!.Tests, x => x.Service?.SaleRate == 12345m);
    }

    [Fact]
    public async Task Explicit_apply_links_an_existing_test_across_categories_without_replacing_its_id()
    {
        var factory = new LabSpecimenWorkflowTests.Factory();
        await using (var db = factory.CreateDbContext())
        {
            db.ServiceCategories.Add(new ServiceCategory { ID = 300, Name = "Existing Laboratory", DiagnosticType = "Pathology" });
            db.Services.Add(new Service { ID = 9001, Name = "COMPLETE URINE STUDY (URINER/E", CategoryID = 300, SaleRate = 25m });
            db.LabTestParameters.Add(new LabTestParameter { ID = 1100, ServiceID = 9001, ParameterName = "Urobilinogen" });
            await db.SaveChangesAsync();
        }

        var file = ShippedCatalogPath();
        var starter = new DiagnosticStarterCatalogService(file, factory);
        var applied = await starter.ImportAsync(onlyIfEmpty: false, updateExisting: true);
        Assert.Equal(1245, applied.Tests);
        Assert.True(applied.Updated > 0);
        await using var check = factory.CreateDbContext();
        var service = await check.Services.SingleAsync(x => x.Sku == "HPM-DIAG-3862");
        Assert.Equal(9001, service.ID);
        Assert.Equal(300, service.CategoryID);
        Assert.Equal(400m, service.SaleRate);
        var urobilinogen = await check.LabTestParameters.SingleAsync(x => x.ID == 1100);
        Assert.Equal("mg/dL", urobilinogen.Unit);
        Assert.Equal("Normal (0.2 - 1.0 mg/dL)", urobilinogen.ReferenceRange);
        Assert.Equal(0, (await starter.ImportAsync(onlyIfEmpty: false, updateExisting: true)).Tests);
    }

    [Fact]
    public async Task Explicit_apply_does_not_duplicate_synonym_parameters_on_existing_tests()
    {
        var factory = new LabSpecimenWorkflowTests.Factory();
        await using (var db = factory.CreateDbContext())
        {
            db.ServiceCategories.Add(new ServiceCategory { ID = 301, Name = "Hematology", DiagnosticType = "Pathology" });
            db.Services.Add(new Service { ID = 9101, Name = "Blood Group & RH Factor", CategoryID = 301, SaleRate = 200m });
            db.LabTestParameters.AddRange(
                new LabTestParameter { ID = 1201, ServiceID = 9101, ParameterName = "ABO Blood Group", SortOrder = 1 },
                new LabTestParameter { ID = 1202, ServiceID = 9101, ParameterName = "Rh (D) Factor", SortOrder = 2 });
            await db.SaveChangesAsync();
        }

        var starter = new DiagnosticStarterCatalogService(ShippedCatalogPath(), factory);
        await starter.ImportAsync(onlyIfEmpty: false, updateExisting: true);

        await using var check = factory.CreateDbContext();
        var bgParams = await check.LabTestParameters.Where(x => x.ServiceID == 9101).OrderBy(x => x.SortOrder).ToListAsync();
        Assert.Equal(2, bgParams.Count);
        Assert.Equal("ABO Blood Group", bgParams[0].ParameterName);
        Assert.Equal("Rh (D) Factor", bgParams[1].ParameterName);
    }

    private static string ShippedCatalogPath([System.Runtime.CompilerServices.CallerFilePath] string source = "") =>
        Path.Combine(Path.GetDirectoryName(source)!, "..", "HPM.Web", "App_Data", LabCatalogService.FileName);

    private static void CheckShippedCatalog([System.Runtime.CompilerServices.CallerFilePath] string source = "")
    {
        var file = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(source)!, "..", "HPM.Web", "App_Data", LabCatalogService.FileName);
        Assert.True(File.Exists(file), file);
        var services = new ServiceCollection().BuildServiceProvider();
        var catalog = new LabCatalogService(file, services, NullLogger<LabCatalogService>.Instance);
        var iron = catalog.Find(4320);
        Assert.NotNull(iron);
        Assert.Contains(iron!.Parameters, x => x.Name == "Serum Iron" && x.Unit == "µg/dL");
        Assert.All(iron.Parameters, x => Assert.True(x.Name.Length <= 100));
    }
}
