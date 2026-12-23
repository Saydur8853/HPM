using System.Data;
using HPM.Web.Data;
using HPM.Web.Data.Entities;
using HPM.Web.Security;
using Microsoft.EntityFrameworkCore;

namespace HPM.Web.Services;

// Where the printed copy of one test report is: being made in the lab (not published), published but not at the
// counter yet, at the delivery counter, or handed to the patient.
public enum ReportCopyState { InProgress, NotFromLab, AtCounter, Delivered }

public sealed record ReportCopy(int ServiceID, string Name, ReportCopyState State,
    DateTime? AtCounterAt, string? AtCounterBy, DateTime? DeliveredAt, string? DeliveredBy);

public sealed record ReportDeliveryInfo(long BillID, string PatientName, string? PatientID, string? Contact, decimal Due, bool IsIpd,
    IReadOnlyList<ReportCopy> Reports)
{
    // An IPD bill is settled with the final bill, so it never holds a report back.
    public bool Paid => IsIpd || Due <= 0;
    public int Count(ReportCopyState state) => Reports.Count(x => x.State == state);
}

// A scan at the counter while receiving copies from the lab: how many reports were taken in, how many were already there.
public sealed record CounterReceipt(ReportDeliveryInfo? Info, int Received, int AlreadyThere);

public enum ReportDeliveryList { AtCounter, NotFromLab, Delivered }

public sealed record ReportDeliveryRow(long BillID, string PatientName, string? PatientID, string? Contact,
    IReadOnlyList<string> Tests, DateTime? At, string? By);

public sealed class ReportDeliveryService(IDbContextFactory<HpmDbContext> factory)
{
    public const int ListLimit = 300;

    // Null when there is no diagnostic bill with this number.
    public async Task<ReportDeliveryInfo?> LoadAsync(long billId, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        return await LoadAsync(db, billId, ct);
    }

    // The lab's printed copies reached the counter (scanned there): every published report of the bill not yet at the
    // counter, or only the one given. A report not published yet cannot reach the counter.
    public Task<CounterReceipt> ReceiveAtCounterAsync(long billId, int user, int? serviceId = null, CancellationToken ct = default) =>
        ResilientTransaction.ExecuteAsync(factory, async db =>
        {
            var info = await LoadAsync(db, billId, ct);
            if (info is null) return new CounterReceipt(null, 0, 0);
            var reports = info.Reports.Where(x => serviceId == null || x.ServiceID == serviceId).ToList();
            if (serviceId != null && reports.Count == 0) throw new InvalidOperationException("This test is not on the bill.");
            if (serviceId != null && reports[0].State == ReportCopyState.InProgress) throw new InvalidOperationException("This report is not published yet.");
            var take = reports.Where(x => x.State == ReportCopyState.NotFromLab).Select(x => x.ServiceID).ToList();
            var already = reports.Count(x => x.State is ReportCopyState.AtCounter or ReportCopyState.Delivered);
            if (take.Count == 0) return new CounterReceipt(info, 0, already);
            var rows = await RowsAsync(db, billId, take, ct);
            var now = DateTime.Now;
            foreach (var id in take)
            {
                var row = rows.GetValueOrDefault(id);
                if (row is null) { row = new ReportDelivery { MemoID = billId, ServiceID = id }; db.ReportDeliveries.Add(row); }
                row.AtCounterAt = now; row.AtCounterBy = user;
            }
            await db.SaveChangesAsync(ct);
            return new CounterReceipt(await LoadAsync(db, billId, ct), take.Count, already);
        }, IsolationLevel.Serializable, ct);

    // Handed to the patient: only reports at the counter, and only when the bill is paid.
    public Task<ReportDeliveryInfo> DeliverAsync(long billId, IReadOnlyCollection<int> serviceIds, int user, CancellationToken ct = default) =>
        ResilientTransaction.ExecuteAsync(factory, async db =>
        {
            if (serviceIds.Count == 0) throw new ArgumentException("Choose the reports to deliver.");
            var info = await LoadAsync(db, billId, ct) ?? throw new InvalidOperationException("Bill not found.");
            if (!info.Paid) throw new InvalidOperationException("Payment is due on this bill. Collect it before delivering the reports.");
            var chosen = info.Reports.Where(x => serviceIds.Contains(x.ServiceID)).ToList();
            if (chosen.Count != serviceIds.Distinct().Count() || chosen.Any(x => x.State != ReportCopyState.AtCounter))
                throw new InvalidOperationException("Only reports at the counter can be delivered. Refresh and try again.");
            var rows = await RowsAsync(db, billId, chosen.Select(x => x.ServiceID).ToList(), ct);
            var now = DateTime.Now;
            foreach (var report in chosen)
            {
                var row = rows[report.ServiceID];
                row.DeliveredAt = now; row.DeliveredBy = user;
            }
            await db.SaveChangesAsync(ct);
            return (await LoadAsync(db, billId, ct))!;
        }, IsolationLevel.Serializable, ct);

