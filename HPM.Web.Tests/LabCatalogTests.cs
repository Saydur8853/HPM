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
