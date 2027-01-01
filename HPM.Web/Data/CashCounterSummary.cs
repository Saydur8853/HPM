using HPM.Web.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace HPM.Web.Data;

/// <summary>One receipt (OPD diagnostic bill) cut by the counter, as shown in its collection summary.</summary>
public sealed record CounterReceipt(long MemoId, DateTime Time, string Patient, decimal Total, decimal Discount,
    decimal CollectedWithBill, decimal Due, string Method, IReadOnlyList<PaymentPart>? Parts = null);

/// <summary>What a cash counter took between From and To: receipts, later due collections, refunds, and the cash in hand.</summary>
public sealed record CounterSummary(
    DateTime From, DateTime To,
    IReadOnlyList<CounterReceipt> Receipts,
    decimal DueCollected, int DueReceiptCount,
    decimal Refunded, int RefundCount,
    decimal Cash, IReadOnlyDictionary<string, decimal> NonCashByMethod)
{
    public decimal GrossTotal => Receipts.Sum(x => x.Total);
    public decimal Discount => Receipts.Sum(x => x.Discount);
    public decimal Payable => GrossTotal - Discount;
    public decimal BillCollected => Receipts.Sum(x => x.CollectedWithBill);
    public decimal NetCollected => BillCollected + DueCollected - Refunded;
    public decimal NonCash => NonCashByMethod.Values.Sum();
    public decimal DueOutstanding => Receipts.Sum(x => x.Due);
    public bool HasActivity => Receipts.Count > 0 || DueReceiptCount > 0 || RefundCount > 0;
}

/// <summary>One test on a receipt, for the details report.</summary>
public sealed record CounterReceiptLine(long MemoId, string Test, decimal Rate, int Quantity, decimal Discount)
{
    public decimal Net => Rate * Quantity - Discount;
}

/// <summary>A due collected or a refund paid by the counter, for the details report.</summary>
public sealed record CounterMoneyRow(long MemoId, DateTime Time, string Patient, string Method, decimal Amount, string? Note);

/// <summary>Everything behind a summary: the tests of each receipt, the due receipts and the refunds.</summary>
public sealed record CounterDetails(
    IReadOnlyDictionary<long, List<CounterReceiptLine>> LinesByMemo,
    IReadOnlyList<CounterMoneyRow> DueCollections,
    IReadOnlyList<CounterMoneyRow> Refunds);

/// <summary>
/// Collection summary of a Diagnostic billing counter, and its hand-over to Accounts.
/// Sources: OPD diagnostic memos the user cut (Cash_Memo_DInvestigation), due receipts the user posted
/// (vouchers "DIAG-DUE:{memo}:…") and posted returns the user refunded. Nothing here posts to the ledger.
/// </summary>
public static class CashCounterSummary
{
    private const string DuePrefix = "DIAG-DUE:";

    /// <summary>The selected day up to now (today) or the whole day (a past day).</summary>
    public static (DateTime From, DateTime To) DayWindow(DateTime day, DateTime now) =>
        (day.Date, day.Date >= now.Date ? now : day.Date.AddDays(1));

    public static async Task<CounterSummary> ComputeAsync(HpmDbContext db, int cashierId, DateTime from, DateTime to)
    {
        var (receipts, dues, refunds) = await LoadMoneyAsync(db, cashierId, from, to);
        return Build(from, to, receipts, dues, refunds);
    }

    /// <summary>The month (up to now for the running month), one summary per day that had activity, oldest first.
    /// Each day is built by the same rules as <see cref="ComputeAsync"/>, so a day here matches that day's summary.</summary>
    public static async Task<(CounterSummary Total, List<CounterSummary> Days)> MonthByDayAsync(HpmDbContext db, int cashierId, DateTime month, DateTime now)
    {
        var from = new DateTime(month.Year, month.Month, 1);
        var monthEnd = from.AddMonths(1);
        var to = monthEnd > now ? now : monthEnd;
        if (to <= from) return (Build(from, from, [], [], []), []);

        var (receipts, dues, refunds) = await LoadMoneyAsync(db, cashierId, from, to);
        var days = new List<CounterSummary>();
        for (var d = from; d < to; d = d.AddDays(1))
        {
            var dayTo = d.AddDays(1) < to ? d.AddDays(1) : to;
            var s = Build(d, dayTo,
                receipts.Where(r => r.Time >= d && r.Time < dayTo).ToList(),
                dues.Where(x => x.Time >= d && x.Time < dayTo).ToList(),
                refunds.Where(x => x.Time >= d && x.Time < dayTo).ToList());
            if (s.HasActivity) days.Add(s);
        }
        return (Build(from, to, receipts, dues, refunds), days);
    }