    // A delivery pressed by mistake: the report is back at the counter (administrator only, checked by the page).
    public Task<ReportDeliveryInfo> UndoDeliveryAsync(long billId, int serviceId, CancellationToken ct = default) =>
        ResilientTransaction.ExecuteAsync(factory, async db =>
        {
            var row = await db.ReportDeliveries.SingleOrDefaultAsync(x => x.MemoID == billId && x.ServiceID == serviceId && x.DeliveredAt != null, ct)
                ?? throw new InvalidOperationException("This report is not delivered.");
            row.DeliveredAt = null; row.DeliveredBy = null;
            await db.SaveChangesAsync(ct);
            return (await LoadAsync(db, billId, ct))!;
        }, IsolationLevel.Serializable, ct);

    // AtCounter: every copy waiting at the counter (no date limit). NotFromLab: published reports of bills made in the
    // dates that have not reached the counter. Delivered: copies handed over in the dates. One row a bill, newest first.
    public async Task<IReadOnlyList<ReportDeliveryRow>> ListAsync(ReportDeliveryList list, DateTime from, DateTime to, string? search, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var end = to.Date.AddDays(1);
        var bills = Search(db.EmergencyMemos.AsNoTracking().Where(m => m.ModuleID == 2), search);
        List<(long MemoID, int ServiceID, DateTime? At, int? By)> keys;
        switch (list)
        {
            case ReportDeliveryList.AtCounter:
                keys = (await db.ReportDeliveries.AsNoTracking()
                        .Where(d => d.AtCounterAt != null && d.DeliveredAt == null && bills.Any(m => m.ID == d.MemoID))
                        .OrderByDescending(d => d.AtCounterAt).Take(ListLimit * 4)
                        .Select(d => new { d.MemoID, d.ServiceID, d.AtCounterAt, d.AtCounterBy }).ToListAsync(ct))
                    .Select(x => (x.MemoID, x.ServiceID, x.AtCounterAt, x.AtCounterBy)).ToList();
                break;
            case ReportDeliveryList.Delivered:
                keys = (await db.ReportDeliveries.AsNoTracking()
                        .Where(d => d.DeliveredAt >= from.Date && d.DeliveredAt < end && bills.Any(m => m.ID == d.MemoID))
                        .OrderByDescending(d => d.DeliveredAt).Take(ListLimit * 4)
                        .Select(d => new { d.MemoID, d.ServiceID, d.DeliveredAt, d.DeliveredBy }).ToListAsync(ct))
                    .Select(x => (x.MemoID, x.ServiceID, x.DeliveredAt, x.DeliveredBy)).ToList();
                break;
            default:
                var inDates = bills.Where(m => m.TransDate >= from.Date && m.TransDate < end).Select(m => m.ID);
                var published = await db.LabTestResults.AsNoTracking()
                    .Where(r => inDates.Contains(r.MemoID))
                    .GroupBy(r => new { r.MemoID, r.ServiceID })
                    .Where(g => g.Count(r => !r.IsVerified) == 0)
                    .Select(g => g.Key)
                    .Where(k => !db.ReportDeliveries.Any(d => d.MemoID == k.MemoID && d.ServiceID == k.ServiceID && d.AtCounterAt != null))
                    .OrderByDescending(k => k.MemoID).Take(ListLimit * 4)
                    .ToListAsync(ct);
                keys = published.Select(x => (x.MemoID, x.ServiceID, (DateTime?)null, (int?)null)).ToList();
                break;
        }
        if (keys.Count == 0) return [];

        var memoIds = keys.Select(x => x.MemoID).Distinct().Take(ListLimit).ToList();
        var memos = await db.EmergencyMemos.AsNoTracking().Where(m => EF.Constant(memoIds).Contains(m.ID))
            .Select(m => new { m.ID, m.PatientName, m.PatientID, m.Contact }).ToDictionaryAsync(m => m.ID, ct);
        var serviceIds = keys.Select(x => x.ServiceID).Distinct().ToList();
        var names = await db.Services.AsNoTracking().Where(s => EF.Constant(serviceIds).Contains(s.ID))
            .ToDictionaryAsync(s => s.ID, s => string.IsNullOrWhiteSpace(s.Name) ? $"Test #{s.ID}" : s.Name.Trim(), ct);
        var users = await UserNamesAsync(db, keys.Select(x => x.By), ct);
        return keys.Where(k => memos.ContainsKey(k.MemoID))
            .GroupBy(k => k.MemoID)
            .Select(g =>
            {
                var memo = memos[g.Key];
                var latest = g.OrderByDescending(x => x.At).First();
                return new ReportDeliveryRow(g.Key, memo.PatientName ?? "", memo.PatientID, memo.Contact,
                    g.Select(x => names.GetValueOrDefault(x.ServiceID) ?? $"Test #{x.ServiceID}").Distinct().ToList(),
                    latest.At, latest.By is int u ? users.GetValueOrDefault(u) : null);
            })
            .OrderByDescending(r => r.At ?? DateTime.MinValue).ThenByDescending(r => r.BillID)
            .ToList();
    }

