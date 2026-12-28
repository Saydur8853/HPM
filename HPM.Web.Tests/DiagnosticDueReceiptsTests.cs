using HPM.Web.Data;
using HPM.Web.Data.Entities;
using HPM.Web.Services;
using Microsoft.EntityFrameworkCore;

namespace HPM.Web.Tests;

public sealed class DiagnosticDueReceiptsTests
{
    private const int Cash = 1;

    private static AccountVoucher Receipt(string reference, int enteredBy, string narration, decimal amount, string status = "Approved") => new()
    {
        VoucherNo = Guid.NewGuid().ToString("N")[..20],
        VoucherType = "Receipt",
        VoucherDate = new DateTime(2026, 12, 16),
        Reference = reference,
        Narration = narration,
        IsPosted = true,
        Status = status,
        EnteredBy = enteredBy,
        Lines =
        [
            new AccountVoucherLine { AccountID = Cash, Debit = amount },
            new AccountVoucherLine { AccountID = AccountingPosting.PatientReceivable, Credit = amount }
        ]
    };

    [Fact]
    public async Task Each_due_collection_keeps_who_took_it_when_and_how()
    {
        await using var db = new HpmDbContext(new DbContextOptionsBuilder<HpmDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning)).Options);
        db.AccountVouchers.AddRange(
            Receipt("DIAG-DUE:12:20261217103000", 7, "Due collected on diagnostic memo #12 (Rahim) via bKash (Ref: TX9)", 500m),
            Receipt("DIAG-DUE:12:20261216180500", 3, "Due collected on diagnostic memo #12 (Rahim) via Cash", 1000m),
            Receipt("DIAG-DUE:12:20261218090000", 3, "Due collected on diagnostic memo #12 (Rahim) via Cash", 200m, status: "Cancelled"),
            Receipt("DIAG-DUE:123:20261216180500", 3, "Due collected on diagnostic memo #123 (Karim) via Cash", 50m),
            Receipt("DIAGNOSTIC:12", 3, "Diagnostic bill", 2230m));
        await db.SaveChangesAsync();

        var receipts = await DiagnosticDueReceipts.LoadAsync(db, 12);

        Assert.Equal(
            [
                new DiagnosticDueReceipt(new DateTime(2026, 12, 16, 18, 5, 0), 3, "Cash", 1000m),
                new DiagnosticDueReceipt(new DateTime(2026, 12, 17, 10, 30, 0), 7, "bKash (TX9)", 500m)
            ],
            receipts);
    }

    [Fact]
    public void Payment_method_comes_from_the_end_of_the_narration()
    {
        Assert.Equal("Cash", DiagnosticDueReceipts.Mode("Due collected on diagnostic memo #5 (Mr. Via Khan via Rahim) via Cash"));
        Assert.Equal("Card (4411)", DiagnosticDueReceipts.Mode("Due collected on diagnostic memo #5 (Rahim) via Card (Ref: 4411)"));
        Assert.Equal("—", DiagnosticDueReceipts.Mode(null));
    }
}
