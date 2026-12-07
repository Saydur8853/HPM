using HPM.Web.Data;
using HPM.Web.Data.Entities;

namespace HPM.Web.Services;

public static class SampleCollectionHistoryQuery
{
    public static bool MatchesStatus(string filter, string status, DateTime? collectedAt) =>
        filter == "all" || (filter == "Collected"
            ? collectedAt.HasValue || status is "Collected" or "Received" or "Completed"
            : status == filter);

    // Filter in SQL before pagination, so old collected records are not lost behind recent orders.
    public static IQueryable<CashMemoDInvestigation> Apply(HpmDbContext db, int[] pathologyIds,
        string status, string search, DateTime? from, DateTime? to)
    {
        var start = from?.Date ?? System.Data.SqlTypes.SqlDateTime.MinValue.Value;
        var end = to.HasValue && to.Value.Date < DateTime.MaxValue.Date
            ? to.Value.Date.AddDays(1) : System.Data.SqlTypes.SqlDateTime.MaxValue.Value;
        var query = db.EmergencyMemos.Where(m => m.ModuleID == 2 && m.Items.Any(i =>
            pathologyIds.Contains(i.TestID) && (
                db.LabSampleCollections.Any(t => t.MemoID == m.ID && t.ServiceID == i.TestID &&
                    (status == "all" || (status == "Collected"
                        ? t.CollectedAt != null || t.Status == "Collected" || t.Status == "Received" || t.Status == "Completed"
                        : t.Status == status)) && (t.CollectedAt ?? m.TransDate) >= start && (t.CollectedAt ?? m.TransDate) < end)
                || (!db.LabSampleCollections.Any(t => t.MemoID == m.ID && t.ServiceID == i.TestID) && (
                    db.LabSpecimens.Any(t => t.MemoID == m.ID && t.Tests.Any(test => test.ServiceID == i.TestID) &&
                        (status == "all" || (status == "Collected"
                            ? t.CollectedAt != null || t.Status == "Collected" || t.Status == "Received" || t.Status == "Completed"
                            : t.Status == status)) && (t.CollectedAt ?? m.TransDate) >= start && (t.CollectedAt ?? m.TransDate) < end)
                    || ((status == "all" || status == "Pending") && m.TransDate >= start && m.TransDate < end &&
                        !db.LabSpecimens.Any(t => t.MemoID == m.ID && t.Tests.Any(test => test.ServiceID == i.TestID))))))));
        var term = search.Trim();
        if (term.Length == 0) return query;
        var upper = term.ToUpper();
        var number = term.StartsWith('D') || term.StartsWith('d') ? term[1..] : term;
        long.TryParse(number, out var billId);
        var isTube = LabTubeCode.TryParse(term, out var tubeId);
        var legacyParts = term.Split('-');
        var legacy = legacyParts.Length == 3 && legacyParts[0].Equals("SMP", StringComparison.OrdinalIgnoreCase)
            && long.TryParse(legacyParts[1], out _) && int.TryParse(legacyParts[2], out _);
        var legacyBill = legacy ? long.Parse(legacyParts[1]) : 0;
        var legacyService = legacy ? int.Parse(legacyParts[2]) : 0;
        return query.Where(m => m.ID == billId || m.PatientName.ToUpper().Contains(upper) ||
            (m.PatientID != null && m.PatientID.Contains(term)) || (m.Contact != null && m.Contact.Contains(term)) ||
            m.Items.Any(i => pathologyIds.Contains(i.TestID) && db.Services.Any(s => s.ID == i.TestID && s.Name != null && s.Name.ToUpper().Contains(upper))) ||
            (legacy && m.ID == legacyBill && m.Items.Any(i => i.TestID == legacyService)) ||
            (isTube && db.LabSpecimens.Any(t => t.ID == tubeId && t.MemoID == m.ID)));
    }
}
