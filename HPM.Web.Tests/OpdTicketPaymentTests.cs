using HPM.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace HPM.Web.Tests;

// OPD ticket fee paid by Cash, bKash, Nagad or Card: the money goes to its own account and only cash enters the drawer.
public sealed class OpdTicketPaymentTests
{
    private const int Mfs = 50, Revenue = 60, DoctorPayable = 70;

    [Theory]
    [InlineData("Cash", true)]
    [InlineData("bKash", false)]
    [InlineData("Nagad", false)]
    [InlineData("Card", false)]
    public void Methods_map_to_cash_mfs_or_bank(string method, bool cash)
    {
        Assert.Equal(cash, AccountingSetup.IsCashMethod(method));
        Assert.Equal(method switch { "Cash" => AccountCodes.Cash, "Card" => AccountCodes.Bank, _ => AccountCodes.Mfs },
            AccountingSetup.GuessPaymentCode(method));
    }

    [Fact]
    public async Task bKash_fee_goes_to_MFS_and_stays_out_of_the_drawer_and_a_change_to_cash_moves_it()
    {
        await using var db = new HpmDbContext(new DbContextOptionsBuilder<HpmDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning)).Options);
        var day = new DateTime(2026, 12, 27, 10, 0, 0);
        Task Post(int account, decimal drawer) => OperationalAccounting.SyncRevenueAsync(db, "OPD-TICKET:9", 9, 500m, day, 1,
            "OPD consultation ticket #9", account, AccountingPosting.ModuleFlags.OpdTicket, Revenue, 350m, DoctorPayable, drawerAmount: drawer);

        // Paid by bKash: Dr MFS 500, Cr OPD income 150 and the doctor's 350; nothing in the cash drawer.
        await Post(Mfs, 0); await db.SaveChangesAsync();
        Assert.Equal(500m, Debit(db, Mfs));
        Assert.Equal(0m, Debit(db, AccountingPosting.Cash));
        Assert.Equal(0m, Drawer(db));

        // Corrected to cash: the bKash voucher is reversed, cash is debited and the drawer gets 500.
        await Post(AccountingPosting.Cash, 500m); await db.SaveChangesAsync();
        Assert.Equal(0m, Debit(db, Mfs));
        Assert.Equal(500m, Debit(db, AccountingPosting.Cash));
        Assert.Equal(500m, Drawer(db));

        // And back to bKash: the cash comes out of the drawer again.
        await Post(Mfs, 0); await db.SaveChangesAsync();
        Assert.Equal(500m, Debit(db, Mfs));
        Assert.Equal(0m, Debit(db, AccountingPosting.Cash));
        Assert.Equal(0m, Drawer(db));
        Assert.Equal(350m, db.AccountVoucherLines.Where(x => x.AccountID == DoctorPayable && x.Voucher!.IsPosted)
            .Sum(x => x.Credit - x.Debit));
    }

    // Net debit on an account over the vouchers still in force (the original and its reversal both stay in the ledger).
    private static decimal Debit(HpmDbContext db, int account) => db.AccountVoucherLines
        .Where(x => x.AccountID == account && x.Voucher!.IsPosted).Sum(x => x.Debit - x.Credit);

    private static decimal Drawer(HpmDbContext db) => db.CentralCashCollections
        .Where(x => x.ModuleFlag == AccountingPosting.ModuleFlags.OpdTicket && x.ReferenceID == 9).Sum(x => x.Amount);
}
