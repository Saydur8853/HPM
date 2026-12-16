using HPM.Web.Data;
using HPM.Web.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;

namespace HPM.Web.Tests;

public sealed class CashCounterSummaryTests
{
    private const int Counter = 25, Accounts = 26, OtherCounter = 30;
    private static readonly DateTime Day = new(2026, 12, 15);

    private static HpmDbContext NewDb()
    {
        var db = new HpmDbContext(new DbContextOptionsBuilder<HpmDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options);
        db.AccountHeads.Add(new AccountHead { ID = AccountingPosting.Cash, Code = AccountCodes.Cash, Name = "Cash in Hand", AccountType = "Asset" });
        db.AccountHeads.Add(new AccountHead { ID = 50, Code = "1020", Name = "bKash", AccountType = "Asset" });
        db.SaveChanges();
        return db;
    }

    private static CashMemoDInvestigation Memo(long id, DateTime at, decimal total, decimal discount, decimal paid, string? method = null, int by = Counter, string? regNo = null) =>
        new() { ID = id, PatientName = $"Patient {id}", TransDate = at, Total = total, Discount = discount, Paid = paid, PaymentMethod = method, EnteredBy = by, RegNo = regNo };

    private static AccountVoucher DueReceipt(long memoId, DateTime at, decimal amount, int debitAccount, int by = Counter) => new()
    {
        VoucherNo = $"RV{memoId}{at:HHmmss}", VoucherType = "Receipt", VoucherDate = at, Reference = $"DIAG-DUE:{memoId}:{at:yyyyMMddHHmmss}",
        IsPosted = true, Status = "Approved", EnteredBy = by, TransDate = at,
        Lines = [new AccountVoucherLine { AccountID = debitAccount, Debit = amount }, new AccountVoucherLine { AccountID = AccountingPosting.PatientReceivable, Credit = amount }]
    };

    [Fact]
    public async Task Summary_counts_only_this_counters_opd_receipts_dues_and_refunds()
    {
        await using var db = NewDb();
        db.EmergencyMemos.AddRange(
            Memo(1, Day.AddHours(9), 1000, 100, 900),                  // cash, fully paid
            Memo(2, Day.AddHours(10), 2000, 0, 1500, "bKash"),          // bKash, 500 due
            Memo(3, Day.AddHours(11), 800, 0, 800),                     // 300 of Paid came later as a due receipt
            Memo(4, Day.AddHours(11), 5000, 0, 5000, by: OtherCounter), // another counter
            Memo(5, Day.AddHours(12), 3000, 0, 3000, regNo: "R-1"),     // IPD bill
            Memo(6, Day.AddDays(-1).AddHours(15), 600, 0, 0));          // yesterday's bill, its due collected today
        db.AccountVouchers.AddRange(
            DueReceipt(3, Day.AddHours(14), 300, AccountingPosting.Cash),
            DueReceipt(6, Day.AddHours(15), 600, 50),
            DueReceipt(6, Day.AddHours(16), 999, AccountingPosting.Cash, by: OtherCounter));
        db.DiagnosticCashMemoReturns.Add(new DiagnosticCashMemoReturn { MemoID = 1, RefundAmount = 200, RefundMethod = "Cash", Reason = "Test cancelled", Status = "Posted", EnteredBy = Counter, TransDate = Day.AddHours(17) });
        await db.SaveChangesAsync();

        var s = await CashCounterSummary.ComputeAsync(db, Counter, Day, Day.AddDays(1));

        Assert.Equal(new long[] { 1, 2, 3 }, s.Receipts.Select(r => r.MemoId));
        Assert.Equal(3800, s.GrossTotal);
        Assert.Equal(100, s.Discount);
        Assert.Equal(900 + 1500 + 500, s.BillCollected);     // memo 3: 800 paid − 300 due receipt
        Assert.Equal(300 + 600, s.DueCollected);             // own due receipts of the day only
        Assert.Equal(2, s.DueReceiptCount);
        Assert.Equal(200, s.Refunded);
        Assert.Equal(2900 + 900 - 200, s.NetCollected);
        Assert.Equal(900 + 500 + 300 - 200, s.Cash);
        Assert.Equal(1500 + 600, s.NonCash);
        Assert.Equal(1500 + 600, s.NonCashByMethod["bKash"]);       // bill paid by bKash, and the bKash due receipt (account "bKash")
        Assert.Equal(500, s.DueOutstanding);
        Assert.Equal(s.NetCollected, s.Cash + s.NonCash);
    }

