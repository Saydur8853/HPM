using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using HPM.Web.Data;
using HPM.Web.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace HPM.Web.Services;

/// <summary>
/// Keeps a JSON copy of every lab test's report layout (parameters, units, reference ranges, department, review state)
/// in a hospital's writable layout backup.
/// - The file is rewritten automatically whenever the app adds, edits or deletes a parameter or report setting.
/// - When a test has no parameters in the database, its layout is restored from the file.
/// The database stays the source of truth: the file never overwrites parameters that already exist.
/// </summary>
public sealed class LabCatalogService(string catalogPath, IServiceProvider services, ILogger<LabCatalogService> logger)
{
    public const string FileName = "lab-report-parameters.json";
    public const string BackupFileName = "lab-report-parameters.local.json";
    internal static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never
    };
    private readonly SemaphoreSlim fileGate = new(1, 1);
    private readonly object scheduleGate = new();
    private CancellationTokenSource? pendingExport;
    private Catalog? cached;
    private DateTime cachedStamp;

    public sealed record Catalog(int SchemaVersion, DateTime GeneratedAt, string Note, List<CatalogTest> Tests, List<CatalogCategory>? Categories = null);
    public sealed record CatalogTest(int ServiceId, string TestName, string? BilledName, string? Department, string? LayoutStatus,
        string? ReviewNote, List<CatalogParameter> Parameters, CatalogService? Service = null,
        List<string>? Aliases = null, string? PreviousName = null);
    public sealed record CatalogCategory(int Id, string Name, string DiagnosticType, decimal? ServiceCharge = null, bool? IsPercentage = null);
    public sealed record CatalogService(int CategoryId, string DiagnosticType, string? Sku, decimal? SaleRate, int? DeliveryHours,
        decimal? BuyRate = null, bool? IsVATApp = null, int? InvestigationModuleId = null, string? DiscountType = null,
        decimal? DiscountValue = null, DateTime? DiscountStart = null, DateTime? DiscountEnd = null);
    public sealed record CatalogParameter(string Name, string? Unit, string? ReferenceRange, bool IsHeading, bool IsOptional);

    public string CatalogPath => catalogPath;

    /// <summary>The saved layout of one test, or null when the file has none.</summary>
    public CatalogTest? Find(int serviceId) => Read()?.Tests.FirstOrDefault(x => x.ServiceId == serviceId && x.Parameters.Count > 0);

    private Catalog? Read()
    {
        try
        {
            if (!File.Exists(catalogPath)) return null;
            var stamp = File.GetLastWriteTimeUtc(catalogPath);
            if (cached != null && stamp == cachedStamp) return cached;
            var catalog = JsonSerializer.Deserialize<Catalog>(File.ReadAllText(catalogPath), Json);
            cached = catalog; cachedStamp = stamp;
            return catalog;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Lab report catalog {Path} could not be read.", catalogPath);
            return null;
        }
    }

    /// <summary>Writes the current database layouts to the JSON file (atomic replace).</summary>
    public async Task ExportAsync(CancellationToken ct = default)
    {
        var factory = services.GetRequiredService<IDbContextFactory<HpmDbContext>>();
        await using var db = await factory.CreateDbContextAsync(ct);
        var settings = await db.LabReportSettings.AsNoTracking().ToDictionaryAsync(x => x.ServiceID, ct);
        var parameters = await db.LabTestParameters.AsNoTracking().OrderBy(x => x.ServiceID).ThenBy(x => x.SortOrder).ThenBy(x => x.ID).ToListAsync(ct);
        var ids = settings.Keys.Union(parameters.Select(x => x.ServiceID)).ToHashSet();
        var names = await db.Services.AsNoTracking().Where(x => ids.Contains(x.ID)).ToDictionaryAsync(x => x.ID, x => x.Name, ct);
        var previous = Read()?.Tests.ToDictionary(x => x.ServiceId);
        var tests = ids.Where(names.ContainsKey).Select(id =>
        {
            var setting = settings.GetValueOrDefault(id);
            var billed = names[id]?.Trim();
            return new CatalogTest(id,
                previous?.GetValueOrDefault(id)?.TestName is { Length: > 0 } kept ? kept : billed ?? $"Test {id}",
                billed, setting?.Department, setting?.LayoutStatus, setting?.LayoutNote,
                parameters.Where(p => p.ServiceID == id)
                    .Select(p => new CatalogParameter(p.ParameterName, p.Unit, p.ReferenceRange, p.IsHeading, p.IsOptional)).ToList());
        }).OrderBy(x => x.Department ?? "~").ThenBy(x => x.TestName, StringComparer.OrdinalIgnoreCase).ToList();
        var catalog = new Catalog(1, DateTime.Now, "Lab report layout catalog, kept in sync by HPM. serviceId = Service.ID; parameter order = array order.", tests);

        await fileGate.WaitAsync(ct);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(catalogPath)!);
            var temp = catalogPath + ".tmp";
            await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(catalog, Json), ct);
            File.Move(temp, catalogPath, overwrite: true);
            cached = catalog; cachedStamp = File.GetLastWriteTimeUtc(catalogPath);
        }
        finally { fileGate.Release(); }
    }

    /// <summary>Queues an export shortly after a change; several quick saves produce one write.</summary>
    public void ScheduleExport()
    {
        CancellationTokenSource cts;
        lock (scheduleGate)
        {
            pendingExport?.Cancel();
            pendingExport = cts = new CancellationTokenSource();
        }
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(2), cts.Token);
                await ExportAsync(cts.Token);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { logger.LogWarning(ex, "Lab report catalog {Path} could not be updated.", catalogPath); }
        });
    }

    /// <summary>
    /// Restores layouts from the file for tests that exist but have no parameters in the database.
    /// Pass a service id to restore one test only. Returns the number of tests restored.
    /// </summary>
    public async Task<int> RestoreMissingAsync(HpmDbContext db, int? serviceId = null, CancellationToken ct = default)
    {
        var catalog = Read();
        if (catalog == null) return 0;
        var candidates = catalog.Tests.Where(x => x.Parameters.Count > 0 && (serviceId == null || x.ServiceId == serviceId)).ToList();
        if (candidates.Count == 0) return 0;
        var ids = candidates.Select(x => x.ServiceId).ToList();
        var existing = await db.Services.Where(x => ids.Contains(x.ID)).Select(x => x.ID).ToListAsync(ct);
        var configured = (await db.LabTestParameters.Where(x => ids.Contains(x.ServiceID)).Select(x => x.ServiceID).Distinct().ToListAsync(ct)).ToHashSet();
        var settings = await db.LabReportSettings.Where(x => ids.Contains(x.ServiceID)).ToDictionaryAsync(x => x.ServiceID, ct);
        var restored = 0;
        foreach (var test in candidates.Where(x => existing.Contains(x.ServiceId) && !configured.Contains(x.ServiceId)))
        {
            AddParameters(db, test, test.ServiceId);
            var department = LabReportRules.Departments.FirstOrDefault(d => d == test.Department);
            if (department != null && !settings.ContainsKey(test.ServiceId))
                db.LabReportSettings.Add(new LabReportSetting { ServiceID = test.ServiceId, Department = department, LayoutStatus = "Draft", LayoutNote = Clip(test.ReviewNote, 300) });
            restored++;
        }
        if (restored > 0) await db.SaveChangesAsync(ct);
        if (restored > 0) logger.LogInformation("Restored report layouts for {Count} lab test(s) from {Path}.", restored, catalogPath);
        return restored;
    }

    internal static void AddParameters(HpmDbContext db, CatalogTest test, int serviceId)
    {
        for (var i = 0; i < test.Parameters.Count; i++)
        {
            var p = test.Parameters[i];
            db.LabTestParameters.Add(new LabTestParameter
            {
                ServiceID = serviceId, ParameterName = Clip(p.Name, 100)!, Unit = Clip(p.Unit, 50), ReferenceRange = Clip(p.ReferenceRange, 200),
                SortOrder = i + 1, IsHeading = p.IsHeading, IsOptional = p.IsOptional
            });
        }
    }

    internal static string? Clip(string? value, int max)
    {
        var v = value?.Trim();
        return string.IsNullOrEmpty(v) ? null : v.Length > max ? v[..max] : v;
    }
}

/// <summary>Updates the JSON catalog after any saved change to report parameters or report settings.</summary>
public sealed class LabCatalogSaveInterceptor(IServiceProvider services) : SaveChangesInterceptor
{
    // Contexts whose current save touches report layouts (weak keys: no leak if a save fails).
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DbContext, object> Pending = new();

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        Mark(eventData.Context);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Mark(eventData.Context);
        return ValueTask.FromResult(result);
    }

    public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
    {
        Notify(eventData.Context);
        return result;
    }

    public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        Notify(eventData.Context);
        return ValueTask.FromResult(result);
    }

    private static void Mark(DbContext? context)
    {
        if (context == null) return;
        Pending.Remove(context);
        if (context.ChangeTracker.Entries().Any(e => e.Entity is LabTestParameter or LabReportSetting && e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted))
            Pending.Add(context, new object());
    }

    private void Notify(DbContext? context)
    {
        if (context == null || !Pending.Remove(context)) return;
        services.GetRequiredService<LabCatalogService>().ScheduleExport();
    }
}
