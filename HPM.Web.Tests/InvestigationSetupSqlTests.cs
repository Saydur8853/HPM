using System.Security.Claims;
using HPM.Web.Components.Common;
using HPM.Web.Components.Pages;
using HPM.Web.Data;
using HPM.Web.Data.Entities;
using HPM.Web.Localization;
using HPM.Web.Security;
using HPM.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;

namespace HPM.Web.Tests;

public sealed class InvestigationSetupSqlTests
{
    [GatewaySqlFact]
    public async Task Investigation_list_and_bulk_upload_guide_load_with_categories_on_legacy_sql_server()
    {
        var connection = new SqlConnectionStringBuilder(Environment.GetEnvironmentVariable("HPM_GATEWAY_TEST_SERVER"))
        {
            InitialCatalog = "HpmInvestigation_" + Guid.NewGuid().ToString("N") + "_AutomatedTests"
        };
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMemoryCache();
        services.AddDbContextFactory<HpmDbContext>(options => options.UseSqlServer(connection.ConnectionString));
        services.AddIdentityCore<AppUser>().AddEntityFrameworkStores<HpmDbContext>();
        services.AddSingleton<HospitalSetupService>();
        services.AddSingleton<HospitalLicenseService>();
        services.AddSingleton<HospitalMasterCacheService>();
        services.AddSingleton<I18nService>();
        services.AddSingleton<IBarcodeQrService, BarcodeQrService>();
        services.AddSingleton<NavigationManager, FixtureNavigation>();
        services.AddSingleton<AuthenticationStateProvider, FixtureAuthentication>();
        services.AddSingleton<IJSRuntime, NoJs>();
        services.AddSingleton(sp => new DiagnosticStarterCatalogService(
            Path.Combine(Path.GetTempPath(), "hpm-starter-fixture-" + Guid.NewGuid() + ".json"),
            sp.GetRequiredService<IDbContextFactory<HpmDbContext>>()));
        services.AddSingleton(sp => new LabCatalogService(
            Path.Combine(Path.GetTempPath(), "hpm-investigation-fixture-" + Guid.NewGuid() + ".json"),
            sp, sp.GetRequiredService<ILogger<LabCatalogService>>()));

        await using var provider = services.BuildServiceProvider();
        await using var db = await provider.GetRequiredService<IDbContextFactory<HpmDbContext>>().CreateDbContextAsync();
        try
        {
            await db.Database.MigrateAsync();
            await LegacySchema.EnsureAsync(db);
            await db.Database.ExecuteSqlRawAsync("ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = 110;");
            await db.Database.ExecuteSqlRawAsync("""
                IF COL_LENGTH('dbo.Service_Category', 'Diagnostic_Type') IS NULL
                    ALTER TABLE dbo.Service_Category ADD Diagnostic_Type nvarchar(30) NULL;
                IF COL_LENGTH('dbo.Service', 'Discount_Type') IS NULL
                    ALTER TABLE dbo.Service ADD Discount_Type nvarchar(15) NULL, Discount_Value numeric(18,2) NULL,
                        Discount_Start datetime2 NULL, Discount_End datetime2 NULL;
                """);
            var category = new ServiceCategory { ID = 987654, Name = "Fixture Hematology", DiagnosticType = DiagnosticTestRouting.Pathology };
            db.ServiceCategories.Add(category);
            await db.SaveChangesAsync();
            db.Services.Add(new() { Name = "Fixture CBC", CategoryID = category.ID, SaleRate = 500m, DiagnosticType = DiagnosticTestRouting.Pathology });
            await db.SaveChangesAsync();

            await using var scope = provider.CreateAsyncScope();
            await using var renderer = new HtmlRenderer(scope.ServiceProvider, provider.GetRequiredService<ILoggerFactory>());
            var (page, guide) = await renderer.Dispatcher.InvokeAsync(async () =>
            {
                var listHtml = (await renderer.RenderComponentAsync<DiagnosticTestMasters>()).ToHtmlString();
                var parameters = ParameterView.FromDictionary(new Dictionary<string, object?>
                {
                    [nameof(BulkUploadWidget.TypeKey)] = "pathology",
                    [nameof(BulkUploadWidget.ShowFullPageGuide)] = true
                });
                var guideHtml = (await renderer.RenderComponentAsync<BulkUploadWidget>(parameters)).ToHtmlString();
                return (listHtml, guideHtml);
            });

            Assert.Contains("Fixture CBC", page);
            Assert.Contains("Download Template", page);
            Assert.DoesNotContain("id=\"dtm-editor-heading\"", page);
            Assert.Contains("Fixture Hematology", guide);
        }
        finally { await db.Database.EnsureDeletedAsync(); }
    }

    private sealed class FixtureNavigation : NavigationManager
    {
        public FixtureNavigation() => Initialize("http://localhost/", "http://localhost/diagnostic/investigations");
    }

    private sealed class FixtureAuthentication : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() =>
            Task.FromResult(new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.Role, RoleNames.Administrator)], "fixture"))));
    }

    private sealed class NoJs : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => ValueTask.FromResult(default(TValue)!);
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
            ValueTask.FromResult(default(TValue)!);
    }
}
