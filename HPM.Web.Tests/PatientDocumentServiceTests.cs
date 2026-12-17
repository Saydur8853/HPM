using HPM.Web.Data;
using HPM.Web.Data.Entities;
using HPM.Web.Services;
using Microsoft.EntityFrameworkCore;
using System.Reflection;
using System.Security.Claims;
using HPM.Web.Components.Common;
using HPM.Web.Localization;
using HPM.Web.Security;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;

namespace HPM.Web.Tests;

public sealed class PatientDocumentServiceTests
{
    private sealed class Factory : IDbContextFactory<HpmDbContext>
    {
        private readonly DbContextOptions<HpmDbContext> options = new DbContextOptionsBuilder<HpmDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning)).Options;
        public int ContextCreations { get; private set; }
        public HpmDbContext CreateDbContext() { ContextCreations++; return new(options); }
    }
    private static Registration Patient(long id, string name = "Patient One") => new()
    {
        ID = id, PatientID = $"P{id:000}", Name = name, Contact = "01712345678", Sex = "Female", PhotoData = "photo"
    };
    private static CashMemoDInvestigation Memo(long id, string? patientId) => new()
    {
        ID = id, PatientID = patientId, PatientName = "Patient One", Contact = "01712345678", ModuleID = 2,
        Total = 500, Paid = 500, Items = [new() { ID = id * 10, TestID = 1, Quantity = 1, Rate = 500 }]
    };

    [Fact]
    public async Task Search_returns_each_patient_on_a_shared_phone_and_excludes_photos()
    {
        var factory = new Factory();
        await using (var db = factory.CreateDbContext())
        {
            db.Registrations.AddRange(Patient(1), Patient(2, "Patient Two"));
            await db.SaveChangesAsync();
        }
        var service = new PatientDocumentService(factory);
        var matches = await service.SearchAsync("+8801712345678");
        Assert.Equal(2, matches.Count);
        Assert.All(matches, x => Assert.Null(x.PhotoData));
        Assert.Single(await service.SearchAsync("P001"));
        Assert.Equal("Patient Two", Assert.Single(await service.SearchAsync("Two")).Name);
        Assert.Equal(2, (await service.SearchAsync("Patient")).Count);
        Assert.Empty(await service.SearchAsync("1"));
        Assert.Empty(await service.SearchAsync("not-a-patient"));
    }

    [Fact]
    public async Task Patient_list_pages_newest_first_and_filters_by_id_name_or_phone()
    {
        var factory = new Factory();
        await using (var db = factory.CreateDbContext())
        {
            for (var i = 1; i <= 25; i++)
            {
                var p = Patient(i, $"Patient {i}"); p.TransDate = new DateTime(2026, 1, 1).AddDays(i);
                if (i == 7) p.Contact = "01999888777";
                if (i == 3) p.Sex = "Male";
                db.Registrations.Add(p);
            }
            await db.SaveChangesAsync();
        }
        var service = new PatientDocumentService(factory);
        var (first, total) = await service.PageAsync("", 1, 10);
        Assert.Equal(25, total);
        Assert.Equal(new[] { "P025", "P024" }, first.Take(2).Select(x => x.PatientID));
        Assert.All(first, x => Assert.Null(x.PhotoData));
        var (last, _) = await service.PageAsync(null, 3, 10);
        Assert.Equal(5, last.Count); Assert.Equal("P001", last[^1].PatientID);
        var (beyond, _) = await service.PageAsync("", 9, 10);
        Assert.Equal(last.Select(x => x.ID), beyond.Select(x => x.ID));
        var (byPhone, phoneTotal) = await service.PageAsync("+8801999888777", 1, 10);
        Assert.Equal(1, phoneTotal); Assert.Equal("P007", Assert.Single(byPhone).PatientID);
        var (byName, nameTotal) = await service.PageAsync("Patient 1", 1, 10);
        Assert.Equal(11, nameTotal); Assert.Equal(10, byName.Count);
        var (inRange, rangeTotal) = await service.PageAsync("", 1, 10, new DateTime(2026, 1, 5), new DateTime(2026, 1, 7));
        Assert.Equal(3, rangeTotal); Assert.Equal(new[] { "P006", "P005", "P004" }, inRange.Select(x => x.PatientID));
        var (males, maleTotal) = await service.PageAsync("", 1, 10, sex: "Male");
        Assert.Equal(1, maleTotal); Assert.Equal("P003", Assert.Single(males).PatientID);
        Assert.Equal(0, (await service.PageAsync("", 1, 10, new DateTime(2026, 1, 5), new DateTime(2026, 1, 7), "Male")).Total);
    }

    [Fact]
    public async Task Documents_use_patient_ids_and_do_not_mix_shared_names_or_phone_numbers()
    {
        var factory = new Factory();
        await using (var db = factory.CreateDbContext())
        {
            var other = Patient(2); other.Contact = "01712-345678";
            db.Registrations.AddRange(Patient(1), other);
            db.EmergencyMemos.AddRange(Memo(1, "P001"), Memo(2, "P002"), Memo(3, null));
            db.OPDTickets.AddRange(new() { ID = 1, RegNo = "P001", Name = "Patient One" }, new() { ID = 2, RegNo = "P002", Name = "Patient One" });
            db.LabSpecimens.AddRange(new() { ID = 1, Barcode = LabTubeCode.Legacy(1), MemoID = 1, PatientID = "P001", SpecimenType = "Blood" },
                new() { ID = 2, Barcode = LabTubeCode.Legacy(2), MemoID = 1, PatientID = "P002", SpecimenType = "Blood" });
            db.PharmacyCashMemos.Add(new() { ID = 1, Name = "Patient One", Contact = "01712345678", PatientType = "1" });
            await db.SaveChangesAsync();
        }
        var service = new PatientDocumentService(factory);
        var data = await service.LoadAsync("P001");
        Assert.NotNull(data);
        Assert.Equal("photo", data.Patient.PhotoData);
        Assert.Equal(new[] { "D1", "OPD-1" }, data.Bills.Select(x => x.Reference).Order().ToArray());
        Assert.Equal(LabTubeCode.Legacy(1), Assert.Single(data.Samples).Code);
        Assert.Null(await service.LoadAsync("UNKNOWN"));
        var counts = await service.CountAsync("P001");
        Assert.Equal(data.Bills.Count, counts!.Bills); Assert.Equal(data.Samples.Count, counts.Samples);
    }

    [Fact]
    public async Task Pharmacy_requires_both_name_and_contact_or_the_patients_admission()
    {
        var factory = new Factory();
        await using (var db = factory.CreateDbContext())
        {
            db.Registrations.AddRange(Patient(1), Patient(2, "Other Patient"));
            db.PatientAdmissions.Add(new() { ID = 1, PatientID = "P001", RegNo = "IP001" });
            db.PharmacyCashMemos.AddRange(
                new() { ID = 1, Name = "Patient One", Contact = "+8801712345678", PatientType = "1" },
                new() { ID = 2, Name = "Other Patient", Contact = "01712345678", PatientType = "1" },
                new() { ID = 3, Name = "Patient One", Contact = "01999999999", PatientType = "1" },
                new() { ID = 4, Name = "Other Name", RegNo = "IP001", PatientType = "2" },
                new() { ID = 5, Name = "Patient One", Contact = "01712345678", RegNo = "IP999", PatientType = "2" });
            await db.SaveChangesAsync();
        }
        var data = await new PatientDocumentService(factory).LoadAsync("P001");
        Assert.Equal(new[] { "PH-1", "PH-4" }, data!.Bills.Select(x => x.Reference).Order().ToArray());
        Assert.Equal(data.Bills.Count, (await new PatientDocumentService(factory).CountAsync("P001"))!.Bills);
    }

    [Fact]
    public async Task Reports_group_by_kind_and_legacy_sample_codes_remain_order_references()
    {
        var factory = new Factory();
        await using (var db = factory.CreateDbContext())
        {
            db.Registrations.Add(Patient(1));
            db.EmergencyMemos.Add(Memo(1, "P001"));
            db.Services.Add(new() { ID = 1, Name = "CBC", DiagnosticType = "Pathology" });
            db.LabTestResults.Add(new() { ID = 1, MemoID = 1, ServiceID = 1, ResultValue = "12", ParameterName = "Hb", IsVerified = true });
            db.LabSampleCollections.Add(new() { ID = 1, MemoID = 1, ServiceID = 1, Status = "Collected" });
            await db.SaveChangesAsync();
        }
        var data = await new PatientDocumentService(factory).LoadAsync("P001");
        var report = Assert.Single(data!.Reports);
        Assert.Equal("Pathology", report.Kind);
        Assert.True(report.Available);
        var sample = Assert.Single(data.Samples);
        Assert.True(sample.Legacy);
        Assert.Equal("SMP-1-1", sample.Code);
    }

    [Fact]
    public void Reports_require_active_verified_results_and_payment_or_authorized_release()
    {
        var memo = Memo(1, "P001");
        var rows = new[] { new LabTestResult { ResultValue = "12", IsVerified = true } };
        Assert.True(PatientDocumentService.ReportReleased(memo, rows));
        memo.Paid = 0;
        Assert.False(PatientDocumentService.ReportReleased(memo, rows));
        memo.Remarks = "[AUTH_RELEASE]";
        Assert.True(PatientDocumentService.ReportReleased(memo, rows));
        rows[0].IsVerified = false;
        Assert.False(PatientDocumentService.ReportReleased(memo, rows));
        rows[0].IsVerified = true;
        rows[0].ResultValue = " ";
        Assert.False(PatientDocumentService.ReportReleased(memo, rows));
        rows[0].ResultValue = "12";
        rows[0].Status = "Cancelled";
        Assert.False(PatientDocumentService.ReportReleased(memo, rows));
        rows[0].Status = "Active";
        memo.Remarks = "[LAB_FLOW_TEST] [AUTH_RELEASE]";
        Assert.False(PatientDocumentService.ReportReleased(memo, rows));
    }

    [Fact]
    public async Task Summary_counts_match_documents_without_counting_unreleased_or_other_patients_reports()
    {
        var factory = new Factory();
        await using (var db = factory.CreateDbContext())
        {
            db.Registrations.AddRange(Patient(1), Patient(2, "Other Patient"), Patient(3, "No Documents"));
            db.Services.AddRange(new() { ID = 1, Name = "CBC", DiagnosticType = "Pathology" },
                new() { ID = 2, Name = "Chest X-ray", DiagnosticType = "Imaging" });
            for (var id = 1; id <= 7; id++)
            {
                var memo = Memo(id, "P001");
                if (id == 1)
                {
                    memo.Items.Add(new() { ID = 11, TestID = 2, Quantity = 1, Rate = 300 });
                    memo.Total = 800; memo.Paid = 800;
                }
                if (id is 3 or 4) memo.Paid = 0;
                if (id == 4) memo.Remarks = "[AUTH_RELEASE]";
                if (id == 5) memo.Remarks = "[LAB_FLOW_TEST]";
                db.EmergencyMemos.Add(memo);
                db.LabTestResults.Add(new() { ID = id, MemoID = id, ServiceID = 1, ParameterName = "Hb", ResultValue = "12",
                    IsVerified = id != 2, Status = id == 6 ? "Cancelled" : "Active" });
            }
            db.EmergencyMemos.Add(Memo(20, "P002"));
            db.LabTestResults.AddRange(new() { ID = 20, MemoID = 20, ServiceID = 1, ResultValue = "12", ParameterName = "Hb", IsVerified = true },
                new() { ID = 21, MemoID = 1, ServiceID = 2, ResultValue = "Normal", ParameterName = "Findings", IsVerified = true },
                new() { ID = 22, MemoID = 1, ServiceID = 1, ResultValue = "8", ParameterName = "WBC", IsVerified = true });
            db.LabSpecimens.AddRange(new() { ID = 1, Barcode = LabTubeCode.Legacy(1), PatientID = "P001", MemoID = 1, SpecimenType = "Blood" },
                new() { ID = 2, Barcode = LabTubeCode.Legacy(2), PatientID = "P001", MemoID = 1, SpecimenType = "Serum" },
                new() { ID = 3, Barcode = LabTubeCode.Legacy(3), PatientID = "P002", MemoID = 1, SpecimenType = "Blood" },
                new() { ID = 4, Barcode = LabTubeCode.Legacy(4), PatientID = "P001", MemoID = 7, SpecimenType = "TEST ONLY replay" });
            db.LabSampleCollections.AddRange(new() { ID = 1, MemoID = 1, ServiceID = 1 }, new() { ID = 2, MemoID = 4, ServiceID = 1 });
            db.SaveChanges();
        }
        var service = new PatientDocumentService(factory);
        var counts = await service.CountAsync("P001");
        Assert.Equal(new PatientDocumentCounts(1, 7, 4, 3), counts);
        var documents = await service.LoadAsync("P001");
        Assert.Equal(documents!.Bills.Count, counts!.Bills);
        Assert.Equal(documents.Samples.Count, counts.Samples);
        Assert.Equal(documents.Reports.Count(x => x.Available), counts.Reports);
        Assert.Equal(new PatientDocumentCounts(1, 0, 0, 0), await service.CountAsync("P003"));
        Assert.Null(await service.CountAsync("UNKNOWN"));
    }

    [Fact]
    public async Task Staff_modal_renders_printable_info_bills_stickers_and_only_released_report_links()
    {
        var factory = new Factory();
        await using (var db = factory.CreateDbContext())
        {
            var patient = Patient(1, "Document Preview Patient"); patient.PhotoData = null;
            patient.DateOfBirth = new(1995, 3, 12); patient.PresentVillage = "Road 2"; patient.PresentDistrict = "Dhaka";
            db.Registrations.Add(patient);
            db.Services.Add(new() { ID = 1, Name = "CBC", DiagnosticType = "Pathology" });
            db.EmergencyMemos.AddRange(Memo(1, "P001"), Memo(2, "P001"));
            db.LabSpecimens.Add(new() { ID = 1, Barcode = LabTubeCode.Legacy(1), MemoID = 1, PatientID = "P001", SpecimenType = "Blood", Status = "Collected", CollectedAt = DateTime.Today });
            db.LabTestResults.AddRange(new() { ID = 1, MemoID = 1, ServiceID = 1, ResultValue = "12", ParameterName = "Hb", IsVerified = true },
                new() { ID = 2, MemoID = 2, ServiceID = 1, ResultValue = "13", ParameterName = "Hb", IsVerified = false });
            db.SaveChanges();
        }
        var services = new ServiceCollection(); services.AddLogging(); services.AddMemoryCache(); services.AddAuthorizationCore(); services.AddCascadingAuthenticationState();
        services.AddSingleton<IDbContextFactory<HpmDbContext>>(factory);
        services.AddSingleton<HospitalSetupService>(); services.AddSingleton<HospitalMasterCacheService>(); services.AddSingleton<I18nService>();
        services.AddSingleton<IBarcodeQrService, BarcodeQrService>(); services.AddSingleton<PatientDocumentService>();
        services.AddSingleton<AuthenticationStateProvider, StaffAuth>(); services.AddSingleton<IJSRuntime, NoJs>();
        services.AddSingleton<IComponentActivator, ModalActivator>(); services.AddSingleton<HospitalLicenseService>();
        services.AddSingleton<NavigationManager, TestNav>();
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var beforeOpen = factory.ContextCreations;
            var view = await renderer.RenderComponentAsync<PatientDocumentsModal>(ParameterView.FromDictionary(new Dictionary<string, object?> { [nameof(PatientDocumentsModal.InitialPatientId)] = "P001" }));
            Assert.Equal(beforeOpen + 2, factory.ContextCreations); // the patient list, then the document counts of its rows
            var component = provider.GetRequiredService<IComponentActivator>() as ModalActivator;
            var modal = component!.Modal!;
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            void Invoke(string name, params object[] args) { typeof(PatientDocumentsModal).GetMethod(name, flags)!.Invoke(modal, args); typeof(ComponentBase).GetMethod("StateHasChanged", flags)!.Invoke(modal, null); }
            async Task InvokeAsync(string name, params object[] args) { await (Task)typeof(PatientDocumentsModal).GetMethod(name, flags)!.Invoke(modal, args)!; typeof(ComponentBase).GetMethod("StateHasChanged", flags)!.Invoke(modal, null); }
            PatientDocumentBundle Bundle() => (PatientDocumentBundle)typeof(PatientDocumentsModal).GetField("bundle", flags)!.GetValue(modal)!;
            string Save(string name)
            {
                var html = view.ToHtmlString();
                var folder = Path.Combine(AppContext.BaseDirectory, "patient-document-preview"); Directory.CreateDirectory(folder);
                File.WriteAllText(Path.Combine(folder, name + ".html"), "<!doctype html><html><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"><link rel=\"stylesheet\" href=\"http://localhost:5180/app.css\"><link rel=\"stylesheet\" href=\"http://localhost:5180/HPM.Web.styles.css\"></head><body>" + html + "</body></html>");
                return html;
            }
            var list = Save("list");
            Assert.Contains("class=\"pd-list\"", list); Assert.Contains("Document Preview Patient", list);
            Assert.DoesNotContain("Sample collection IDs", list); Assert.DoesNotContain("pd-patient-info", list);
            Assert.Matches("Bills <b[^>]*>2</b>", list); Assert.Matches("Samples <b[^>]*>1</b>", list); Assert.Matches("Reports <b[^>]*>1</b>", list);
            Assert.DoesNotContain("pd-chip-rx", list);
            var queryField = typeof(PatientDocumentsModal).GetField("query", flags)!;
            queryField.SetValue(modal, "no-match");
            var previousSearch = InvokeAsync("OnQueryChangedAsync");
            queryField.SetValue(modal, "Preview");
            var currentSearch = InvokeAsync("OnQueryChangedAsync");
            await Task.WhenAll(previousSearch, currentSearch);
            Assert.Equal(beforeOpen + 3, factory.ContextCreations); // counts already known for this row are reused
            Assert.Contains("Document Preview Patient", Save("filtered"));
            queryField.SetValue(modal, "no-match");
            await InvokeAsync("SearchAsync");
            Assert.Contains("No matching patient found.", view.ToHtmlString());
            queryField.SetValue(modal, "");
            await InvokeAsync("SearchAsync");
            var patients = (List<Registration>)typeof(PatientDocumentsModal).GetField("patients", flags)!.GetValue(modal)!;
            var beforeSelect = factory.ContextCreations;
            await InvokeAsync("SelectPatientAsync", Assert.Single(patients));
            Assert.Equal(beforeSelect, factory.ContextCreations); // counts come from the list row
            var selected = Save("selected"); Assert.DoesNotContain("pd-patient-info", selected);
            Assert.Contains("Patient info", selected); Assert.Contains("Patient bills", selected);
            Assert.Contains("Sample collection IDs", selected); Assert.Contains("Diagnostic reports", selected);
            Assert.DoesNotContain("class=\"pd-list\"", selected);
            Assert.Null(typeof(PatientDocumentsModal).GetField("bundle", flags)!.GetValue(modal));
            var initialCounts = (Dictionary<string, int>)typeof(PatientDocumentsModal).GetField("documentCounts", flags)!.GetValue(modal)!;
            Assert.Equal(1, initialCounts["info"]); Assert.Equal(2, initialCounts["bills"]);
            Assert.Equal(1, initialCounts["samples"]); Assert.Equal(1, initialCounts["reports"]);
            await InvokeAsync("ChangeTabAsync", "info");
            Assert.Empty(Bundle().Bills); Assert.Empty(Bundle().Samples); Assert.Empty(Bundle().Reports);
            var info = Save("info");
            Assert.Contains("role=\"dialog\"", info); Assert.Contains("print-a5-sheet", info);
            Assert.Contains("aria-pressed=\"true\"", info); Assert.Contains("aria-pressed=\"false\"", info);
            Assert.Contains("PAT-P001", info); Assert.Contains("<svg", info); Assert.Contains("Road 2, Dhaka", info);
            await InvokeAsync("ChangeTabAsync", "bills");
            Assert.Empty(Bundle().Samples); Assert.Empty(Bundle().Reports);
            var bills = Save("bills"); Assert.Contains("D1", bills); Assert.Contains("D2", bills);
            typeof(PatientDocumentsModal).GetField("filterDate", flags)!.SetValue(modal, DateTime.Today.AddYears(1));
            Invoke("ResetList"); Assert.DoesNotContain("class=\"pd-row\"", view.ToHtmlString());
            Invoke("ClearDate"); Assert.Contains("class=\"pd-row\"", view.ToHtmlString());
            var bundle = Bundle();
            Invoke("OpenBill", bundle.Bills.First());
            var invoice = Save("invoice"); Assert.Contains("pd-invoice", invoice); Assert.Contains("CBC", invoice);
            await InvokeAsync("ChangeTabAsync", "samples");
            Assert.Empty(Bundle().Bills); Assert.Empty(Bundle().Reports);
            Invoke("OpenSample", Bundle().Samples.First());
            var sample = Save("sample"); Assert.Contains("unique-tube-label", sample); Assert.Contains(LabTubeCode.Legacy(1), sample);
            await InvokeAsync("ChangeTabAsync", "reports");
            Assert.Empty(Bundle().Bills); Assert.Empty(Bundle().Samples);
            var reports = Save("reports"); Assert.Contains("/portal/report/1", reports); Assert.DoesNotContain("/portal/report/2", reports);
            Assert.Contains("Awaiting verification", reports);
        });
    }

    private sealed class ModalActivator : IComponentActivator
    {
        public PatientDocumentsModal? Modal;
        public IComponent CreateInstance(Type type)
        {
            var component = (IComponent)Activator.CreateInstance(type)!;
            if (component is PatientDocumentsModal modal) Modal = modal;
            return component;
        }
    }
    private sealed class StaffAuth : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() => Task.FromResult(new AuthenticationState(
            new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "Preview staff"), new Claim(ClaimTypes.Role, RoleNames.Reception)], "Test"))));
    }
    private sealed class TestNav : NavigationManager
    {
        public TestNav() => Initialize("http://localhost/", "http://localhost/patients");
    }
    private sealed class NoJs : IJSRuntime
    {
        public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args) => ValueTask.FromResult(default(T)!);
        public ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken cancellationToken, object?[]? args) => ValueTask.FromResult(default(T)!);
    }
}
