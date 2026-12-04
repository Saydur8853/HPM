using System.Collections;
using System.IO.Compression;
using System.Reflection;
using System.Security.Claims;
using System.Xml.Linq;
using HPM.Web.Components.Common;
using HPM.Web.Components.Pages;
using HPM.Web.Data;
using HPM.Web.Data.Entities;
using HPM.Web.Localization;
using HPM.Web.Services;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace HPM.Web.Tests;

public sealed class PharmacyCatalogueTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly DateTime Today = new(2026, 12, 4);

    [Theory]
    [InlineData("MedicineID")]
    [InlineData("SKU")]
    public async Task Rename_updates_the_original_medicine_and_keeps_stock(string key)
    {
        using var db = CreateDb();
        db.Services.Add(new Service { ID = 42, CategoryID = 3, Name = "Old Brand", Sku = "000042" });
        db.MedicineStoreBalances.Add(new MedicineStoreBalance { ID = 1, ServiceID = 42, MedicineStoreID = 1, Balance = 12.5m });
        db.SaveChanges();
        var row = Row("New Brand", (key, key == "SKU" ? "000042" : "42"));
        await Import(db, row);
        var medicine = Assert.Single(db.Services);
        Assert.Equal(42, medicine.ID);
        Assert.Equal("New Brand", medicine.Name);
        Assert.Equal("000042", medicine.Sku);
        Assert.Equal(12.5m, Assert.Single(db.MedicineStoreBalances).Balance);
        Assert.Equal(42, Assert.Single(db.MedicineStoreBalances).ServiceID);
        Assert.Equal(7, Assert.Single(db.GenericGroups).EnteredBy);
    }

    [Fact]
    public async Task Blank_skus_are_generated_inside_import_and_custom_collisions_are_skipped()
    {
        using var db = CreateDb();
        db.Services.Add(new Service { ID = 10, CategoryID = 3, Name = "Reserved", Sku = "MED-00011" });
        db.SaveChanges();
        await Import(db, Row("New Medicine"));
        var medicine = db.Services.Single(x => x.Name == "New Medicine");
        Assert.Equal("MED-00011-2", medicine.Sku);
        Assert.Equal(2, db.Services.Count());
    }

    [Fact]
    public void Generated_skus_do_not_truncate_six_digit_ids()
    {
        Assert.Equal("MED-100001", MedicineCatalogueRules.AllocateSku(100001, new HashSet<string>()));
    }

    [Theory]
    [InlineData("Type")]
    [InlineData("Generic")]
    [InlineData("Supplier")]
    [InlineData("SaleRate")]
    public async Task Required_fields_cannot_be_bypassed_by_import(string column)
    {
        using var db = CreateDb();
        var row = Row("Incomplete", (column, ""));
        await Import(db, row);
        Assert.Empty(db.Services);
        Assert.Empty(db.MedicineTypes);
        Assert.Empty(db.GenericGroups);
        Assert.Empty(db.PharmacySuppliers);
    }

    [Fact]
    public async Task Conflicting_identifiers_and_duplicate_target_rows_are_rejected()
    {
        using var db = CreateDb();
        db.Services.AddRange(
            new Service { ID = 1, CategoryID = 3, Name = "First", Sku = "ONE" },
            new Service { ID = 2, CategoryID = 3, Name = "Second", Sku = "TWO" });
        db.SaveChanges();
        await Import(db, Row("Rename", ("MedicineID", "1"), ("SKU", "TWO")));
        Assert.Equal("First", db.Services.Single(x => x.ID == 1).Name);
        await Import(db,
            Row("First Rename", ("MedicineID", "1")),
            Row("Second Rename", ("SKU", "ONE")));
        Assert.Equal("First Rename", db.Services.Single(x => x.ID == 1).Name);
        Assert.Equal(2, db.Services.Count());
    }

    [Fact]
    public void Unknown_ids_and_ambiguous_legacy_names_do_not_create_new_medicines()
    {
        var index = new MedicineCatalogueIndex([
            new Service { ID = 1, Name = "Same", Sku = "ONE" },
            new Service { ID = 2, Name = "Same", Sku = "TWO" }]);
        Assert.NotNull(index.Resolve(999, null, "New").Error);
        Assert.NotNull(index.Resolve(null, null, "Same").Error);
        Assert.NotNull(index.Resolve(null, "ONE", "Same").Error);
    }

    [Fact]
    public async Task Read_only_stock_is_not_written_and_legacy_names_still_match()
    {
        using var db = CreateDb();
        db.Services.Add(new Service { ID = 1, CategoryID = 3, Name = "Napa", Sku = "NAP-1" });
        db.MedicineStoreBalances.Add(new MedicineStoreBalance { ServiceID = 1, MedicineStoreID = 1, Balance = 8 });
        db.SaveChanges();
        await Import(db, Row(" napa ", ("SaleRate", "4.50"), ("AvailableStockReadOnly", "999")));
        Assert.Single(db.Services);
        Assert.Equal(4.50m, db.Services.Single().SaleRate);
        Assert.Equal(8, db.MedicineStoreBalances.Single().Balance);
    }

    [Theory]
    [InlineData("stock")]
    [InlineData("openingstock")]
    [InlineData("quantity")]
    [InlineData("balance")]
    public void Editable_stock_headers_are_detected(string column)
    {
        Assert.True(MedicineCatalogueFiles.IsStockInputColumn(column));
        Assert.False(MedicineCatalogueFiles.IsStockInputColumn("availablestockreadonly"));
    }

    [Theory]
    [InlineData("genericComboText", "GenericInputChanged", "GenericID")]
    [InlineData("supplierComboText", "SupplierInputChanged", "SupplierID")]
    public void Editing_combobox_text_clears_the_previous_foreign_key(string field, string handler, string idProperty)
    {
        using var page = CreateMasters();
        var medicine = (Service)typeof(PharmacyMasters).GetField("medicine", Private)!.GetValue(page)!;
        typeof(Service).GetProperty(idProperty)!.SetValue(medicine, 123);
        typeof(PharmacyMasters).GetField(field, Private)!.SetValue(page, "Changed text");
        typeof(PharmacyMasters).GetMethod(handler, Private)!.Invoke(page, null);
        Assert.Null(typeof(Service).GetProperty(idProperty)!.GetValue(medicine));
    }

    [Fact]
    public void Workbook_round_trip_preserves_barcodes_and_uses_numeric_prices_and_quantities()
    {
        IReadOnlyList<string> row = ["=2+2", "Tablet", "Generic", "Supplier", "1.25", "2.50", "5", "No", "001234567890", "42", "7.5"];
        var file = MedicineCatalogueFiles.Export([new("Medicines", MedicineCatalogueFiles.Headers, [row],
            [new(1, "MedicineTypes", 1)], MedicineCatalogueFiles.NumericColumns), new("MedicineTypes", ["TypeName"], [["Tablet"]])]);
        var read = TabularFileReader.Read("export.xlsx", file.Content, "Medicines");
        Assert.Equal(row, read[1]);
        using var zip = new ZipArchive(new MemoryStream(file.Content));
        using var stream = zip.GetEntry("xl/worksheets/sheet1.xml")!.Open();
        var xml = XDocument.Load(stream);
        XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        var cells = xml.Descendants(ns + "c").ToDictionary(x => x.Attribute("r")!.Value);
        Assert.Equal("n", cells["E2"].Attribute("t")!.Value);
        Assert.Equal("n", cells["K2"].Attribute("t")!.Value);
        Assert.Equal("inlineStr", cells["I2"].Attribute("t")!.Value);
        Assert.Equal("inlineStr", cells["A2"].Attribute("t")!.Value);
        Assert.Empty(xml.Descendants(ns + "f"));
        Assert.Equal("2", xml.Descendants(ns + "col").Single(x => x.Attribute("min")!.Value == "9").Attribute("style")!.Value);
        Assert.Equal("B2:B5001", xml.Descendants(ns + "dataValidation").Single().Attribute("sqref")!.Value);
        Assert.StartsWith("INDIRECT(", xml.Descendants(ns + "formula1").Single().Value);
    }

    [Fact]
    public void Large_exports_are_split_without_lost_or_duplicated_medicines()
    {
        var rows = Enumerable.Range(1, 5001).Select(i => (IReadOnlyList<string>)[i.ToString(), $"MED-{i}"]).ToList();
        var file = MedicineCatalogueFiles.Export([new("Medicines", ["MedicineID", "SKU"], rows)]);
        Assert.Equal("zip", file.Extension);
        using var zip = new ZipArchive(new MemoryStream(file.Content));
        Assert.Equal(2, zip.Entries.Count);
        var ids = new List<string>();
        foreach (var part in zip.Entries)
        {
            using var input = part.Open();
            using var buffer = new MemoryStream();
            input.CopyTo(buffer);
            Assert.True(buffer.Length <= MedicineCatalogueFiles.MaxFileBytes);
            var read = TabularFileReader.Read(part.Name, buffer.ToArray());
            Assert.InRange(read.Count - 1, 1, MedicineCatalogueFiles.MaxRows);
            ids.AddRange(read.Skip(1).Select(x => x[0]));
        }
        Assert.Equal(5001, ids.Distinct().Count());
        Assert.Equal(rows.Select(x => x[0]), ids);
    }

    [Fact]
    public void Medicines_sheet_is_read_even_when_a_lookup_sheet_is_first()
    {
        var bytes = XlsxWorkbookBuilder.Build([
            new("Lookup", ["Other"], [["ignore"]]), new("Medicines", ["Name"], [["Napa"]])]);
        Assert.Equal("Napa", TabularFileReader.Read("test.xlsx", bytes, "Medicines")[1][0]);
    }

    [Fact]
    public void Stock_excludes_expired_and_inactive_stores_and_supports_store_filter()
    {
        using var db = CreateDb();
        db.MedicineStores.AddRange(new MedicineStore { ID = 1, Name = "Active", IsActive = true },
            new MedicineStore { ID = 2, Name = "Inactive" }, new MedicineStore { ID = 3, Name = "Other", IsActive = true });
        db.MedicineStoreBalances.AddRange(
            new() { ServiceID = 1, MedicineStoreID = 1, Balance = 10.5m, ExpireDate = Today },
            new() { ServiceID = 1, MedicineStoreID = 1, Balance = 20, ExpireDate = Today.AddDays(-1) },
            new() { ServiceID = 1, MedicineStoreID = 1, Balance = -5 },
            new() { ServiceID = 1, MedicineStoreID = 2, Balance = 100 },
            new() { ServiceID = 1, MedicineStoreID = 3, Balance = 8 });
        db.SaveChanges();
        Assert.Equal(18.5m, PharmacyStockAvailability.Query(db, Today).Sum(x => x.Balance));
        Assert.Equal(10.5m, PharmacyStockAvailability.Query(db, Today, 1).Sum(x => x.Balance));
        var summary = PharmacyStockAvailability.Summarize(db.MedicineStoreBalances.Where(x => x.MedicineStoreID == 1), Today);
        Assert.Equal(10.5m, summary.Available);
        Assert.Equal(20, summary.Expired);
        Assert.Equal(Today, summary.NearestExpiry);
        Assert.Equal(0, PharmacyStockAvailability.Summarize([], Today).Available);
    }

    [Fact]
    public async Task Stock_page_includes_medicines_without_batches_and_separates_expired_stock()
    {
        var database = Guid.NewGuid().ToString();
        using (var db = CreateDb(database))
        {
            db.Services.AddRange(new Service { ID = 1, CategoryID = 3, Name = "Expired only" },
                new Service { ID = 2, CategoryID = 3, Name = "No batches" });
            db.MedicineStores.Add(new MedicineStore { ID = 1, Name = "Pharmacy", IsActive = true });
            db.MedicineStoreBalances.Add(new MedicineStoreBalance { ServiceID = 1, MedicineStoreID = 1, Balance = 20, ExpireDate = DateTime.Today.AddDays(-1) });
            db.SaveChanges();
        }
        using var page = new PharmacyStock();
        var type = typeof(PharmacyStock);
        type.GetProperty("I18n", Private)!.SetValue(page, new I18nService());
        type.GetProperty("DbFactory", Private)!.SetValue(page, new TestDbFactory(database));
        await (Task)type.GetMethod("LoadAsync", Private)!.Invoke(page, null)!;
        var rows = ((IEnumerable)type.GetField("rows", Private)!.GetValue(page)!).Cast<object>().ToList();
        Assert.Equal(2, rows.Count);
        Assert.All(rows, row => Assert.Equal(0m, row.GetType().GetProperty("Balance")!.GetValue(row)));
        var expired = rows.Single(x => (string)x.GetType().GetProperty("MedicineName")!.GetValue(x)! == "Expired only");
        Assert.Equal(20m, expired.GetType().GetProperty("ExpiredBalance")!.GetValue(expired));
    }

    [Fact]
    public void Masters_stock_projection_translates_to_sql_server_without_connecting()
    {
        using var db = new HpmDbContext(new DbContextOptionsBuilder<HpmDbContext>()
            .UseSqlServer("Server=(localdb)\\mssqllocaldb;Database=ModelOnly;Trusted_Connection=True").Options);
        using var page = CreateMasters();
        typeof(PharmacyMasters).GetField("filterStoreId", Private)!.SetValue(page, 7);
        var query = (IQueryable)typeof(PharmacyMasters).GetMethod("BuildMedicineBaseQuery", Private)!.Invoke(page, [db])!;
        var sql = query.ToQueryString();
        Assert.Contains("SUM(", sql);
        Assert.Contains("EXISTS", sql);
        Assert.Contains("Expire", sql);
    }

    private static HpmDbContext CreateDb(string? name = null) => new(new DbContextOptionsBuilder<HpmDbContext>()
        .UseInMemoryDatabase(name ?? Guid.NewGuid().ToString())
        .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options);

    private static PharmacyMasters CreateMasters()
    {
        var page = new PharmacyMasters();
        typeof(PharmacyMasters).GetProperty("I18n", Private)!.SetValue(page, new I18nService());
        return page;
    }

    private static Dictionary<string, string> Row(string name, params (string Key, string Value)[] fields)
    {
        var row = new Dictionary<string, string> { ["Name"] = name, ["Type"] = "Tablet", ["Generic"] = "Paracetamol", ["Supplier"] = "Company", ["SaleRate"] = "2.5" };
        foreach (var field in fields) row[field.Key] = field.Value;
        return row.ToDictionary(x => x.Key.ToLowerInvariant(), x => x.Value);
    }

    private static async Task Import(HpmDbContext db, params Dictionary<string, string>[] values)
    {
        using var widget = new BulkUploadWidget();
        var type = typeof(BulkUploadWidget);
        type.GetProperty("I18n", Private)!.SetValue(widget, new I18nService());
        type.GetProperty("AuthStateProvider", Private)!.SetValue(widget, new TestAuth());
        var uploadTypes = (IEnumerable)type.GetField("UploadTypes", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
        type.GetField("selected", Private)!.SetValue(widget, uploadTypes.Cast<object>().Single(x => (string)x.GetType().GetProperty("Key")!.GetValue(x)! == "medicine"));
        var rows = (IList)type.GetField("rows", Private)!.GetValue(widget)!;
        var rowType = type.GetNestedType("ImportRow", BindingFlags.NonPublic)!;
        for (var i = 0; i < values.Length; i++) rows.Add(Activator.CreateInstance(rowType, i + 2, values[i]));
        await (Task)type.GetMethod("ProcessAsync", Private)!.Invoke(widget, [db, true])!;
    }

    private sealed class TestAuth : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() => Task.FromResult(new AuthenticationState(
            new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "7")], "test"))));
    }

    private sealed class TestDbFactory(string name) : IDbContextFactory<HpmDbContext>
    {
        public HpmDbContext CreateDbContext() => CreateDb(name);
    }
}
