using HPM.Web.Data;
using HPM.Web.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace HPM.Web.Services;

/// <summary>Who referred a diagnostic bill when the doctor is not in the doctors list.</summary>
public static class DiagnosticReferral
{
    /// <summary>
    /// The hand-typed referring doctor of a bill (e.g. from another hospital), or null when the bill has a listed
    /// doctor or no referrer. A listed doctor (DoctorID) always wins.
    /// </summary>
    public static string? OutsideDoctor(int? doctorId, string? referredByName) =>
        doctorId is null or <= 0 && !string.IsNullOrWhiteSpace(referredByName) ? referredByName.Trim() : null;

    public static string? OutsideDoctor(CashMemoDInvestigation? bill) =>
        bill is null ? null : OutsideDoctor(bill.DoctorID, bill.ReferredByName);

    /// <summary>
    /// Outside doctors already typed on earlier bills, most recently used first, so the next bill can pick
    /// the same name instead of typing it again. Names differing only in case or spacing count once.
    /// </summary>
    public static async Task<List<string>> RecentOutsideDoctorsAsync(HpmDbContext db, int take = 500, CancellationToken cancellationToken = default)
    {
        var rows = await db.EmergencyMemos.AsNoTracking()
            .Where(x => (x.DoctorID == null || x.DoctorID <= 0) && x.ReferredByName != null && x.ReferredByName != "")
            .GroupBy(x => x.ReferredByName!)
            .Select(g => new { Name = g.Key, LastBill = g.Max(x => x.ID) })
            .OrderByDescending(x => x.LastBill)
            .Take(take * 2)
            .ToListAsync(cancellationToken);
        return rows.Select(x => x.Name.Trim())
            .Where(x => x.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(take)
            .ToList();
    }

    /// <summary>
    /// The saved outside doctors that match what is typed (2+ letters): names starting with it first,
    /// then names containing it, each group in most-recently-used order.
    /// </summary>
    public static List<string> Matching(IReadOnlyList<string> names, string? typed, int take = 6)
    {
        var term = typed?.Trim() ?? string.Empty;
        if (term.Length < 2) return [];
        return names
            .Where(n => n.Contains(term, StringComparison.OrdinalIgnoreCase))
            .OrderBy(n => n.StartsWith(term, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .Take(take)
            .ToList();
    }

    /// <summary>The saved spelling of a name typed again (ignoring case and spacing), or null when it is new.</summary>
    public static string? SavedSpelling(IReadOnlyList<string> names, string? typed)
    {
        var term = typed?.Trim();
        return string.IsNullOrEmpty(term) ? null : names.FirstOrDefault(n => string.Equals(n, term, StringComparison.OrdinalIgnoreCase));
    }
}
