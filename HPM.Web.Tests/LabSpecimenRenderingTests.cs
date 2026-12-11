using System.Security.Claims;
using HPM.Web.Components.Pages;
using HPM.Web.Data;
using HPM.Web.Data.Entities;
using HPM.Web.Localization;
using HPM.Web.Security;
using HPM.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using Microsoft.EntityFrameworkCore;

namespace HPM.Web.Tests;

public sealed class LabSpecimenRenderingTests
{
    [Fact]
    public async Task Collection_queue_defaults_to_all_and_renders_bill_date_once_per_tube()
    {
        var factory = await LabSpecimenWorkflowTests.SeedAsync();
        var specimens = new LabSpecimenService(factory);
        var id = await specimens.CreateAsync(5201, "Serum", [new(11, 1), new(12, 1)], 7);
        await specimens.TransitionAsync(id, "Collect", 7);
        await using (var db = factory.CreateDbContext())
        {
            (await db.EmergencyMemos.SingleAsync(x => x.ID == 5201)).TransDate = new(2026, 11, 15, 9, 30, 0);
            await db.SaveChangesAsync();
        }
        var services = new ServiceCollection(); services.AddLogging(); services.AddMemoryCache();
        services.AddSingleton<IDbContextFactory<HpmDbContext>>(factory);
        services.AddSingleton<HospitalSetupService>(); services.AddSingleton<HospitalMasterCacheService>(); services.AddSingleton<I18nService>();
        services.AddSingleton<IBarcodeQrService, BarcodeQrService>(); services.AddSingleton<LabSpecimenService>();
        services.AddSingleton(new LabTubeLabelPreferences(Path.Combine(AppContext.BaseDirectory, "specimen-preview", "fixture-label-sizes.json")));
        services.AddSingleton<AuthenticationStateProvider, Auth>(); services.AddSingleton<IJSRuntime, NoJs>();
        services.AddSingleton<NavigationManager, Nav>();
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        var html = await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<DiagnosticSampleCollection>()).ToHtmlString());
        Assert.Contains("15 Nov 2026", html);
        Assert.Contains("09:30 AM", html);
        Assert.DoesNotContain("Receive in lab", html);
        Assert.Contains("Serum", html);
        Assert.Contains("sample-queue-tab active\" aria-pressed=\"true\">All Statuses", html);
        Assert.Contains("Print all labels", html);
        Assert.Contains($"tube={id}", html);
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Matches(html, "class=\"sample-history-codes\"").Count);
        var folder = Path.Combine(AppContext.BaseDirectory, "specimen-preview"); Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "collection-queue.html"),
            "<!doctype html><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"><link rel=\"stylesheet\" href=\"/app.css\">" + html);
    }

    [Fact]
    public async Task Department_report_renders_three_separate_draft_sheets_and_exports_fixture_for_visual_check()
    {
        var factory = await LabSpecimenWorkflowTests.SeedAsync();
        await using (var db = factory.CreateDbContext())
        {
            db.Services.AddRange(new Service { ID = 43, Name = "CBC", DiagnosticType = "Pathology" }, new Service { ID = 44, Name = "TSH", DiagnosticType = "Pathology" });
            db.EmergencyMemoItems.AddRange(new CashMemoSubDInvestigation { ID = 14, MemoID = 5201, TestID = 43 }, new CashMemoSubDInvestigation { ID = 15, MemoID = 5201, TestID = 44 });
            db.LabTestParameters.AddRange(new LabTestParameter { ID = 3, ServiceID = 43, ParameterName = "WBC", Unit = "10^9/L" }, new LabTestParameter { ID = 4, ServiceID = 44, ParameterName = "TSH", Unit = "mIU/L" });
            db.LabReportSettings.AddRange(new LabReportSetting { ServiceID = 41, Department = "Biochemistry" }, new LabReportSetting { ServiceID = 42, Department = "Biochemistry" },
                new LabReportSetting { ServiceID = 43, Department = "Hematology" }, new LabReportSetting { ServiceID = 44, Department = "Immunoassay" });
            await db.SaveChangesAsync();
        }
        var services = new ServiceCollection(); services.AddLogging(); services.AddMemoryCache();
        services.AddSingleton<IDbContextFactory<HpmDbContext>>(factory);
        services.AddSingleton<HospitalSetupService>(); services.AddSingleton<HospitalMasterCacheService>(); services.AddSingleton<I18nService>();
        services.AddSingleton<IBarcodeQrService, BarcodeQrService>(); services.AddSingleton<LabSpecimenService>(); services.AddSingleton<LabReportReleaseService>();
        services.AddSingleton(new LabSpecimenPreferences(Path.Combine(AppContext.BaseDirectory, "specimen-preview", "fixture-container-defaults.json")));
        services.AddSingleton<AuthenticationStateProvider, Auth>(); services.AddSingleton<IJSRuntime, NoJs>();
        services.AddSingleton<NavigationManager, Nav>(); services.AddSingleton<IComponentActivator, FixtureActivator>();
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        var html = await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<LabDepartmentReports>()).ToHtmlString());
        Assert.Equal(3, System.Text.RegularExpressions.Regex.Matches(html, "class=\"lab-department-sheet\"").Count);
        Assert.Contains("HEMATOLOGY REPORT", html); Assert.Contains("BIOCHEMISTRY REPORT", html); Assert.Contains("IMMUNOASSAY REPORT", html);
        Assert.Contains("DRAFT", html); Assert.DoesNotContain("VERIFIED FINAL REPORT", html);
        Assert.Contains("delta-hosp-banner", html); Assert.Contains("delta-barcodes-strip", html);
        Assert.Contains("delta-patient-box", html); Assert.Contains("delta-signatures-row", html);
        Assert.True(html.IndexOf("Invoice No", StringComparison.Ordinal) < html.IndexOf("Patient Name", StringComparison.Ordinal));
        Assert.Contains("Reference Value", html); Assert.DoesNotContain("order 11 / occurrence", html);
        Assert.Contains("P000125", html); Assert.Contains("5201", html); Assert.Contains("PENDING", html);
        var folder = Path.Combine(AppContext.BaseDirectory, "specimen-preview"); Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "department-draft.html"), "<!doctype html><meta charset=\"utf-8\"><link rel=\"stylesheet\" href=\"/app.css\">" + html);
        var barcode = provider.GetRequiredService<IBarcodeQrService>();
        foreach (var code in new[] { "100000000001", "100000000099", "100000000101", "100000000102", "100000000103" })
            File.WriteAllText(Path.Combine(folder, code + ".svg"), barcode.GenerateBarcodeSvg(code, 38, false));

        var specimens = provider.GetRequiredService<LabSpecimenService>();
        var tubeId = await specimens.CreateAsync(5201, "Serum", [new(11, 1), new(12, 1)], 7);
        await specimens.TransitionAsync(tubeId, "Collect", 7);
        LabSpecimen tube;
        await using (var db = factory.CreateDbContext()) tube = await db.LabSpecimens.Include(x => x.Tests).SingleAsync(x => x.ID == tubeId);
        var specimenHtml = await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var view = await renderer.RenderComponentAsync<LabSpecimens>();
            var component = ((FixtureActivator)provider.GetRequiredService<IComponentActivator>()).Specimens!;
            await (Task)typeof(LabSpecimens).GetMethod("ShowLabel", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(component, [tube])!;
            typeof(ComponentBase).GetMethod("StateHasChanged", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(component, null);
            return view.ToHtmlString();
        });
        Assert.Contains("unique-tube-label", specimenHtml); Assert.Contains(tube.Barcode, specimenHtml);
        Assert.DoesNotContain("NOT COLLECTED", specimenHtml);
        File.WriteAllText(Path.Combine(folder, "specimen-label.html"), "<!doctype html><meta charset=\"utf-8\"><link rel=\"stylesheet\" href=\"/app.css\">" + specimenHtml);

        await using (var db = factory.CreateDbContext())
        {
            foreach (var p in await db.LabTestParameters.ToListAsync())
                db.LabTestResults.Add(new() { MemoID = 5201, ServiceID = p.ServiceID, ParameterID = p.ID, ParameterName = p.ParameterName, Unit = p.Unit,
                    ResultValue = "25", IsVerified = true, ReportedBy = 5, ReportedAt = DateTime.Now });
            await db.SaveChangesAsync();
        }
        var inline = await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<LabDepartmentReports>(ParameterView.FromDictionary(new Dictionary<string, object?>
        {
            [nameof(LabDepartmentReports.PreviewBillId)] = 5201L, [nameof(LabDepartmentReports.Embedded)] = true, [nameof(LabDepartmentReports.FinalPreview)] = true
        }))).ToHtmlString());
        Assert.Equal(3, System.Text.RegularExpressions.Regex.Matches(inline, "class=\"lab-department-sheet\"").Count);
        Assert.Contains("VERIFIED FINAL REPORT", inline); Assert.Contains("Test verifier", inline);
        Assert.DoesNotContain("DRAFT", inline); Assert.DoesNotContain("Search / Refresh", inline);
        Assert.DoesNotContain("Verify selected department(s)", inline);
        File.WriteAllText(Path.Combine(folder, "department-published-inline.html"), "<!doctype html><meta charset=\"utf-8\"><link rel=\"stylesheet\" href=\"/app.css\">" + inline);
    }

    private sealed class FixtureActivator : IComponentActivator
    {
        public LabSpecimens? Specimens { get; private set; }
        public IComponent CreateInstance(Type type)
        {
            var component = (IComponent)Activator.CreateInstance(type)!;
            if (component is LabDepartmentReports reports) reports.BillId = 5201;
            if (component is LabSpecimens specimens) { specimens.BillId = 5201; Specimens = specimens; }
            return component;
        }
    }
    private sealed class Auth : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() => Task.FromResult(new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity([
            new Claim(ClaimTypes.NameIdentifier, "7"), new Claim(ClaimTypes.Role, RoleNames.Administrator)], "Fixture"))));
    }
    private sealed class Nav : NavigationManager { public Nav() => Initialize("http://localhost/", "http://localhost/diagnostic/department-reports?bill=5201"); }
    private sealed class NoJs : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => ValueTask.FromResult(default(TValue)!);
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) => ValueTask.FromResult(default(TValue)!);
    }
}
