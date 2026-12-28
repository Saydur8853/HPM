using HPM.Web.Data;
using HPM.Web.Data.Entities;

namespace HPM.Web.Services;

public static class SampleCollectionHistoryQuery
{
    public static bool MatchesStatus(string filter, string status, DateTime? collectedAt) =>
        filter == "all" || (filter == "Collected"
            ? status is "Collected" or "Received" or "Completed"
            : filter == "AwaitingReceipt" ? status == "Collected" : status == filter);

    private static readonly string[] NonPathologyTypes =
        [DiagnosticTestRouting.Material, DiagnosticTestRouting.Procedure, DiagnosticTestRouting.Imaging];

    /// <summary>
    /// Pathology service IDs as a SQL sub-query (same rule as <see cref="DiagnosticTestRouting.IsPathology"/>).
    /// Sending thousands of IDs inline made SQL Server compile a huge statement on every load (~0.5 s each).
    /// </summary>
    public static IQueryable<int> PathologyServiceIds(HpmDbContext db, int[] pathologyCategoryIds) =>
        db.Services.Where(s => s.DiagnosticType == DiagnosticTestRouting.Pathology
                || ((s.DiagnosticType == null || !NonPathologyTypes.Contains(s.DiagnosticType))
                    && s.CategoryID != null && pathologyCategoryIds.Contains(s.CategoryID.Value)))
            .Select(s => s.ID);

    // Filter in SQL before pagination, so old collected records are not lost behind recent orders.
    public static IQueryable<CashMemoDInvestigation> Apply(HpmDbContext db, IQueryable<int> pathologyIds,
        string status, string search, DateTime? from, DateTime? to)
    {
        var start = from?.Date ?? System.Data.SqlTypes.SqlDateTime.MinValue.Value;
        var end = to.HasValue && to.Value.Date < DateTime.MaxValue.Date
            ? to.Value.Date.AddDays(1) : System.Data.SqlTypes.SqlDateTime.MaxValue.Value;
        var query = db.EmergencyMemos.Where(m => m.ModuleID == 2 && (
            db.LabSpecimens.Any(t => t.MemoID == m.ID && t.Tests.Any(test => pathologyIds.Contains(test.ServiceID)) &&
                (status == "all" || (status == "Collected"
                    ? t.Status == "Collected" || t.Status == "Received" || t.Status == "Completed"
                    : status == "AwaitingReceipt" ? t.Status == "Collected"
                    : status == "Completed" ? t.Status == "Completed" || (t.Status == "Received" && t.ReceivedAt != null
                        && !t.Tests.Any(test => !db.LabSampleCollections.Any(old => old.MemoID == m.ID
                            && old.ServiceID == test.ServiceID && old.Status == "Completed" && old.CompletedAt >= t.ReceivedAt)))
                    : t.Status == status)) && (t.CollectedAt ?? m.TransDate) >= start && (t.CollectedAt ?? m.TransDate) < end)
            || m.Items.Any(i => pathologyIds.Contains(i.TestID) && (
                (!db.LabSpecimens.Any(t => t.MemoID == m.ID && t.Tests.Any(test => test.ServiceID == i.TestID)) && (
                    db.LabSampleCollections.Any(t => t.MemoID == m.ID && t.ServiceID == i.TestID &&
                        (status == "all" || (status == "Collected"
                            ? t.Status == "Collected" || t.Status == "Received" || t.Status == "Completed"
                            : status == "AwaitingReceipt" ? t.Status == "Collected" : t.Status == status))
                        && (t.CollectedAt ?? m.TransDate) >= start && (t.CollectedAt ?? m.TransDate) < end)
                    || (!db.LabSampleCollections.Any(t => t.MemoID == m.ID && t.ServiceID == i.TestID)
                        && (status == "all" || status == "Pending") && m.TransDate >= start && m.TransDate < end)))
                // Keep partially allocated orders in the collection queue, including repeated occurrences.
                || ((status == "all" || status == "Pending") && m.TransDate >= start && m.TransDate < end
                    && db.LabSpecimens.Any(t => t.MemoID == m.ID && t.Tests.Any(test => test.ServiceID == i.TestID))
                    && db.LabSpecimenTests.Where(test => test.Specimen!.MemoID == m.ID && test.MemoItemID == i.ID)
                        .Select(test => new { test.Occurrence, test.SampleNo }).Distinct().Count()
                        // A test taken in several samples (OGTT) needs a tube per sample.
                        < i.Quantity * (db.LabTestSamples.Any(s => s.ServiceID == i.TestID) ? db.LabTestSamples.Count(s => s.ServiceID == i.TestID) : 1))))));
        var term = search.Trim();
        if (term.Length == 0) return query;
        var upper = term.ToUpper();
        var number = term.TrimStart('#');
        if (number.StartsWith("B-", StringComparison.OrdinalIgnoreCase) || number.StartsWith("D-", StringComparison.OrdinalIgnoreCase)) number = number[2..];
        else if ((number.StartsWith('B') || number.StartsWith('b') || number.StartsWith('D') || number.StartsWith('d')) && number.Length > 1) number = number[1..];
        long.TryParse(number, out var billId);
        var isTube = LabTubeCode.IsTubeCode(term);
        var legacyParts = term.Split('-');
        var legacy = legacyParts.Length == 3 && legacyParts[0].Equals("SMP", StringComparison.OrdinalIgnoreCase)
            && long.TryParse(legacyParts[1], out _) && int.TryParse(legacyParts[2], out _);
        var legacyBill = legacy ? long.Parse(legacyParts[1]) : 0;
        var legacyService = legacy ? int.Parse(legacyParts[2]) : 0;
        return query.Where(m => m.ID == billId || m.PatientName.ToUpper().Contains(upper) ||
            (m.PatientID != null && m.PatientID.Contains(term)) || (m.Contact != null && m.Contact.Contains(term)) ||
            m.Items.Any(i => pathologyIds.Contains(i.TestID) && db.Services.Any(s => s.ID == i.TestID && s.Name != null && s.Name.ToUpper().Contains(upper))) ||
            (legacy && m.ID == legacyBill && m.Items.Any(i => i.TestID == legacyService)) ||
            (isTube && db.LabSpecimens.Any(t => t.Barcode == term && t.MemoID == m.ID)));
    }
}