    /// <summary>Money moved by a due receipt or a refund, with its time and method.</summary>
    private sealed record MoneyEntry(DateTime Time, string? Method, decimal Amount);

    private static CounterSummary Build(DateTime from, DateTime to, List<CounterReceipt> receipts, List<MoneyEntry> dues, List<MoneyEntry> refunds)
    {
        var cash = 0m;
        var nonCash = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        void Add(string? method, decimal amount)
        {
            if (amount == 0) return;
            if (AccountingSetup.IsCashMethod(method)) { cash += amount; return; }
            var key = method!.Trim();
            nonCash[key] = nonCash.GetValueOrDefault(key) + amount;
        }
        foreach (var r in receipts)
        {
            if (r.Parts is { Count: > 0 } parts) foreach (var part in parts) Add(part.Method, part.Amount);
            else Add(r.Method, r.CollectedWithBill);
        }
        foreach (var d in dues) Add(d.Method, d.Amount);
        foreach (var r in refunds) Add(r.Method, -r.Amount);

        return new CounterSummary(from, to, receipts, dues.Sum(v => v.Amount), dues.Count,
            refunds.Sum(r => r.Amount), refunds.Count, cash, nonCash);
    }

    private static async Task<(List<CounterReceipt> Receipts, List<MoneyEntry> Dues, List<MoneyEntry> Refunds)> LoadMoneyAsync(
        HpmDbContext db, int cashierId, DateTime from, DateTime to)
    {
        var cashAccountId = await AccountingSetup.PaymentAccountIdAsync(db, PharmacyPaymentMethod.Cash);

        var memoQuery = db.EmergencyMemos.AsNoTracking()
            .Where(m => m.EnteredBy == cashierId && m.TransDate >= from && m.TransDate < to && (m.RegNo == null || m.RegNo == ""));
        var memos = await memoQuery
            .OrderBy(m => m.TransDate)
            .Select(m => new { m.ID, m.TransDate, m.PatientName, m.Total, m.Discount, m.Paid, m.PaymentMethod, m.PaymentRef, m.PaymentSplit })
            .ToListAsync();

        // Due receipts are dated after their bill, so every receipt that can touch these memos (or this period) is on/after `from`.
        var dueVouchers = await db.AccountVouchers.AsNoTracking()
            .Where(v => v.Reference != null && v.Reference.StartsWith(DuePrefix) && v.IsPosted && v.Status != "Cancelled" && v.VoucherDate >= from)
            .Select(v => new
            {
                v.Reference, v.VoucherDate, v.EnteredBy,
                Received = v.Lines.Where(l => l.AccountID == AccountingPosting.PatientReceivable).Sum(l => l.Credit - l.Debit),
                DebitAccount = v.Lines.Where(l => l.AccountID != AccountingPosting.PatientReceivable && l.Debit > 0).Select(l => (int?)l.AccountID).FirstOrDefault()
            })
            .ToListAsync();
        var dueByMemo = dueVouchers
            .Select(v => (Memo: MemoIdOf(v.Reference!), v.Received))
            .Where(x => x.Memo > 0)
            .GroupBy(x => x.Memo)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Received));

        // A sub-query, not an id list: a month can hold thousands of bills.
        var memoIds = memoQuery.Select(m => m.ID);
        var receivableAdjusted = await db.DiagnosticCashMemoReturns.AsNoTracking()
            .Where(r => memoIds.Contains(r.MemoID) && r.Status == "Posted")
            .GroupBy(r => r.MemoID)
            .Select(g => new { g.Key, Amount = g.Sum(r => r.ReceivableAdjustment) })
            .ToDictionaryAsync(x => x.Key, x => x.Amount);

        var receipts = new List<CounterReceipt>(memos.Count);
        foreach (var m in memos)
        {
            var net = Math.Max(0, m.Total - m.Discount);
            var withBill = Math.Max(0, m.Paid - dueByMemo.GetValueOrDefault(m.ID));
            var due = Math.Max(0, net - m.Paid - receivableAdjusted.GetValueOrDefault(m.ID));
            var method = string.IsNullOrWhiteSpace(m.PaymentMethod) ? PharmacyPaymentMethod.Cash : m.PaymentMethod!.Trim();
            // a bill paid with several methods (Card + Cash) counts each part under its own method
            var parts = DiagnosticPaymentSplit.BillParts(m.PaymentMethod, m.PaymentRef, m.PaymentSplit, withBill);
            receipts.Add(new CounterReceipt(m.ID, m.TransDate, m.PatientName ?? "", m.Total, m.Discount, withBill, due,
                DiagnosticPaymentSplit.MethodLabel(parts, method), parts));
        }

        var myDue = dueVouchers.Where(v => v.EnteredBy == cashierId && v.VoucherDate >= from && v.VoucherDate < to && v.Received != 0).ToList();
        var accountIds = myDue.Where(v => v.DebitAccount is int id && id != cashAccountId).Select(v => v.DebitAccount!.Value).Distinct().ToList();
        var accountNames = await db.AccountHeads.AsNoTracking().Where(a => accountIds.Contains(a.ID)).ToDictionaryAsync(a => a.ID, a => a.Name);
        var dues = myDue.Select(v => new MoneyEntry(v.VoucherDate,
            v.DebitAccount is int id && id != cashAccountId ? accountNames.GetValueOrDefault(id, "Bank / MFS") : PharmacyPaymentMethod.Cash,
            v.Received)).ToList();

        var refunds = await db.DiagnosticCashMemoReturns.AsNoTracking()
            .Where(r => r.EnteredBy == cashierId && r.Status == "Posted" && r.RefundAmount > 0 && r.TransDate >= from && r.TransDate < to)
            .Select(r => new MoneyEntry(r.TransDate, r.RefundMethod, r.RefundAmount))
            .ToListAsync();

        return (receipts, dues, refunds);
    }

    /// <summary>Detail rows behind <see cref="ComputeAsync"/> for the same counter and period.</summary>
    public static async Task<CounterDetails> LoadDetailsAsync(HpmDbContext db, int cashierId, DateTime from, DateTime to, CounterSummary summary)
    {
        var memoIds = summary.Receipts.Select(r => r.MemoId).ToList();
        var items = await db.EmergencyMemoItems.AsNoTracking()
            .Where(i => memoIds.Contains(i.MemoID))
            .OrderBy(i => i.MemoID).ThenBy(i => i.SLNo)
            .Select(i => new { i.MemoID, i.TestID, i.Rate, i.Quantity, i.DiscountAmount })
            .ToListAsync();
        var testIds = items.Select(i => i.TestID).Distinct().ToList();
        var testNames = await db.Services.AsNoTracking().Where(x => testIds.Contains(x.ID)).ToDictionaryAsync(x => x.ID, x => x.Name ?? "");
        var lines = items
            .GroupBy(i => i.MemoID)
            .ToDictionary(g => g.Key, g => g.Select(i => new CounterReceiptLine(i.MemoID, testNames.GetValueOrDefault(i.TestID) is { Length: > 0 } n ? n : $"Test #{i.TestID}", i.Rate, i.Quantity, i.DiscountAmount)).ToList());

        var cashAccountId = await AccountingSetup.PaymentAccountIdAsync(db, PharmacyPaymentMethod.Cash);
        var dues = await db.AccountVouchers.AsNoTracking()
            .Where(v => v.Reference != null && v.Reference.StartsWith(DuePrefix) && v.IsPosted && v.Status != "Cancelled"
                        && v.EnteredBy == cashierId && v.VoucherDate >= from && v.VoucherDate < to)
            .OrderBy(v => v.VoucherDate)
            .Select(v => new
            {
                v.Reference, v.VoucherDate,
                Received = v.Lines.Where(l => l.AccountID == AccountingPosting.PatientReceivable).Sum(l => l.Credit - l.Debit),
                DebitAccount = v.Lines.Where(l => l.AccountID != AccountingPosting.PatientReceivable && l.Debit > 0).Select(l => (int?)l.AccountID).FirstOrDefault()
            })
            .ToListAsync();
        var refunds = await db.DiagnosticCashMemoReturns.AsNoTracking()
            .Where(r => r.EnteredBy == cashierId && r.Status == "Posted" && r.RefundAmount > 0 && r.TransDate >= from && r.TransDate < to)
            .OrderBy(r => r.TransDate)
            .Select(r => new { r.MemoID, r.TransDate, r.RefundAmount, r.RefundMethod, r.Reason })
            .ToListAsync();

        var otherMemoIds = dues.Select(d => MemoIdOf(d.Reference!)).Concat(refunds.Select(r => r.MemoID)).Distinct().ToList();
        var patients = await db.EmergencyMemos.AsNoTracking().Where(m => otherMemoIds.Contains(m.ID)).ToDictionaryAsync(m => m.ID, m => m.PatientName ?? "");
        var accountIds = dues.Where(d => d.DebitAccount is int id && id != cashAccountId).Select(d => d.DebitAccount!.Value).Distinct().ToList();
        var accountNames = await db.AccountHeads.AsNoTracking().Where(a => accountIds.Contains(a.ID)).ToDictionaryAsync(a => a.ID, a => a.Name);

        var dueRows = dues.Where(d => d.Received != 0).Select(d =>
        {
            var memo = MemoIdOf(d.Reference!);
            var method = d.DebitAccount is int id && id != cashAccountId ? accountNames.GetValueOrDefault(id, "Bank / MFS") : PharmacyPaymentMethod.Cash;
            return new CounterMoneyRow(memo, d.VoucherDate, patients.GetValueOrDefault(memo, ""), method, d.Received, null);
        }).ToList();
        var refundRows = refunds.Select(r => new CounterMoneyRow(r.MemoID, r.TransDate, patients.GetValueOrDefault(r.MemoID, ""),
            string.IsNullOrWhiteSpace(r.RefundMethod) ? PharmacyPaymentMethod.Cash : r.RefundMethod!, r.RefundAmount, r.Reason)).ToList();

        return new CounterDetails(lines, dueRows, refundRows);
    }

    /// <summary>"DIAG-DUE:123:20261215183000" → 123.</summary>
    public static long MemoIdOf(string reference)
    {
        if (!reference.StartsWith(DuePrefix, StringComparison.Ordinal)) return 0;
        var rest = reference[DuePrefix.Length..];
        var end = rest.IndexOf(':');
        return long.TryParse(end < 0 ? rest : rest[..end], out var id) ? id : 0;
    }

    public static string FormatBreakdown(IReadOnlyDictionary<string, decimal> byMethod) =>
        string.Join(";", byMethod.Where(x => x.Value != 0).OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase).Select(x => $"{x.Key.Replace(";", ",").Replace("=", "-")}={x.Value:0.##}"));

    public static List<(string Method, decimal Amount)> ParseBreakdown(string? text) =>
        (text ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Split('='))
            .Where(p => p.Length == 2 && decimal.TryParse(p[1], System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out _))
            .Select(p => (p[0], decimal.Parse(p[1], System.Globalization.CultureInfo.InvariantCulture)))
            .ToList();

    /// <summary>Summaries of this counter for the day, oldest first.</summary>
    public static Task<List<CashCounterHandover>> HandoversOfDayAsync(HpmDbContext db, int cashierId, DateTime day) =>
        db.CashCounterHandovers.AsNoTracking()
            .Where(x => x.Module == CashCounterHandoverStatus.ModuleDiagnostic && x.CashierID == cashierId && x.BusinessDate == day.Date)
            .OrderBy(x => x.PeriodFrom).ThenBy(x => x.ID)
            .ToListAsync();

    /// <summary>Where the not-yet-sent part of the day starts: the end of the last sent (not returned) summary.</summary>
    public static DateTime UnsentFrom(IEnumerable<CashCounterHandover> handoversOfDay, DateTime day) =>
        handoversOfDay.Where(x => x.Status != CashCounterHandoverStatus.Returned)
            .Select(x => (DateTime?)x.PeriodTo).Max() ?? day.Date;

    /// <summary>Sends the not-yet-sent part of the day to Accounts as a snapshot.</summary>
    public static async Task<CashCounterHandover> SendAsync(HpmDbContext db, int cashierId, string cashierName, DateTime day, DateTime now, string? note)
    {
        if (day.Date > now.Date) throw new InvalidOperationException("A future day cannot be sent.");
        var (_, dayEnd) = DayWindow(day, now);
        var from = UnsentFrom(await HandoversOfDayAsync(db, cashierId, day), day);
        if (from >= dayEnd) throw new InvalidOperationException("Nothing new to send for this day.");
        var s = await ComputeAsync(db, cashierId, from, dayEnd);
        if (!s.HasActivity) throw new InvalidOperationException("Nothing new to send for this day.");

        var row = new CashCounterHandover
        {
            Module = CashCounterHandoverStatus.ModuleDiagnostic,
            BusinessDate = day.Date, CashierID = cashierId, CashierName = Trim(cashierName, 100),
            PeriodFrom = from, PeriodTo = dayEnd,
            ReceiptCount = s.Receipts.Count, GrossTotal = s.GrossTotal, Discount = s.Discount,
            BillCollected = s.BillCollected, DueCollected = s.DueCollected, Refunded = s.Refunded, NetCollected = s.NetCollected,
            CashAmount = s.Cash, NonCashAmount = s.NonCash, DueOutstanding = s.DueOutstanding,
            MethodBreakdown = Trim(FormatBreakdown(s.NonCashByMethod), 400),
            Status = CashCounterHandoverStatus.Sent, SentAt = now, SendNote = Trim(note, 500)
        };
        db.CashCounterHandovers.Add(row);
        await db.SaveChangesAsync();
        return row;
    }

    /// <summary>Accounts receives a sent summary with the cash it counted. A short/excess needs a note.</summary>
    public static async Task<CashCounterHandover> ReceiveAsync(HpmDbContext db, long id, int userId, string userName, decimal countedCash, string? note, DateTime now)
    {
        var row = await db.CashCounterHandovers.FirstOrDefaultAsync(x => x.ID == id)
                  ?? throw new InvalidOperationException("This summary was not found.");
        if (row.Status != CashCounterHandoverStatus.Sent) throw new InvalidOperationException($"This summary is already {row.Status.ToLowerInvariant()}.");
        if (row.CashierID == userId) throw new InvalidOperationException("You cannot receive your own collection.");
        if (countedCash < 0) throw new InvalidOperationException("Counted cash cannot be negative.");
        var counted = Math.Round(countedCash, 2, MidpointRounding.AwayFromZero);
        if (counted != row.CashAmount && string.IsNullOrWhiteSpace(note))
            throw new InvalidOperationException("Counted cash does not match. Write the reason in the note.");
        row.Status = CashCounterHandoverStatus.Received;
        row.ReceivedBy = userId; row.ReceivedByName = Trim(userName, 100); row.ReceivedAt = now;
        row.ReceivedAmount = counted; row.ReceiveNote = Trim(note, 500);
        await db.SaveChangesAsync();
        return row;
    }

    /// <summary>Accounts sends a summary back to the counter (e.g. wrong figures); its period can then be sent again.</summary>
    public static async Task<CashCounterHandover> ReturnAsync(HpmDbContext db, long id, int userId, string userName, string reason, DateTime now)
    {
        var row = await db.CashCounterHandovers.FirstOrDefaultAsync(x => x.ID == id)
                  ?? throw new InvalidOperationException("This summary was not found.");
        if (row.Status != CashCounterHandoverStatus.Sent) throw new InvalidOperationException($"This summary is already {row.Status.ToLowerInvariant()}.");
        if (row.CashierID == userId) throw new InvalidOperationException("You cannot return your own collection.");
        if (string.IsNullOrWhiteSpace(reason)) throw new InvalidOperationException("Write why it is being returned.");
        row.Status = CashCounterHandoverStatus.Returned;
        row.ReturnedBy = userId; row.ReturnedByName = Trim(userName, 100); row.ReturnedAt = now; row.ReturnReason = Trim(reason, 500);
        await db.SaveChangesAsync();
        return row;
    }

    private static string? Trim(string? text, int max)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var t = text.Trim();
        return t.Length <= max ? t : t[..max];
    }
}