    [Fact]
    public async Task Month_by_day_matches_each_days_summary_and_adds_up()
    {
        await using var db = NewDb();
        var d1 = new DateTime(2026, 11, 3);
        var d2 = new DateTime(2026, 11, 20);
        db.EmergencyMemos.AddRange(
            Memo(1, d1.AddHours(9), 1000, 100, 900),
            Memo(2, d1.AddHours(10), 2000, 0, 1500, "bKash"),
            Memo(3, d2.AddHours(11), 800, 0, 800),                     // 300 of it came on d2 as a due receipt
            Memo(4, d2.AddHours(11), 5000, 0, 5000, by: OtherCounter),
            Memo(5, new DateTime(2026, 10, 31, 20, 0, 0), 700, 0, 0),  // last month
            Memo(6, new DateTime(2026, 12, 1, 9, 0, 0), 900, 0, 900)); // next month
        db.AccountVouchers.Add(DueReceipt(3, d2.AddHours(14), 300, AccountingPosting.Cash));
        db.AccountVouchers.Add(DueReceipt(5, d2.AddHours(15), 700, 50));
        db.DiagnosticCashMemoReturns.Add(new DiagnosticCashMemoReturn { MemoID = 1, RefundAmount = 200, RefundMethod = "Cash", Reason = "x", Status = "Posted", EnteredBy = Counter, TransDate = d2.AddHours(16) });
        await db.SaveChangesAsync();

        var (total, days) = await CashCounterSummary.MonthByDayAsync(db, Counter, new DateTime(2026, 11, 17), new DateTime(2026, 12, 16, 10, 0, 0));

        Assert.Equal(new[] { d1, d2 }, days.Select(d => d.From));
        foreach (var d in days)
        {
            var one = await CashCounterSummary.ComputeAsync(db, Counter, d.From, d.From.AddDays(1));
            Assert.Equal(one.Receipts.Select(r => r.MemoId), d.Receipts.Select(r => r.MemoId));
            Assert.Equal(one.BillCollected, d.BillCollected);
            Assert.Equal(one.DueCollected, d.DueCollected);
            Assert.Equal(one.Refunded, d.Refunded);
            Assert.Equal(one.NetCollected, d.NetCollected);
            Assert.Equal(one.Cash, d.Cash);
            Assert.Equal(one.NonCash, d.NonCash);
            Assert.Equal(one.DueOutstanding, d.DueOutstanding);
        }
        Assert.Equal(3, total.Receipts.Count);
        Assert.Equal(3800, total.GrossTotal);
        Assert.Equal(days.Sum(d => d.NetCollected), total.NetCollected);
        Assert.Equal(900 + 1500 + 500 + 300 + 700 - 200, total.NetCollected);
        Assert.Equal(total.NetCollected, total.Cash + total.NonCash);
    }

    [Fact]
    public async Task Running_month_stops_at_now_and_a_future_month_is_empty()
    {
        await using var db = NewDb();
        db.EmergencyMemos.Add(Memo(1, Day.AddHours(9), 1000, 0, 1000));
        db.EmergencyMemos.Add(Memo(2, Day.AddHours(19), 500, 0, 500));   // after "now"
        await db.SaveChangesAsync();

        var (total, days) = await CashCounterSummary.MonthByDayAsync(db, Counter, Day, Day.AddHours(12));
        Assert.Single(days);
        Assert.Equal(1000, total.GrossTotal);

        var (future, none) = await CashCounterSummary.MonthByDayAsync(db, Counter, Day.AddMonths(1), Day.AddHours(12));
        Assert.Empty(none);
        Assert.Empty(future.Receipts);
    }

    [Fact]
    public async Task Send_receive_and_send_again_covers_only_new_receipts()
    {
        await using var db = NewDb();
        db.EmergencyMemos.Add(Memo(1, Day.AddHours(9), 1000, 0, 1000));
        await db.SaveChangesAsync();

        var first = await CashCounterSummary.SendAsync(db, Counter, "Cash Counter 1", Day, Day.AddHours(18), null);
        Assert.Equal(1000, first.CashAmount);
        Assert.Equal(Day, first.PeriodFrom);
        Assert.Equal(Day.AddHours(18), first.PeriodTo);
        await Assert.ThrowsAsync<InvalidOperationException>(() => CashCounterSummary.SendAsync(db, Counter, "Cash Counter 1", Day, Day.AddHours(18).AddMinutes(5), null));

        var received = await CashCounterSummary.ReceiveAsync(db, first.ID, Accounts, "Accounts Officer", 1000, null, Day.AddHours(18).AddMinutes(10));
        Assert.Equal(CashCounterHandoverStatus.Received, received.Status);
        Assert.Equal("Accounts Officer", received.ReceivedByName);
        Assert.Equal(0, received.Variance);

        db.EmergencyMemos.Add(Memo(2, Day.AddHours(19), 400, 0, 400));
        await db.SaveChangesAsync();
        var second = await CashCounterSummary.SendAsync(db, Counter, "Cash Counter 1", Day, Day.AddHours(20), null);
        Assert.Equal(Day.AddHours(18), second.PeriodFrom);
        Assert.Equal(1, second.ReceiptCount);
        Assert.Equal(400, second.CashAmount);
    }

