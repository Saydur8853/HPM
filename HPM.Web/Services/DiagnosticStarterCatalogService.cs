using System.Data;
using System.Text.Json;
using HPM.Web.Data;
using HPM.Web.Data.Entities;
using Microsoft.EntityFrameworkCore;
using static HPM.Web.Services.LabCatalogService;

namespace HPM.Web.Services;

public sealed class DiagnosticStarterCatalogService(string catalogPath, IDbContextFactory<HpmDbContext> factory)
{
    public sealed record ImportResult(int Categories, int Tests, int Layouts, int Updated = 0, string? AmbiguousTests = null);

    public async Task<ImportResult> ImportAsync(bool onlyIfEmpty, CancellationToken ct = default, bool updateExisting = false)
    {
        if (!File.Exists(catalogPath))
            return new(0, 0, 0);

        await using var file = File.OpenRead(catalogPath);
        var catalog = await JsonSerializer.DeserializeAsync<Catalog>(file, Json, ct);
        if (catalog is not { SchemaVersion: 2, Categories: { Count: > 0 } })
            throw new InvalidOperationException("The diagnostic starter catalog must include categories and test details.");

        var imported = await ResilientTransaction.ExecuteAsync(factory, async db =>
        {
            var categories = await db.ServiceCategories.ToListAsync(ct);
            var diagnosticIds = categories.Where(DiagnosticTestRouting.IsDiagnosticCategory).Select(x => x.ID).ToHashSet();
            var ids = diagnosticIds.ToArray();
            var services = await db.Services.Where(x => x.CategoryID.HasValue && EF.Constant(ids).Contains(x.CategoryID.Value)).ToListAsync(ct);
            if (onlyIfEmpty && services.Count > 0) return new ImportResult(0, 0, 0);

            var categoryMap = new Dictionary<int, int>();
            // Keep newly allocated IDs above the legacy category IDs used by billing.
            var nextCategoryId = Math.Max(101, categories.Select(x => x.ID).Concat(catalog.Categories.Select(x => x.Id)).Max());
            var categoriesAdded = 0;
            foreach (var source in catalog.Categories)
            {
                var name = source.Name.Trim();
                var match = categories.FirstOrDefault(x => Same(x.Name, name));
                if (match != null && (!DiagnosticTestRouting.IsDiagnosticCategory(match)
                    || DiagnosticTestRouting.ResolveCategoryType(match) != source.DiagnosticType))
                    throw new InvalidOperationException($"Category '{name}' already exists with a different type.");
                if (match == null)
                {
                    match = new ServiceCategory
                    {
                        ID = ++nextCategoryId, Name = name, SubID = 8, DiagnosticType = source.DiagnosticType,
                        ServiceCharge = source.ServiceCharge, IsPercentage = source.IsPercentage
                    };
                    db.ServiceCategories.Add(match);
                    categories.Add(match);
                    categoriesAdded++;
                }
                categoryMap.Add(source.Id, match.ID);
            }

            var pairs = new List<(CatalogTest Template, Service Service)>();
            var categoriesById = categories.ToDictionary(x => x.ID);
            var testsAdded = 0;
            var ambiguous = new List<string>();
            foreach (var template in catalog.Tests)
            {
                var source = template.Service ?? throw new InvalidOperationException($"Test '{template.TestName}' has no starter details.");
                var categoryId = categoryMap[source.CategoryId];
                var name = (template.BilledName ?? template.TestName).Trim();
                var sku = Clip(source.Sku, 50) ?? $"HPM-DIAG-{template.ServiceId}";
                var candidates = services.Where(x => x.CategoryID.HasValue &&
                    DiagnosticTestRouting.Resolve(x, categoriesById.GetValueOrDefault(x.CategoryID.Value)) == source.DiagnosticType).ToList();
                var matches = candidates.Where(x => Same(x.Sku, sku)).ToList();
                if (matches.Count == 0)
                    matches = candidates.Where(x => Same(x.Name, name)).ToList();
                if (matches.Count == 0 && !string.IsNullOrWhiteSpace(template.PreviousName))
                    matches = candidates.Where(x => Same(x.Name, template.PreviousName)).ToList();
                if (matches.Count == 0)
                    matches = candidates.Where(x => template.Aliases?.Any(alias => Same(x.Name, alias)) == true).ToList();
                if (matches.Count > 1)
                {
                    var inCategory = matches.Where(x => x.CategoryID == categoryId).ToList();
                    if (inCategory.Count == 1) matches = inCategory;
                }
                if (matches.Count > 1 || (matches.Count == 1 && pairs.Any(x => x.Service == matches[0])))
                {
                    ambiguous.Add(name);
                    continue;
                }
                var match = matches.SingleOrDefault();
                if (match == null)
                {
                    match = new Service
                    {
                        Name = name, Sku = sku, CategoryID = categoryId, DiagnosticType = source.DiagnosticType,
                        SaleRate = source.SaleRate, BuyRate = source.BuyRate, DeliveryHours = source.DeliveryHours,
                        IsVATApp = source.IsVATApp, InvestigationModuleID = source.InvestigationModuleId,
                        DiscountType = source.DiscountType, DiscountValue = source.DiscountValue,
                        DiscountStart = source.DiscountStart, DiscountEnd = source.DiscountEnd
                    };
                    db.Services.Add(match);
                    services.Add(match);
                    testsAdded++;
                }
                else if (updateExisting)
                {
                    match.Name = name;
                    match.Sku = string.IsNullOrWhiteSpace(match.Sku) ? sku : match.Sku;
                    match.SaleRate = source.SaleRate ?? match.SaleRate;
                    match.DeliveryHours = source.DeliveryHours ?? match.DeliveryHours;
                }
                pairs.Add((template, match));
            }
            var updatedIds = db.ChangeTracker.Entries<Service>().Where(x => x.State == EntityState.Modified)
                .Select(x => x.Entity.ID).ToHashSet();
            await db.SaveChangesAsync(ct);

            var matchedIds = pairs.Select(x => x.Service.ID).Distinct().ToArray();
            var parameters = (await db.LabTestParameters.Where(x => EF.Constant(matchedIds).Contains(x.ServiceID))
                .OrderBy(x => x.SortOrder).ThenBy(x => x.ID).ToListAsync(ct)).ToLookup(x => x.ServiceID);
            var settings = (await db.LabReportSettings.Where(x => EF.Constant(matchedIds).Contains(x.ServiceID))
                .Select(x => x.ServiceID).ToListAsync(ct)).ToHashSet();
            var layoutsAdded = 0;
            foreach (var (template, service) in pairs)
            {
                var existingParameters = parameters[service.ID].ToList();
                if (template.Parameters.Count > 0 && existingParameters.Count == 0)
                {
                    AddParameters(db, template, service.ID);
                    layoutsAdded++;
                }
                else if (updateExisting)
                {
                    foreach (var p in template.Parameters)
                    {
                        var existing = existingParameters.FirstOrDefault(x => SameParameter(x.ParameterName, p.Name));
                        if (existing is null)
                        {
                            var added = new LabTestParameter
                            {
                                ServiceID = service.ID, ParameterName = Clip(p.Name, 100)!,
                                Unit = Clip(p.Unit, 50), ReferenceRange = Clip(p.ReferenceRange, 200),
                                IsHeading = p.IsHeading, IsOptional = p.IsOptional,
                                SortOrder = existingParameters.Max(x => x.SortOrder) + 1
                            };
                            db.LabTestParameters.Add(added);
                            existingParameters.Add(added);
                            updatedIds.Add(service.ID);
                            continue;
                        }
                        var unit = Clip(p.Unit, 50) ?? existing.Unit;
                        var range = Clip(p.ReferenceRange, 200) ?? existing.ReferenceRange;
                        if (unit != existing.Unit || range != existing.ReferenceRange) updatedIds.Add(service.ID);
                        existing.Unit = unit;
                        existing.ReferenceRange = range;
                    }
                }
                if (KnownDepartment(template.Department) && settings.Add(service.ID))
                    db.LabReportSettings.Add(new LabReportSetting
                    {
                        ServiceID = service.ID, Department = template.Department!, LayoutStatus = "Draft",
                        LayoutNote = Clip(template.ReviewNote, 300)
                    });
            }
            await db.SaveChangesAsync(ct);
            return new ImportResult(categoriesAdded, testsAdded, layoutsAdded, updatedIds.Count,
                ambiguous.Count == 0 ? null : string.Join(", ", ambiguous));
        }, IsolationLevel.Serializable, ct);
        if (imported.Categories > 0 || imported.Tests > 0 || imported.Updated > 0) HospitalMasterCacheService.InvalidateGlobalCache();
        return imported;
    }

