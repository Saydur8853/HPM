using HPM.Web.Data;
using HPM.Web.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace HPM.Web.Services;

public sealed record BillScanTest(int ServiceID, string Name);

// What a scanned diagnostic bill needs for the scan decision: money due and which lab reports are published.
public sealed record BillScanInfo(long BillID, string PatientName, decimal Due, bool IsIpd,
    IReadOnlyList<BillScanTest> Ready, IReadOnlyList<BillScanTest> Pending)
{
    public bool HasLabTests => Ready.Count + Pending.Count > 0;
    // An IPD bill is settled with the final bill, so it never blocks a report.
    public bool Paid => IsIpd || Due <= 0;
}

public enum BillScanStep
{
    NotFound,          // popup: bill not found
    OpenBilling,       // the bill opens in Diagnostic Billing, as before
    Print,             // every lab report is published: print it
    AskPrintReady,     // some published, some not: ask to print only the published ones
    OpenResults,       // lab staff: open result entry
    NotPublished,      // popup: no report published yet
    ShowStatus,        // popup: report status, for staff who cannot print
    ShowDue,           // popup: payment due, for staff who cannot open billing or results
    NoLabReport,       // popup: the bill has no lab test
    CreateTubes        // Sample Collection: the bill's tube popup opens there (auto tubes, labels, collected)
}

// Collect: the scan belongs to Sample Collection (made on that page, or by a Sample Collector, whose only page it is).
public sealed record BillScanRoles(bool Admin, bool Lab, bool Billing, bool CanPrint, bool Collect = false);

public static class BillScanRules
{
    public static BillScanStep Decide(BillScanInfo? info, BillScanRoles roles)
    {
        if (info is null) return BillScanStep.NotFound;
        if (roles.Collect) return info.HasLabTests ? BillScanStep.CreateTubes : BillScanStep.NoLabReport;
        if (!info.HasLabTests) return roles.Billing ? BillScanStep.OpenBilling : BillScanStep.NoLabReport;
        if (!info.Paid)
        {
            // Admin, Cashier and Reception collect the due in billing; lab staff keep working on the results.
            if (roles.Admin || roles.Billing) return BillScanStep.OpenBilling;
            return roles.Lab ? BillScanStep.OpenResults : BillScanStep.ShowDue;
        }
        if (info.Pending.Count == 0) return roles.CanPrint ? BillScanStep.Print : BillScanStep.ShowStatus;
        if (info.Ready.Count > 0) return roles.CanPrint ? BillScanStep.AskPrintReady : BillScanStep.ShowStatus;
        return roles.Lab ? BillScanStep.OpenResults : BillScanStep.NotPublished;
    }
}

public sealed class BillScanService(IDbContextFactory<HpmDbContext> factory)
{
    // Null when there is no diagnostic bill with this number.
    public async Task<BillScanInfo?> LoadAsync(long billId, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var bill = await db.EmergencyMemos.AsNoTracking().Include(x => x.Items)
            .SingleOrDefaultAsync(x => x.ID == billId && x.ModuleID == 2, ct);
        if (bill is null) return null;

        // Same due as the sample collection queue and the billing list.
        var gross = bill.Items.Count > 0 ? bill.Items.Sum(x => x.Rate * x.Quantity) : bill.Total;
        var due = Math.Max(0, Math.Max(0, gross - bill.Discount) - bill.Paid);

        var returned = await db.DiagnosticCashMemoReturnItems
            .Where(x => x.CashMemoItem!.MemoID == billId && x.Return!.Status == "Posted")
            .Select(x => x.ServiceID).ToListAsync(ct);
        var testIds = bill.Items.Select(x => x.TestID).Distinct().Where(x => !returned.Contains(x)).ToList();
        var services = await db.Services.AsNoTracking().Where(x => EF.Constant(testIds).Contains(x.ID)).ToListAsync(ct);
        var categoryIds = services.Where(x => x.CategoryID != null).Select(x => x.CategoryID!.Value).Distinct().ToList();
        var categories = await db.ServiceCategories.AsNoTracking().Where(x => EF.Constant(categoryIds).Contains(x.ID)).ToDictionaryAsync(x => x.ID, ct);
        var labTests = services
            .Where(s => DiagnosticTestRouting.IsPathology(s, s.CategoryID is int c ? categories.GetValueOrDefault(c) : null))
            .OrderBy(s => testIds.IndexOf(s.ID))
            .ToList();

        // Published: the test has results and every one of them is verified (as in Pathology Results).
        var results = await db.LabTestResults.AsNoTracking().Where(x => x.MemoID == billId)
            .Select(x => new { x.ServiceID, x.IsVerified }).ToListAsync(ct);
        bool Published(int id) => results.Any(r => r.ServiceID == id) && results.Where(r => r.ServiceID == id).All(r => r.IsVerified);
        BillScanTest Test(Service s) => new(s.ID, string.IsNullOrWhiteSpace(s.Name) ? $"Test #{s.ID}" : s.Name.Trim());

        return new BillScanInfo(bill.ID, bill.PatientName ?? "", due, bill.PatientType == "2",
            labTests.Where(s => Published(s.ID)).Select(Test).ToList(),
            labTests.Where(s => !Published(s.ID)).Select(Test).ToList());
    }
}