    // Bill number (B00012345 or 12345), patient name, PID or phone.
    private static IQueryable<CashMemoDInvestigation> Search(IQueryable<CashMemoDInvestigation> bills, string? search)
    {
        var term = search?.Trim();
        if (string.IsNullOrEmpty(term)) return bills;
        if (term[0] is 'B' or 'b' && term.Length > 1 && term[1..].All(char.IsDigit))
            return long.TryParse(term[1..], out var billNo) ? bills.Where(m => m.ID == billNo) : bills.Where(_ => false);
        if (term.Length <= 8 && term.All(char.IsDigit) && long.TryParse(term, out var id))
            return bills.Where(m => m.ID == id || (m.PatientID != null && m.PatientID.Contains(term)) || (m.Contact != null && m.Contact.Contains(term)));
        return bills.Where(m => m.PatientName.Contains(term) || (m.PatientID != null && m.PatientID.Contains(term)) || (m.Contact != null && m.Contact.Contains(term)));
    }

    private static async Task<Dictionary<int, ReportDelivery>> RowsAsync(HpmDbContext db, long billId, List<int> serviceIds, CancellationToken ct) =>
        await db.ReportDeliveries.Where(x => x.MemoID == billId && serviceIds.Contains(x.ServiceID)).ToDictionaryAsync(x => x.ServiceID, ct);

    private static async Task<Dictionary<int, string>> UserNamesAsync(HpmDbContext db, IEnumerable<int?> ids, CancellationToken ct)
    {
        var wanted = ids.Where(x => x != null).Select(x => x!.Value).Distinct().ToList();
        if (wanted.Count == 0) return [];
        return (await db.Users.AsNoTracking().Where(x => EF.Constant(wanted).Contains(x.Id))
                .Select(x => new { x.Id, x.DisplayName, x.UserName }).ToListAsync(ct))
            .ToDictionary(x => x.Id, x => new AppUser { DisplayName = x.DisplayName, UserName = x.UserName }.GetEffectiveName());
    }

