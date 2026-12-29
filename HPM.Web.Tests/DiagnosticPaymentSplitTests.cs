using HPM.Web.Data;
using HPM.Web.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;

namespace HPM.Web.Tests;

// One diagnostic bill paid with two methods at the counter: 7,080 = Card 5,000 + Cash 2,080, nothing due.
public sealed class DiagnosticPaymentSplitTests
{
    private const int Bank = 40, Revenue = 60;

    private static HpmDbContext NewDb() => new(new DbContextOptionsBuilder<HpmDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString())
        .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
        .Options);

    [Fact]
    public void Parts_round_trip_merge_the_same_method_and_drop_empty_lines()
    {
        var text = DiagnosticPaymentSplit.Format([
            new PaymentPart("Card", " 1234 ", 3000), new PaymentPart("Cash", "ignored", 2080),
            new PaymentPart("card", "99", 2000), new PaymentPart("bKash", null, 0)]);
        var parts = DiagnosticPaymentSplit.Parse(text);

        Assert.Equal(2, parts.Count);
        Assert.Equal(new PaymentPart("Card", "1234, 99", 5000), parts[0]);
        Assert.Equal(new PaymentPart("Cash", null, 2080), parts[1]);   // cash keeps no reference
        Assert.Null(DiagnosticPaymentSplit.Format([new PaymentPart("Card", null, 5000), new PaymentPart("Cash", null, 0)]));
        Assert.Empty(DiagnosticPaymentSplit.Parse("not json"));
    }

    [Fact]
    public void Bill_parts_use_the_split_only_when_it_adds_up()
    {
        var split = DiagnosticPaymentSplit.Format([new PaymentPart("Card", "77", 5000), new PaymentPart("Cash", null, 2080)]);

        var parts = DiagnosticPaymentSplit.BillParts("Card", "77", split, 7080);
        Assert.Equal(["Card", "Cash"], parts.Select(p => p.Method));
        Assert.Equal(2080, DiagnosticPaymentSplit.CashPart(parts));
        Assert.Equal("Card + Cash", DiagnosticPaymentSplit.MethodLabel(parts));
        Assert.Equal(" via Card 5,000.00 (Ref: 77) + Cash 2,080.00", DiagnosticPaymentSplit.Narration(parts));

        // does not add up (an older save): all of it by the memo's method, as before
        var fallback = DiagnosticPaymentSplit.BillParts("Card", "77", split, 6000);
        Assert.Equal(new PaymentPart("Card", "77", 6000), Assert.Single(fallback));
        Assert.Empty(DiagnosticPaymentSplit.BillParts(null, null, null, 0));
        Assert.Equal("", DiagnosticPaymentSplit.Narration([new PaymentPart("Cash", null, 100)]));
    }

    [Fact]
    public async Task Bill_voucher_debits_each_method_and_reposts_only_when_the_parts_change()
    {
        await using var db = NewDb();
        var day = new DateTime(2026, 12, 29, 10, 0, 0);
        async Task Post(params (int Account, decimal Amount)[] payments)
        {
            await OperationalAccounting.SyncSplitRevenueAsync(db, "DIAGNOSTIC:28", 28, 7080m, payments.Sum(x => x.Amount), day, 1,
                "Diagnostic memo #28", null, Revenue, payments.Length > 0 ? payments[0].Account : AccountingPosting.Cash, payments: payments);
            await db.SaveChangesAsync();
        }

        await Post((Bank, 5000m), (AccountingPosting.Cash, 2080m));
        Assert.Equal(5000m, Debit(db, Bank));
        Assert.Equal(2080m, Debit(db, AccountingPosting.Cash));
        Assert.Equal(0m, Debit(db, AccountingPosting.PatientReceivable));  // nothing due
        Assert.Equal(7080m, -Debit(db, Revenue));

        // saved again unchanged: no new voucher
        var vouchers = db.AccountVouchers.Count();
        await Post((Bank, 5000m), (AccountingPosting.Cash, 2080m));
        Assert.Equal(vouchers, db.AccountVouchers.Count());

        // changed to Card 4,000 + Cash 3,080: reversed and posted again
        await Post((Bank, 4000m), (AccountingPosting.Cash, 3080m));
        Assert.Equal(4000m, Debit(db, Bank));
        Assert.Equal(3080m, Debit(db, AccountingPosting.Cash));

        // back to all cash
        await Post((AccountingPosting.Cash, 7080m));
        Assert.Equal(0m, Debit(db, Bank));
        Assert.Equal(7080m, Debit(db, AccountingPosting.Cash));

        await Assert.ThrowsAsync<InvalidOperationException>(() => OperationalAccounting.SyncSplitRevenueAsync(db, "DIAGNOSTIC:28", 28,
            7080m, 7080m, day, 1, "x", null, Revenue, Bank, payments: [(Bank, 5000m)]));
    }

    [Fact]
    public async Task Counter_summary_counts_each_part_under_its_method()
    {
        await using var db = NewDb();
        db.AccountHeads.Add(new AccountHead { ID = AccountingPosting.Cash, Code = AccountCodes.Cash, Name = "Cash in Hand", AccountType = "Asset" });
        var day = new DateTime(2026, 12, 29);
        db.EmergencyMemos.Add(new CashMemoDInvestigation
        {
            ID = 28, PatientName = "Split", TransDate = day.AddHours(10), Total = 7080, Paid = 7080, EnteredBy = 25,
            PaymentMethod = "Card", PaymentRef = "77",
            PaymentSplit = DiagnosticPaymentSplit.Format([new PaymentPart("Card", "77", 5000), new PaymentPart("Cash", null, 2080)])
        });
        await db.SaveChangesAsync();

        var s = await CashCounterSummary.ComputeAsync(db, 25, day, day.AddDays(1));

        var receipt = Assert.Single(s.Receipts);
        Assert.Equal("Card + Cash", receipt.Method);
        Assert.Equal(7080, receipt.CollectedWithBill);
        Assert.Equal(0, receipt.Due);
        Assert.Equal(0, s.DueCollected);
        Assert.Equal(2080, s.Cash);
        Assert.Equal(5000, s.NonCashByMethod["Card"]);
    }

    private static decimal Debit(HpmDbContext db, int account) => db.AccountVoucherLines
        .Where(x => x.AccountID == account && x.Voucher!.IsPosted).Sum(x => x.Debit - x.Credit);
}