    [Fact]
    public async Task Receive_rules_own_collection_mismatch_note_and_double_receive()
    {
        await using var db = NewDb();
        db.EmergencyMemos.Add(Memo(1, Day.AddHours(9), 1000, 0, 1000));
        await db.SaveChangesAsync();
        var sent = await CashCounterSummary.SendAsync(db, Counter, "Cash Counter 1", Day, Day.AddHours(18), null);

        await Assert.ThrowsAsync<InvalidOperationException>(() => CashCounterSummary.ReceiveAsync(db, sent.ID, Counter, "Cash Counter 1", 1000, null, Day.AddHours(19)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => CashCounterSummary.ReceiveAsync(db, sent.ID, Accounts, "Accounts Officer", 950, null, Day.AddHours(19)));

        var r = await CashCounterSummary.ReceiveAsync(db, sent.ID, Accounts, "Accounts Officer", 950, "50 short", Day.AddHours(19));
        Assert.Equal(-50, r.Variance);
        await Assert.ThrowsAsync<InvalidOperationException>(() => CashCounterSummary.ReceiveAsync(db, sent.ID, Accounts, "Accounts Officer", 950, "again", Day.AddHours(19)));
    }

    [Fact]
    public async Task Returned_summary_frees_its_period_to_be_sent_again()
    {
        await using var db = NewDb();
        db.EmergencyMemos.Add(Memo(1, Day.AddHours(9), 1000, 0, 1000));
        await db.SaveChangesAsync();
        var sent = await CashCounterSummary.SendAsync(db, Counter, "Cash Counter 1", Day, Day.AddHours(18), null);

        await Assert.ThrowsAsync<InvalidOperationException>(() => CashCounterSummary.ReturnAsync(db, sent.ID, Accounts, "Accounts Officer", " ", Day.AddHours(19)));
        await CashCounterSummary.ReturnAsync(db, sent.ID, Accounts, "Accounts Officer", "Figures wrong", Day.AddHours(19));

        var again = await CashCounterSummary.SendAsync(db, Counter, "Cash Counter 1", Day, Day.AddHours(20), null);
        Assert.Equal(Day, again.PeriodFrom);
        Assert.Equal(1000, again.CashAmount);
    }

    [Fact]
    public async Task Details_list_tests_of_each_receipt_dues_and_refunds()
    {
        await using var db = NewDb();
        db.Services.AddRange(new Service { ID = 7, Name = "CBC" }, new Service { ID = 8, Name = "Lipid Profile" });
        var memo = Memo(1, Day.AddHours(9), 1500, 150, 1350);
        memo.Items.Add(new CashMemoSubDInvestigation { SLNo = 1, TestID = 7, Rate = 500, Quantity = 1, DiscountAmount = 50 });
        memo.Items.Add(new CashMemoSubDInvestigation { SLNo = 2, TestID = 8, Rate = 1000, Quantity = 1, DiscountAmount = 100 });
        db.EmergencyMemos.AddRange(memo, Memo(6, Day.AddDays(-1), 600, 0, 600));
        db.AccountVouchers.Add(DueReceipt(6, Day.AddHours(15), 600, 50));
        db.DiagnosticCashMemoReturns.Add(new DiagnosticCashMemoReturn { MemoID = 1, RefundAmount = 450, RefundMethod = "Cash", Reason = "CBC not done", Status = "Posted", EnteredBy = Counter, TransDate = Day.AddHours(17) });
        await db.SaveChangesAsync();

        var s = await CashCounterSummary.ComputeAsync(db, Counter, Day, Day.AddDays(1));
        var d = await CashCounterSummary.LoadDetailsAsync(db, Counter, Day, Day.AddDays(1), s);

        Assert.Equal(new[] { "CBC", "Lipid Profile" }, d.LinesByMemo[1].Select(l => l.Test));
        Assert.Equal(1350, d.LinesByMemo[1].Sum(l => l.Net));
        var due = Assert.Single(d.DueCollections);
        Assert.Equal((6L, "bKash", 600m, "Patient 6"), (due.MemoId, due.Method, due.Amount, due.Patient));
        var refund = Assert.Single(d.Refunds);
        Assert.Equal((1L, 450m, "CBC not done"), (refund.MemoId, refund.Amount, refund.Note));
    }

    [Fact]
    public void Day_window_breakdown_and_reference_helpers()
    {
        Assert.Equal((Day, Day.AddHours(18)), CashCounterSummary.DayWindow(Day, Day.AddHours(18)));
        Assert.Equal((Day, Day.AddDays(1)), CashCounterSummary.DayWindow(Day, Day.AddDays(2)));
        Assert.Equal(123, CashCounterSummary.MemoIdOf("DIAG-DUE:123:20261215183000"));
        Assert.Equal(0, CashCounterSummary.MemoIdOf("DIAGNOSTIC:123"));
        var text = CashCounterSummary.FormatBreakdown(new Dictionary<string, decimal> { ["bKash"] = 6000, ["Card"] = 2500.5m });
        Assert.Equal("bKash=6000;Card=2500.5", text);
        Assert.Equal([("bKash", 6000m), ("Card", 2500.5m)], CashCounterSummary.ParseBreakdown(text));
    }
}