    // The bill's reports: every test except materials and returned tests, in bill order, with where its copy is.
    private static async Task<ReportDeliveryInfo?> LoadAsync(HpmDbContext db, long billId, CancellationToken ct)
    {
        var bill = await db.EmergencyMemos.AsNoTracking().Include(x => x.Items)
            .SingleOrDefaultAsync(x => x.ID == billId && x.ModuleID == 2, ct);
        if (bill is null) return null;
        // Same due as the sample collection queue, the billing list and the bill scan.
        var gross = bill.Items.Count > 0 ? bill.Items.Sum(x => x.Rate * x.Quantity) : bill.Total;
        var due = Math.Max(0, Math.Max(0, gross - bill.Discount) - bill.Paid);

        var returned = await db.DiagnosticCashMemoReturnItems
            .Where(x => x.CashMemoItem!.MemoID == billId && x.Return!.Status == "Posted")
            .Select(x => x.ServiceID).ToListAsync(ct);
        var testIds = bill.Items.OrderBy(x => x.SLNo).Select(x => x.TestID).Distinct().Where(x => !returned.Contains(x)).ToList();
        var services = await db.Services.AsNoTracking().Where(x => EF.Constant(testIds).Contains(x.ID)).ToListAsync(ct);
        var categoryIds = services.Where(x => x.CategoryID != null).Select(x => x.CategoryID!.Value).Distinct().ToList();
        var categories = await db.ServiceCategories.AsNoTracking().Where(x => EF.Constant(categoryIds).Contains(x.ID)).ToDictionaryAsync(x => x.ID, ct);
        var reportTests = services
            .Where(s => DiagnosticTestRouting.Resolve(s, s.CategoryID is int c ? categories.GetValueOrDefault(c) : null) != DiagnosticTestRouting.Material)
            .OrderBy(s => testIds.IndexOf(s.ID))
            .ToList();

        // Published: the test has results and every one of them is verified (as in Pathology Results and the bill scan).
        var results = await db.LabTestResults.AsNoTracking().Where(x => x.MemoID == billId)
            .Select(x => new { x.ServiceID, x.IsVerified }).ToListAsync(ct);
        bool Published(int id) => results.Any(r => r.ServiceID == id) && results.Where(r => r.ServiceID == id).All(r => r.IsVerified);
        var copies = await db.ReportDeliveries.AsNoTracking().Where(x => x.MemoID == billId).ToDictionaryAsync(x => x.ServiceID, ct);
        var users = await UserNamesAsync(db, copies.Values.SelectMany(x => new[] { x.AtCounterBy, x.DeliveredBy }), ct);
        string? Name(int? id) => id is int u ? users.GetValueOrDefault(u) : null;

        var reports = reportTests.Select(s =>
        {
            var copy = copies.GetValueOrDefault(s.ID);
            var state = copy?.DeliveredAt != null ? ReportCopyState.Delivered
                : copy?.AtCounterAt != null ? ReportCopyState.AtCounter
                : Published(s.ID) ? ReportCopyState.NotFromLab
                : ReportCopyState.InProgress;
            return new ReportCopy(s.ID, string.IsNullOrWhiteSpace(s.Name) ? $"Test #{s.ID}" : s.Name.Trim(), state,
                copy?.AtCounterAt, Name(copy?.AtCounterBy), copy?.DeliveredAt, Name(copy?.DeliveredBy));
        }).ToList();
        return new ReportDeliveryInfo(bill.ID, bill.PatientName ?? "", bill.PatientID, bill.Contact, due, bill.PatientType == "2", reports);
    }
}

// The Report Delivery page takes the scans made while it is open (one per signed-in browser tab):
// a patient's bill barcode (B…) and a printed report's barcode (R…).
public sealed class ReportDeliveryScans
{
    public Func<long, Task>? BillHandler { get; set; }
    public Func<long, Task>? ReportHandler { get; set; }
}

// The 2-second message after a printed report is scanned at the counter.
public static class ReportCounterScan
{
    public static (string Kind, string Title, string Detail) Describe(CounterReceipt receipt, long billId, HPM.Web.Localization.I18nService i18n)
    {
        var bill = $"B{billId:D8}";
        if (receipt.Info is null) return ("error", i18n.T("Bill not found", "বিল পাওয়া যায়নি"), bill);
        var detail = $"{bill} · {receipt.Info.PatientName}";
        if (receipt.Received > 0)
            return ("ok", i18n.T($"Received at counter: {receipt.Received} report{(receipt.Received == 1 ? "" : "s")}", $"কাউন্টারে গ্রহণ: {receipt.Received}টি রিপোর্ট"), detail);
        if (receipt.AlreadyThere > 0)
            return receipt.Info.Count(ReportCopyState.AtCounter) == 0
                ? ("warn", i18n.T("Already delivered", "আগেই ডেলিভারি দেওয়া হয়েছে"), detail)
                : ("warn", i18n.T("Already at the counter", "আগেই কাউন্টারে আছে"), detail);
        return ("error", i18n.T("No published report", "কোনো রিপোর্ট Publish হয়নি"), detail);
    }
}
