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
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using Microsoft.EntityFrameworkCore;

namespace HPM.Web.Tests;

public sealed class LabSpecimenRenderingTests
{
    [Fact]
    public async Task Opening_a_lipid_profile_fills_ldl_vldl_and_ratio()
    {
        var factory = await LabSpecimenWorkflowTests.SeedAsync();
        var specimens = new LabSpecimenService(factory);
        var tubeId = await specimens.CreateAsync(5201, "Serum", [new(11, 1)], 7);
        await specimens.TransitionAsync(tubeId, "Collect", 7);
        await specimens.TransitionAsync(tubeId, "Receive", 7);
        await using (var db = factory.CreateDbContext())
        {
            // A saved draft: TC, TG and HDL entered, LDL, VLDL and the ratio still empty.
            foreach (var (name, unit, value) in new[] { ("Total Cholesterol", "mg/dL", "200"), ("Triglycerides", "mg/dL", "150"), ("HDL Cholesterol", "mg/dL", "45"),
                         ("LDL Cholesterol", "mg/dL", ""), ("VLDL Cholesterol", "mg/dL", ""), ("Total Cholesterol / HDL Ratio", "Ratio", "") })
                db.LabTestResults.Add(new() { MemoID = 5201, ServiceID = 41, ParameterName = name, Unit = unit, ResultValue = value });
            await db.SaveChangesAsync();
        }

        var services = new ServiceCollection(); services.AddLogging(); services.AddMemoryCache();
        services.AddSingleton<IDbContextFactory<HpmDbContext>>(factory);
        services.AddSingleton<HospitalSetupService>(); services.AddSingleton<HospitalMasterCacheService>(); services.AddSingleton<I18nService>();
        services.AddSingleton<IBarcodeQrService, BarcodeQrService>(); services.AddSingleton(specimens); services.AddSingleton(new LabGatewayService(factory)); services.AddSingleton<BillScanService>(); services.AddSingleton<DiagnosticImageService>();
        services.AddSingleton<IWebHostEnvironment, RenderingEnvironment>();
        services.AddSingleton<AuthenticationStateProvider, Auth>(); services.AddSingleton<IJSRuntime, NoJs>();
        services.AddSingleton<NavigationManager, PathologyNav>(); services.AddSingleton<IComponentActivator, FixtureActivator>();
        services.AddSingleton(sp => new LabCatalogService(Path.Combine(AppContext.BaseDirectory, "missing-lab-catalog.json"), sp, sp.GetRequiredService<ILogger<LabCatalogService>>()));
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        var html = System.Net.WebUtility.HtmlDecode(await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<DiagnosticResults>()).ToHtmlString()));

        Assert.Contains("value=\"125\"", html);  // LDL = 200 − 45 − 150 ÷ 5
        Assert.Contains("value=\"30\"", html);   // VLDL = 150 ÷ 5
        Assert.Contains("value=\"4.44\"", html); // 200 ÷ 45
        Assert.Contains("Auto: TC − HDL − TG ÷ 5", html);
        await using var check = factory.CreateDbContext(); // shown as an unsaved change, nothing written yet
        Assert.Equal("", (await check.LabTestResults.SingleAsync(x => x.ParameterName == "LDL Cholesterol")).ResultValue);
    }

    [Fact]
    public async Task Opening_pathology_report_renders_arrival_indicator_and_prefilled_machine_value()
    {
        var factory = await LabSpecimenWorkflowTests.SeedAsync();
        var specimens = new LabSpecimenService(factory);
        var tubeId = await specimens.CreateAsync(5201, "Serum", [new(11, 1)], 7);
        await specimens.TransitionAsync(tubeId, "Collect", 7);
        await specimens.TransitionAsync(tubeId, "Receive", 7);
        string barcode;
        await using (var db = factory.CreateDbContext())
        {
            var bill = await db.EmergencyMemos.SingleAsync(x => x.ID == 5201);
            var tube = await db.LabSpecimens.SingleAsync(x => x.ID == tubeId);
            bill.TransDate = new(2026, 12, 12, 22, 30, 0);
            tube.CollectedAt = new(2026, 12, 13, 2, 56, 0);
            tube.ReceivedAt = new(2026, 12, 13, 3, 15, 0);
            await db.SaveChangesAsync();
            barcode = tube.Barcode;
        }
        var gateway = new LabGatewayService(factory);
        await gateway.ReceiveAsync(Guid.Parse("881aab05-d7dc-4df7-98e5-0dcc1f109020"), new()
        { EventId = Guid.NewGuid(), DeviceId = "BS240", SampleId = barcode, TestCode = "ALT", Value = "25", Unit = "U/L", SourceStatus = "F" });

        var services = new ServiceCollection(); services.AddLogging(); services.AddMemoryCache();
        services.AddSingleton<IDbContextFactory<HpmDbContext>>(factory);
        services.AddSingleton<HospitalSetupService>(); services.AddSingleton<HospitalMasterCacheService>(); services.AddSingleton<I18nService>();
        services.AddSingleton<IBarcodeQrService, BarcodeQrService>(); services.AddSingleton(specimens); services.AddSingleton(gateway); services.AddSingleton<BillScanService>(); services.AddSingleton<DiagnosticImageService>();
        services.AddSingleton<IWebHostEnvironment, RenderingEnvironment>();
        services.AddSingleton<AuthenticationStateProvider, Auth>(); services.AddSingleton<IJSRuntime, NoJs>();
        services.AddSingleton<NavigationManager, PathologyNav>(); services.AddSingleton<IComponentActivator, FixtureActivator>();
        services.AddSingleton(sp => new LabCatalogService(Path.Combine(AppContext.BaseDirectory, "missing-lab-catalog.json"), sp, sp.GetRequiredService<ILogger<LabCatalogService>>()));
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        var html = await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<DiagnosticResults>()).ToHtmlString());
        Assert.Contains("results-machine-arrival", html);
        Assert.Contains("results-entry-modal", html);
        Assert.Contains("Machine Values", html);
        Assert.Contains("value=\"25\"", html);
        Assert.Contains("Print Machine Copy", html);
        Assert.Matches("<label for=\"clinical-comment-\\d+-0\">", html);
        Assert.Matches("<textarea id=\"clinical-comment-\\d+-0\"", html);
        Assert.Contains("<dt>Bill On</dt><dd>12/12/2026 10:30 PM</dd>", html);
        Assert.Contains("<dt>Collected On</dt><dd>13/12/2026 02:56 AM</dd>", html);
        Assert.Contains("<dt>Received On</dt><dd>13/12/2026 03:15 AM</dd>", html);
        Assert.Contains("<dt>Report Delivery</dt><dd>Pending</dd>", html);
    }

    [Fact]
    public async Task Department_report_prints_no_title_over_a_single_line_test()
    {
        var factory = await LabSpecimenWorkflowTests.SeedAsync();
        await using (var db = factory.CreateDbContext())
        {
            // "FREE T4" with its one line "Serum Free T4 (FT4)": the line already names the test.
            (await db.LabTestParameters.SingleAsync(x => x.ID == 1)).ParameterName = "Serum Free T4 (FT4)";
            (await db.LabTestParameters.SingleAsync(x => x.ID == 2)).ParameterName = "Serum TSH";
            (await db.Services.SingleAsync(x => x.ID == 41)).Name = "FREE T4";
            (await db.Services.SingleAsync(x => x.ID == 42)).Name = "TSH";
            db.Services.AddRange(new Service { ID = 45, Name = "Thyroid Panel", DiagnosticType = "Pathology" }, new Service { ID = 46, Name = "HBsAg", DiagnosticType = "Pathology" });
            db.EmergencyMemoItems.AddRange(new CashMemoSubDInvestigation { ID = 16, MemoID = 5201, TestID = 45 }, new CashMemoSubDInvestigation { ID = 17, MemoID = 5201, TestID = 46 });
            db.LabTestParameters.AddRange(
                new LabTestParameter { ID = 7, ServiceID = 45, ParameterName = "Serum T3", SortOrder = 1 },
                new LabTestParameter { ID = 8, ServiceID = 45, ParameterName = "Serum T4", SortOrder = 2 },
                new LabTestParameter { ID = 9, ServiceID = 46, ParameterName = "Result" });
            foreach (var id in new[] { 41, 42, 45, 46 }) db.LabReportSettings.Add(new LabReportSetting { ServiceID = id, Department = "Immunoassay" });
            await db.SaveChangesAsync();
        }
        var services = new ServiceCollection(); services.AddLogging(); services.AddMemoryCache();
        services.AddSingleton<IDbContextFactory<HpmDbContext>>(factory);
        services.AddSingleton<HospitalSetupService>(); services.AddSingleton<HospitalMasterCacheService>(); services.AddSingleton<I18nService>();
        services.AddSingleton<IBarcodeQrService, BarcodeQrService>(); services.AddSingleton<LabSpecimenService>(); services.AddSingleton<LabSpecimenTypeService>(); services.AddSingleton<LabReportReleaseService>();
        services.AddSingleton(new LabSpecimenPreferences(Path.Combine(AppContext.BaseDirectory, "specimen-preview", "fixture-container-defaults.json")));
        services.AddSingleton<AuthenticationStateProvider, Auth>(); services.AddSingleton<IJSRuntime, NoJs>();
        services.AddSingleton<NavigationManager, Nav>(); services.AddSingleton<IComponentActivator, FixtureActivator>();
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        var html = await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<LabDepartmentReports>()).ToHtmlString());

        var titles = System.Text.RegularExpressions.Regex.Matches(html, "<tr class=\"delta-test-separator-row\"><td colspan=\"\\d+\">([^<]+)")
            .Select(m => m.Groups[1].Value.Trim()).ToList();
        Assert.Equal(["Thyroid Panel", "HBsAg"], titles); // two lines keep their title; a bare "Result" keeps it too
        Assert.Contains("Serum Free T4 (FT4)", html);
        Assert.Contains("Serum TSH", html);
    }

    [Fact]
    public async Task Machine_copy_prints_raw_analyzer_values_and_excludes_edits_and_signatures()
    {
        var services = new ServiceCollection(); services.AddLogging(); services.AddMemoryCache();
        services.AddSingleton<IDbContextFactory<HpmDbContext>>(await LabSpecimenWorkflowTests.SeedAsync());
        services.AddSingleton<HospitalSetupService>(); services.AddSingleton<HospitalMasterCacheService>(); services.AddSingleton<I18nService>();
        services.AddSingleton<IBarcodeQrService, BarcodeQrService>();
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        var html = await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<LabMachineCopy>(
            ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                [nameof(LabMachineCopy.Bill)] = new CashMemoDInvestigation { ID = 5201, PatientName = "Fixture" },
                [nameof(LabMachineCopy.TestName)] = "CBC",
                [nameof(LabMachineCopy.Results)] = new List<LabTestResult>
                {
                    new() { ParameterName = "Haemoglobin", MachineValue = "15.5", ResultValue = "14.2", Unit = "g/dL",
                        MachineSourceResult = new() { SampleID = "2612090001", Value = "155", Unit = "g/L" } },
                    new() { ParameterName = "Manual-only parameter", ResultValue = "3" }
                }
            }))).ToHtmlString());
        Assert.Contains("Machine copy", html);
        Assert.DoesNotContain(">Sample ID<", html); // header no longer lists Sample ID (shorter header, 15 Dec 2026)
        Assert.Contains(">155<", html);
        Assert.Contains(">g/L<", html);
        Assert.DoesNotContain("14.2", html);
        Assert.DoesNotContain("15.5", html);
        Assert.DoesNotContain("Manual-only parameter", html);
        Assert.DoesNotContain("signature", html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Machine_copy_with_sections_prints_entered_values_of_every_test()
    {
        var services = new ServiceCollection(); services.AddLogging(); services.AddMemoryCache();
        services.AddSingleton<IDbContextFactory<HpmDbContext>>(await LabSpecimenWorkflowTests.SeedAsync());
        services.AddSingleton<HospitalSetupService>(); services.AddSingleton<HospitalMasterCacheService>(); services.AddSingleton<I18nService>();
        services.AddSingleton<IBarcodeQrService, BarcodeQrService>();
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        var html = await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<LabMachineCopy>(
            ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                [nameof(LabMachineCopy.Bill)] = new CashMemoDInvestigation { ID = 5201, PatientName = "Fixture" },
                [nameof(LabMachineCopy.TestName)] = "CBC",
                [nameof(LabMachineCopy.Results)] = new List<LabTestResult>(),
                [nameof(LabMachineCopy.Comment)] = "Fixture comment",
                [nameof(LabMachineCopy.Sections)] = new List<LabMachineCopy.MachineCopySection>
                {
                    new("CBC", [
                        new() { ParameterName = "Haemoglobin", MachineValue = "15.5", ResultValue = "14.2", Unit = "g/dL", Flag = "Low" },
                        new() { ParameterName = "Empty parameter" }]),
                    new("Blood Group", [new() { ParameterName = "ABO", ResultValue = "B" }]),
                    new("Untouched test", [new() { ParameterName = "Nothing typed" }])
                }
            }))).ToHtmlString());
        Assert.Contains("Machine copy", html);
        Assert.Contains(">14.2<", html);
        Assert.DoesNotContain("15.5", html);
        Assert.Contains(">B<", html);
        Assert.Contains(">CBC<", html);
        Assert.Contains(">Blood Group<", html);
        Assert.DoesNotContain("Untouched test", html);
        Assert.DoesNotContain("Empty parameter", html);
        Assert.Contains("Fixture comment", html);
    }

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
        services.AddSingleton<IBarcodeQrService, BarcodeQrService>(); services.AddSingleton<LabSpecimenService>(); services.AddSingleton<LabSpecimenTypeService>();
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
            db.LabTestParameters.AddRange(
                new LabTestParameter { ID = 5, ServiceID = 43, ParameterName = "Rh Factor", IsOptional = true },
                new LabTestParameter { ID = 6, ServiceID = 44, ParameterName = "Screening Result", Unit = " ", IsOptional = true });
            db.LabReportSettings.AddRange(new LabReportSetting { ServiceID = 41, Department = "Biochemistry" }, new LabReportSetting { ServiceID = 42, Department = "Biochemistry" },
                new LabReportSetting { ServiceID = 43, Department = "Hematology" }, new LabReportSetting { ServiceID = 44, Department = "Immunoassay" });
            db.LabTestResults.Add(new LabTestResult { MemoID = 5201, ServiceID = 43, ParameterName = "Clinical Comment", ResultValue = "First line\nSecond line" });
            await db.SaveChangesAsync();
        }
        var services = new ServiceCollection(); services.AddLogging(); services.AddMemoryCache();
        services.AddSingleton<IDbContextFactory<HpmDbContext>>(factory);
        services.AddSingleton<HospitalSetupService>(); services.AddSingleton<HospitalMasterCacheService>(); services.AddSingleton<I18nService>();
        services.AddSingleton<IBarcodeQrService, BarcodeQrService>(); services.AddSingleton<LabSpecimenService>(); services.AddSingleton<LabSpecimenTypeService>(); services.AddSingleton<LabReportReleaseService>();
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
        Assert.True(html.IndexOf("Bill No", StringComparison.Ordinal) < html.IndexOf("Patient Name", StringComparison.Ordinal));
        Assert.Contains("Bill On", html); Assert.Contains("Collected On", html); Assert.Contains("Report Delivery", html); Assert.Contains("Specimen", html);
        Assert.DoesNotContain(">Received On<", html); Assert.DoesNotContain(">Investigation<", html); Assert.DoesNotContain(">Sample ID<", html);
        Assert.Contains("Reference Value", html); Assert.DoesNotContain("order 11 / occurrence", html);
        Assert.Contains("P000125", html); Assert.Contains("5201", html); Assert.Contains("PENDING", html);
        Assert.Matches("</table>\\s*<div class=\"delta-report-comment\">\\s*<strong>Comment</strong>\\s*<strong class=\"delta-remark-text\">", html);
        Assert.DoesNotContain(">Clinical Comment<", html);
        Assert.Contains("First line", html);
        Assert.Contains("Second line", html);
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
            var comment = await db.LabTestResults.SingleAsync(x => x.ParameterName == "Clinical Comment");
            comment.IsVerified = true;
            comment.ReportedBy = 5;
            comment.ReportedAt = DateTime.Now;
            foreach (var p in await db.LabTestParameters.ToListAsync())
                db.LabTestResults.Add(new() { MemoID = 5201, ServiceID = p.ServiceID, ParameterID = p.ID, ParameterName = p.ParameterName, Unit = p.Unit,
                    ResultValue = p.ID is 5 or 6 ? "Positive" : "25", IsVerified = true, ReportedBy = 5, ReportedAt = DateTime.Now });
            await db.SaveChangesAsync();
        }
        var inline = await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<LabDepartmentReports>(ParameterView.FromDictionary(new Dictionary<string, object?>
        {
            [nameof(LabDepartmentReports.PreviewBillId)] = 5201L, [nameof(LabDepartmentReports.Embedded)] = true, [nameof(LabDepartmentReports.FinalPreview)] = true
        }))).ToHtmlString());
        Assert.Equal(3, System.Text.RegularExpressions.Regex.Matches(inline, "class=\"lab-department-sheet\"").Count);
        Assert.Contains("VERIFIED FINAL REPORT", inline); Assert.Contains("Test verifier", inline);
        Assert.Matches("</table>\\s*<div class=\"delta-report-comment\">\\s*<strong>Comment</strong>", inline);
        Assert.Contains("Second line", inline);
        Assert.Contains("<td class=\"delta-param-name\">Rh Factor</td><td class=\"delta-val-cell\"><b>Positive</b></td><td class=\"delta-ref-cell\">", inline);
        Assert.Contains("<td class=\"delta-param-name\">WBC</td><td class=\"delta-val-cell\"><b>25</b><span class=\"delta-inline-unit\">10^9/L</span></td>", inline);
        Assert.Matches("<td class=\"delta-param-name\">Screening Result</td><td class=\"text-center delta-val-cell\"><b>Positive</b></td><td class=\"text-center delta-unit-cell\">(?:—|&#x2014;)</td><td class=\"delta-ref-cell\">", inline);
        Assert.DoesNotContain("DRAFT", inline); Assert.DoesNotContain("Search / Refresh", inline);
        Assert.DoesNotContain("Verify selected department(s)", inline);
        var report = ((FixtureActivator)provider.GetRequiredService<IComponentActivator>()).DepartmentReport!;
        var browser = (NoJs)provider.GetRequiredService<IJSRuntime>();
        var afterRender = typeof(LabDepartmentReports).GetMethod("OnAfterRenderAsync",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        await renderer.Dispatcher.InvokeAsync(() => (Task)afterRender.Invoke(report, [true])!);
        Assert.Contains("id=\"department-reports-print\"", inline);
        Assert.Contains(browser.Calls, call => call.Identifier == "hpm.fitLabA4Preview"
            && Equals(call.Args?.Single(), "department-reports-print"));
        await renderer.Dispatcher.InvokeAsync(report.PrintFinalAsync);
        Assert.Contains(browser.Calls, call => call.Identifier == "hpm.printLabA4"
            && Equals(call.Args?[0], "department-reports-print"));
        File.WriteAllText(Path.Combine(folder, "department-published-inline.html"), "<!doctype html><meta charset=\"utf-8\"><link rel=\"stylesheet\" href=\"/app.css\">" + inline);

        // Eye closed in result entry: WBC keeps its value but leaves the report, and the report still prints.
        await using (var db = factory.CreateDbContext())
        {
            var wbc = await db.LabTestResults.SingleAsync(x => x.ParameterName == "WBC");
            wbc.Status = LabReportRules.HiddenStatus;
            await db.SaveChangesAsync();
        }
        var withHidden = await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<LabDepartmentReports>(ParameterView.FromDictionary(new Dictionary<string, object?>
        {
            [nameof(LabDepartmentReports.PreviewBillId)] = 5201L, [nameof(LabDepartmentReports.Embedded)] = true, [nameof(LabDepartmentReports.FinalPreview)] = true
        }))).ToHtmlString());
        Assert.DoesNotContain(">WBC<", withHidden);
        Assert.Contains(">Rh Factor<", withHidden);
        Assert.DoesNotContain("PENDING", withHidden);
        var hiddenReport = ((FixtureActivator)provider.GetRequiredService<IComponentActivator>()).DepartmentReport!;
        var printsBefore = browser.Calls.Count(call => call.Identifier == "hpm.printLabA4");
        await renderer.Dispatcher.InvokeAsync(hiddenReport.PrintFinalAsync);
        Assert.Equal(printsBefore + 1, browser.Calls.Count(call => call.Identifier == "hpm.printLabA4"));

        // Finalize By signs by hand: the consultant's digital signature leaves the report, the name stays.
        await using (var db = factory.CreateDbContext())
        {
            var consultant = new LabConsultant { Name = "Hand Sign Consultant", Is_Active = true, Signature = [1, 2, 3] };
            db.LabConsultants.Add(consultant);
            await db.SaveChangesAsync();
            foreach (var r in await db.LabTestResults.ToListAsync()) r.ReportedBy = -consultant.ID;
            await db.SaveChangesAsync();
        }
        Task<string> RenderFinal() => renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<LabDepartmentReports>(ParameterView.FromDictionary(new Dictionary<string, object?>
        {
            [nameof(LabDepartmentReports.PreviewBillId)] = 5201L, [nameof(LabDepartmentReports.Embedded)] = true, [nameof(LabDepartmentReports.FinalPreview)] = true
        }))).ToHtmlString());
        Assert.Contains("alt=\"Consultant Signature\"", await RenderFinal());
        await using (var db = factory.CreateDbContext())
        {
            var tests = await db.EmergencyMemoItems.Where(x => x.MemoID == 5201).Select(x => x.TestID).Distinct().ToListAsync();
            var rows = await db.LabSampleCollections.Where(x => x.MemoID == 5201).ToListAsync();
            foreach (var id in tests.Where(id => rows.All(r => r.ServiceID != id)))
                db.LabSampleCollections.Add(new LabSampleCollection { MemoID = 5201, ServiceID = id });
            foreach (var r in rows) r.HandSignFinal = true;
            await db.SaveChangesAsync();
            foreach (var r in await db.LabSampleCollections.Where(x => x.MemoID == 5201).ToListAsync()) r.HandSignFinal = true;
            await db.SaveChangesAsync();
        }
        var handSigned = await RenderFinal();
        Assert.DoesNotContain("alt=\"Consultant Signature\"", handSigned);
        Assert.Contains("Hand Sign Consultant", handSigned);
    }

    private sealed class FixtureActivator : IComponentActivator
    {
        public LabSpecimens? Specimens { get; private set; }
        public LabDepartmentReports? DepartmentReport { get; private set; }
        public IComponent CreateInstance(Type type)
        {
            var component = (IComponent)Activator.CreateInstance(type)!;
            if (component is LabDepartmentReports reports) { reports.BillId = 5201; DepartmentReport = reports; }
            if (component is LabSpecimens specimens) { specimens.BillId = 5201; Specimens = specimens; }
            if (component is DiagnosticResults results) results.memoId = 5201;
            return component;
        }
    }
    private sealed class Auth : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() => Task.FromResult(new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity([
            new Claim(ClaimTypes.NameIdentifier, "7"), new Claim(ClaimTypes.Role, RoleNames.Administrator)], "Fixture"))));
    }
    private sealed class Nav : NavigationManager { public Nav() => Initialize("http://localhost/", "http://localhost/diagnostic/department-reports?bill=5201"); }
    private sealed class PathologyNav : NavigationManager { public PathologyNav() => Initialize("http://localhost/", "http://localhost/diagnostic/pathology-results?memoId=5201"); }
    private sealed class RenderingEnvironment : IWebHostEnvironment
    {
        public string ApplicationName { get; set; } = "HPM.Web.Tests";
        public string EnvironmentName { get; set; } = "Development";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public string WebRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
    }
    private sealed class NoJs : IJSRuntime
    {
        public List<(string Identifier, object?[]? Args)> Calls { get; } = [];
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
        {
            Calls.Add((identifier, args));
            return ValueTask.FromResult(identifier == "hpm.printLabA4" ? (TValue)(object)true : default!);
        }
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
            InvokeAsync<TValue>(identifier, args);
    }
}
