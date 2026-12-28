using System.Reflection;
using System.Security.Claims;
using HPM.Web.Components.Common;
using HPM.Web.Data;
using HPM.Web.Data.Entities;
using HPM.Web.Localization;
using HPM.Web.Security;
using HPM.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;

namespace HPM.Web.Tests;

public sealed class PatientCsvTests
{
    private sealed class Factory : IDbContextFactory<HpmDbContext>
    {
        private readonly DbContextOptions<HpmDbContext> options = new DbContextOptionsBuilder<HpmDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning)).Options;
        public HpmDbContext CreateDbContext() => new(options);
    }

    [Theory]
    [InlineData("male", "Male")]
    [InlineData("F", "Female")]
    [InlineData(" Other ", "Other")]
    [InlineData("x", null)]
    public void Sex_accepts_words_and_letters(string input, string? expected) => Assert.Equal(expected, PatientCsv.NormalizeSex(input));

    [Fact]
    public void Cell_values_are_cleaned_and_protected()
    {
        Assert.Equal("01712345678", PatientCsv.NormalizeContact("1712345678")); // spreadsheet dropped the leading zero
        Assert.Equal("01712345678", PatientCsv.NormalizeContact("01712345678"));
        Assert.Equal("1234", PatientCsv.NormalizeContact("1234"));
        Assert.Equal("AB+", PatientCsv.NormalizeBloodGroup("ab +ve"));
        Assert.Equal("O-", PatientCsv.NormalizeBloodGroup("O negative"));
        Assert.Null(PatientCsv.NormalizeBloodGroup("C+"));

        Assert.Equal("'=HYPERLINK(1)", PatientCsv.SafeCell("=HYPERLINK(1)"));
        Assert.Equal("+8801712345678", PatientCsv.SafeCell("+8801712345678")); // a phone number stays as it is
        Assert.Equal("'-cmd", PatientCsv.SafeCell("-cmd"));
        Assert.Equal("=HYPERLINK(1)", PatientCsv.ReadCell("'=HYPERLINK(1)"));
        Assert.Equal("'quoted", PatientCsv.ReadCell("'quoted"));

        var today = new DateTime(2026, 12, 17);
        Assert.Equal(new DateTime(1991, 12, 17), PatientCsv.BirthDateFromAge("35", today, out var e1)); Assert.Null(e1);
        Assert.Equal(new DateTime(2026, 6, 17), PatientCsv.BirthDateFromAge("6M", today, out _));
        Assert.Null(PatientCsv.BirthDateFromAge("abc", today, out var e2)); Assert.NotNull(e2);
        Assert.Null(PatientCsv.BirthDateFromAge("200", today, out var e3)); Assert.NotNull(e3);
    }

    [Fact]
    public async Task Export_follows_the_list_filter_and_reads_back_as_the_same_columns()
    {
        var factory = new Factory();
        await using (var db = factory.CreateDbContext())
        {
            db.Registrations.AddRange(
                new() { PatientID = "P0000000001", Name = "=HYPERLINK(1)", Sex = "Male", Contact = "01711111111", DateOfBirth = new(1990, 1, 2), PhotoData = "photo", TransDate = DateTime.Today },
                new() { PatientID = "P0000000002", Name = "Deleted", Sex = "Male", IsDeleted = true, TransDate = DateTime.Today },
                new() { PatientID = "P0000000003", Name = "Old Female", Sex = "Female", TransDate = DateTime.Today.AddDays(-40) });
            await db.SaveChangesAsync();
        }

        await using var read = factory.CreateDbContext();
        var all = TabularFileReader.Read("p.csv", await PatientCsv.BuildExportAsync(read, null));
        Assert.Equal(PatientCsv.Columns.Select(c => c.Name), all[0]);
        Assert.Equal(3, all.Count); // header + 2 active patients; the deleted one is left out
        var first = all[1];
        Assert.Equal("P0000000001", first[0]);
        Assert.Equal("'=HYPERLINK(1)", first[1]);
        Assert.Equal("01711111111", first[5]);
        Assert.Equal("1990-01-02", first[3]);
        Assert.DoesNotContain("photo", string.Join(",", first));

        var today = TabularFileReader.Read("p.csv", await PatientCsv.BuildExportAsync(read, new PatientListFilter(null, DateTime.Today, DateTime.Today, null)));
        Assert.Equal("P0000000001", Assert.Single(today.Skip(1))[0]);
        var female = TabularFileReader.Read("p.csv", await PatientCsv.BuildExportAsync(read, new PatientListFilter(null, null, null, "Female")));
        Assert.Equal("P0000000003", Assert.Single(female.Skip(1))[0]);

        var template = TabularFileReader.Read("t.csv", PatientCsv.BuildTemplate());
        Assert.Equal(2, template.Count);
        Assert.Equal("Rahim Uddin", template[1][1]);
    }

    [Fact]
    public async Task Import_adds_new_patients_with_running_ids_updates_existing_and_reports_bad_rows()
    {
        var factory = new Factory();
        await using (var db = factory.CreateDbContext())
        {
            db.Registrations.AddRange(
                new() { PatientID = "P0000000001", Name = "Existing One", Sex = "Male", Contact = "01700000000", PhotoData = "photo-1", TransDate = DateTime.Today.AddDays(-5) },
                new() { PatientID = "P0000000002", Name = "Gone", Sex = "Male", IsDeleted = true },
                new() { PatientID = "P0000000003", Name = "Same Again", Sex = "Female", Contact = "01800000000" });
            await db.SaveChangesAsync();
        }

        var services = new ServiceCollection(); services.AddLogging(); services.AddMemoryCache(); services.AddAuthorizationCore();
        services.AddSingleton<IDbContextFactory<HpmDbContext>>(factory);
        services.AddSingleton<HospitalLicenseService>(); services.AddSingleton<I18nService>();
        services.AddSingleton<HospitalSetupService>(); services.AddSingleton<HospitalMasterCacheService>();
        services.AddSingleton<AuthenticationStateProvider, StaffAuth>(); services.AddSingleton<IJSRuntime, NoJs>();
        services.AddSingleton<NavigationManager, TestNav>(); services.AddSingleton<IBarcodeQrService, BarcodeQrService>();
        var activator = new WidgetActivator(); services.AddSingleton<IComponentActivator>(activator);
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            await renderer.RenderComponentAsync<BulkUploadWidget>(ParameterView.FromDictionary(new Dictionary<string, object?> { [nameof(BulkUploadWidget.TypeKey)] = "patient" }));
            var widget = activator.Widget!;
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var rowType = typeof(BulkUploadWidget).GetNestedType("ImportRow", flags)!;
            object Row(int no, params (string Key, string Value)[] cells) =>
                Activator.CreateInstance(rowType, no, cells.ToDictionary(c => c.Key, c => c.Value, StringComparer.OrdinalIgnoreCase))!;
            var rows = (System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(rowType))!;
            rows.Add(Row(2, ("name", "New Karim"), ("sex", "m"), ("contact", "1712345678"), ("age", "30"), ("bloodgroup", "b+ve"), ("presentdistrict", "Dhaka")));
            rows.Add(Row(3, ("patientid", "p0000000001"), ("name", "Existing One"), ("sex", "Male"), ("contact", "01799999999")));
            rows.Add(Row(4, ("patientid", "P0000000003"), ("name", "Same Again"), ("sex", "Female")));
            rows.Add(Row(5, ("patientid", "P0000000002"), ("name", "Gone"), ("sex", "Male")));
            rows.Add(Row(6, ("patientid", "P0000000099"), ("name", "Nobody"), ("sex", "Male")));
            rows.Add(Row(7, ("name", "Bad Sex"), ("sex", "X")));
            rows.Add(Row(8, ("name", "Same Again"), ("sex", "Female"), ("contact", "01800000000"), ("registeredon", "2026-01-05")));
            typeof(BulkUploadWidget).GetField("rows", flags)!.SetValue(widget, rows);

            await (Task)typeof(BulkUploadWidget).GetMethod("ValidateAsync", flags)!.Invoke(widget, null)!;
            string Status(int i) => rowType.GetProperty("Status")!.GetValue(rows[i])!.ToString()!;
            string Messages(int i) => string.Join(" | ", (List<string>)rowType.GetProperty("Messages")!.GetValue(rows[i])!);
            Assert.Equal(["New", "Update", "Skip", "Error", "Error", "Error", "New"], Enumerable.Range(0, 7).Select(Status));
            Assert.Contains("deleted", Messages(3));
            Assert.Contains("not found", Messages(4));
            Assert.Contains("Sex 'X'", Messages(5));
            Assert.Contains("P0000000003", Messages(6)); // probable duplicate is a warning, not an error

            await (Task)typeof(BulkUploadWidget).GetMethod("ImportAsync", flags)!.Invoke(widget, null)!;
        });

        await using var check = factory.CreateDbContext();
        var karim = await check.Registrations.SingleAsync(x => x.Name == "New Karim");
        Assert.Equal("P0000000004", karim.PatientID); // after the deleted P0000000002 and the others
        Assert.Equal("Male", karim.Sex);
        Assert.Equal("01712345678", karim.Contact);
        Assert.Equal("B+", karim.BloodGroup);
        Assert.Equal("Dhaka", karim.PresentDistrict);
        Assert.Equal(DateTime.Today.AddYears(-30), karim.DateOfBirth);
        var again = await check.Registrations.SingleAsync(x => x.Name == "Same Again" && x.PatientID != "P0000000003");
        Assert.Equal("P0000000005", again.PatientID);
        Assert.Equal(new DateTime(2026, 1, 5), again.TransDate.Date);
        var one = await check.Registrations.SingleAsync(x => x.PatientID == "P0000000001");
        Assert.Equal("01799999999", one.Contact);
        Assert.Equal("photo-1", one.PhotoData); // the update never touches the photo
        Assert.Equal(5, await check.Registrations.IgnoreQueryFilters().CountAsync());
        Assert.Equal(5, (await check.NumberCounters.SingleAsync()).LastValue);
    }

    private sealed class WidgetActivator : IComponentActivator
    {
        public BulkUploadWidget? Widget;
        public IComponent CreateInstance(Type type)
        {
            var component = (IComponent)Activator.CreateInstance(type)!;
            if (component is BulkUploadWidget widget) Widget = widget;
            return component;
        }
    }
    private sealed class StaffAuth : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() => Task.FromResult(new AuthenticationState(
            new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "Import staff"), new Claim(ClaimTypes.NameIdentifier, "7"), new Claim(ClaimTypes.Role, RoleNames.Reception)], "Test"))));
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