    public async Task<byte[]> ExportAsync(CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var categories = (await db.ServiceCategories.AsNoTracking().OrderBy(x => x.ID).ToListAsync(ct))
            .Where(DiagnosticTestRouting.IsDiagnosticCategory).ToDictionary(x => x.ID);
        var ids = categories.Keys.ToArray();
        var tests = await db.Services.AsNoTracking()
            .Where(x => x.CategoryID.HasValue && EF.Constant(ids).Contains(x.CategoryID.Value))
            .OrderBy(x => x.ID).ToListAsync(ct);
        var testIds = tests.Select(x => x.ID).ToArray();
        var parameters = (await db.LabTestParameters.AsNoTracking().Where(x => EF.Constant(testIds).Contains(x.ServiceID))
            .OrderBy(x => x.SortOrder).ThenBy(x => x.ID).ToListAsync(ct)).ToLookup(x => x.ServiceID);
        var settings = await db.LabReportSettings.AsNoTracking().Where(x => EF.Constant(testIds).Contains(x.ServiceID))
            .ToDictionaryAsync(x => x.ServiceID, ct);
        var entries = tests.Select(test =>
        {
            var setting = settings.GetValueOrDefault(test.ID);
            var category = categories[test.CategoryID!.Value];
            return new CatalogTest(test.ID, test.Name ?? $"Test {test.ID}", test.Name, setting?.Department, setting?.LayoutStatus,
                setting?.LayoutNote, parameters[test.ID].Select(p => new CatalogParameter(p.ParameterName, p.Unit, p.ReferenceRange, p.IsHeading, p.IsOptional)).ToList(),
                new CatalogService(category.ID, DiagnosticTestRouting.Resolve(test, category), test.Sku, test.SaleRate,
                    test.DeliveryHours, test.BuyRate, test.IsVATApp, test.InvestigationModuleID, test.DiscountType,
                    test.DiscountValue, test.DiscountStart, test.DiscountEnd));
        }).ToList();
        var catalog = new Catalog(2, DateTime.Now, "Diagnostic starter master. A null sale rate requires setup before billing.", entries,
            categories.Values.Select(x => new CatalogCategory(x.ID, x.Name, DiagnosticTestRouting.ResolveCategoryType(x),
                x.ServiceCharge, x.IsPercentage)).ToList());
        return JsonSerializer.SerializeToUtf8Bytes(catalog, Json);
    }

    private static bool Same(string? left, string? right) =>
        string.Equals(left?.Trim(), right?.Trim(), StringComparison.OrdinalIgnoreCase);

    internal static bool SameParameter(string? left, string? right)
    {
        if (Same(left, right)) return true;
        var a = NormalizeParameterKey(left);
        var b = NormalizeParameterKey(right);
        return a.Length > 0 && a == b;
    }

    private static readonly Dictionary<string, string> ParameterSynonyms = new(StringComparer.Ordinal)
    {
        ["abobloodgroup"] = "abogroup",
        ["totalcholesterolhdlratio"] = "cholesterolhdlratio",
        ["plateletmorphology"] = "platelets",
        ["comment"] = "impression",
        ["comments"] = "impression",
        ["remarks"] = "impression"
    };

    private static string NormalizeParameterKey(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        var chars = value.Trim().ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray();
        var key = new string(chars);
        return ParameterSynonyms.GetValueOrDefault(key, key);
    }

    private static bool KnownDepartment(string? name) => name != null && LabReportRules.Departments.Contains(name);
}
