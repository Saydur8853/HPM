using HPM.Web.Data;
using HPM.Web.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace HPM.Web.Services;

public sealed record ReportHistoryTest(int ServiceID, string Name, bool Published);

// One report of a patient: the tests of one kind (Pathology, Imaging, Procedure) on one diagnostic bill.
public sealed record ReportHistoryEntry(long BillID, DateTime BilledAt, DateTime? ReportedAt, string Kind, IReadOnlyList<ReportHistoryTest> Tests)
{
    public DateTime When => ReportedAt ?? BilledAt;
    public bool AnyPublished => Tests.Any(x => x.Published);
    public bool AllPublished => Tests.All(x => x.Published);
}

// Every report of a patient, newest first, for the report history on the results pages.
public sealed class PatientReportHistoryService(IDbContextFactory<HpmDbContext> factory)
{
    public async Task<IReadOnlyList<ReportHistoryEntry>> TimelineAsync(string patientId, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var bills = await db.EmergencyMemos.AsNoTracking()
            .Where(x => x.PatientID == patientId && x.ModuleID == 2)
            .Select(x => new { x.ID, x.TransDate }).ToListAsync(ct);
        if (bills.Count == 0) return [];
        var billIds = bills.Select(x => x.ID).ToList();
        var results = await db.LabTestResults.AsNoTracking()
            .Where(x => EF.Constant(billIds).Contains(x.MemoID) && x.Status == "Active")
            .Select(x => new { x.MemoID, x.ServiceID, x.IsVerified, x.ResultValue, x.ReportedAt }).ToListAsync(ct);
        if (results.Count == 0) return [];

        var serviceIds = results.Select(x => x.ServiceID).Distinct().ToList();
        var services = await db.Services.AsNoTracking().Where(x => EF.Constant(serviceIds).Contains(x.ID)).ToDictionaryAsync(x => x.ID, ct);
        var categoryIds = services.Values.Where(x => x.CategoryID != null).Select(x => x.CategoryID!.Value).Distinct().ToList();
        var categories = await db.ServiceCategories.AsNoTracking().Where(x => EF.Constant(categoryIds).Contains(x.ID)).ToDictionaryAsync(x => x.ID, ct);
        string Kind(int id) => services.TryGetValue(id, out var s)
            ? DiagnosticTestRouting.Resolve(s, s.CategoryID is int c ? categories.GetValueOrDefault(c) : null)
            : DiagnosticTestRouting.Imaging;
        string Name(int id) => services.TryGetValue(id, out var s) && !string.IsNullOrWhiteSpace(s.Name) ? s.Name.Trim() : $"Test #{id}";
        var billedAt = bills.ToDictionary(x => x.ID, x => x.TransDate);

        return results
            .GroupBy(x => (x.MemoID, Kind: Kind(x.ServiceID)))
            .Select(g => new ReportHistoryEntry(g.Key.MemoID, billedAt[g.Key.MemoID], g.Max(x => x.ReportedAt), g.Key.Kind,
                g.GroupBy(x => x.ServiceID)
                    // Published: every result of the test is verified (as in Pathology Results and the bill scan).
                    .Select(t => new ReportHistoryTest(t.Key, Name(t.Key), t.All(x => x.IsVerified)))
                    .OrderBy(t => t.Name).ToList()))
            .OrderByDescending(x => x.When).ThenByDescending(x => x.BillID)
            .ToList();
    }
}
