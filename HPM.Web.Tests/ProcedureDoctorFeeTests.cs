using HPM.Web.Data;
using HPM.Web.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;

namespace HPM.Web.Tests;

// Imaging / procedure tests: the referring doctor's commission and the operating doctor's fee, percent or fixed amount.
public sealed class ProcedureDoctorFeeTests
{
    private const int Echo = 19, Usg = 10, EchoTest = 500, UsgTest = 501;
    private const int Referrer = 11, Operator = 12, OtherOperator = 13;
    private const int FeeHead = 9225, PayableHead = 9220;
    private static readonly DateTime Day = new(2026, 12, 20, 10, 0, 0);

    private static HpmDbContext NewDb()
    {
        var db = new HpmDbContext(new DbContextOptionsBuilder<HpmDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options);
        db.AccountHeads.Add(new AccountHead { ID = FeeHead, Code = AccountCodes.DoctorOperatingFee, Name = "Doctor Operating Fee", AccountType = "Expense" });
        db.AccountHeads.Add(new AccountHead { ID = PayableHead, Code = AccountCodes.DoctorPayable, Name = "Doctor Payable", AccountType = "Liability" });
        db.Services.Add(new Service { ID = EchoTest, Name = "Echocardiography", CategoryID = Echo, DiagnosticType = DiagnosticTestRouting.Procedure });
        db.Services.Add(new Service { ID = UsgTest, Name = "USG Whole Abdomen", CategoryID = Usg, DiagnosticType = DiagnosticTestRouting.Imaging });
        db.SaveChanges();
        return db;
    }

    private static ProcedureDoctorFee Fee(int doctor, int category, string role, decimal pct = 0, decimal amount = 0) =>
        new() { DoctorID = doctor, CategoryID = category, Role = role, FeePercent = pct, FeeAmount = amount };

    private static CashMemoDInvestigation Bill(long id, params CashMemoSubDInvestigation[] items) =>
        new() { ID = id, PatientName = "Rahim", TransDate = Day, ModuleID = 2, DoctorID = Referrer, Total = items.Sum(i => i.Rate * i.Quantity), Items = [.. items] };

    private static CashMemoSubDInvestigation Line(long id, int sl, int test, decimal rate, int? op = Operator, int qty = 1) =>
        new() { ID = id, SLNo = sl, TestID = test, Rate = rate, Quantity = qty, OperatingDoctorID = op };

    private static decimal Posted(HpmDbContext db, int account) =>
        // The ledger: every posted voucher, a cancelled one together with its reversal.
        db.AccountVoucherLines.Where(l => l.AccountID == account && l.Voucher!.IsPosted).Sum(l => l.Debit - l.Credit);

    private static async Task CompleteAsync(HpmDbContext db, long memo, int test)
    {
        db.LabSampleCollections.Add(new LabSampleCollection { MemoID = memo, ServiceID = test, Status = "Completed", CompletedAt = Day.AddHours(2), SpecimenType = "Imaging / No Specimen" });
        await db.SaveChangesAsync();
    }

    [Fact]
    public void Doctors_own_rate_beats_the_every_doctor_rate_and_amount_beats_percent()
    {
        List<ProcedureDoctorFee> rows = [Fee(0, Echo, ProcedureFeeRoles.Operating, pct: 30), Fee(Operator, Echo, ProcedureFeeRoles.Operating, amount: 700)];

        Assert.Equal(700, ProcedureDoctorFees.Find(rows, Operator, Echo, ProcedureFeeRoles.Operating)!.FeeAmount);
        Assert.Equal(30, ProcedureDoctorFees.Find(rows, OtherOperator, Echo, ProcedureFeeRoles.Operating)!.FeePercent);
        Assert.Null(ProcedureDoctorFees.Find(rows, Operator, Usg, ProcedureFeeRoles.Operating));
        Assert.Null(ProcedureDoctorFees.Find(rows, Operator, Echo, ProcedureFeeRoles.Referral));

        Assert.Equal(1400, ProcedureDoctorFees.Amount(rows[1], 2500, 2));   // ৳700 per test × 2
        Assert.Equal(750, ProcedureDoctorFees.Amount(rows[0], 2500, 1));    // 30% of ৳2,500
    }

    [Fact]
    public async Task Operating_fee_is_posted_only_once_the_test_is_completed()
    {
        await using var db = NewDb();
        db.ProcedureDoctorFees.Add(Fee(Operator, Echo, ProcedureFeeRoles.Operating, pct: 40));
        db.EmergencyMemos.Add(Bill(1, Line(1, 1, EchoTest, 2000)));
        await db.SaveChangesAsync();

        await ProcedureDoctorFees.SyncOperatingFeesAsync(db, 1, 1);
        await db.SaveChangesAsync();
        Assert.Equal(0, Posted(db, FeeHead));

        await CompleteAsync(db, 1, EchoTest);
        await ProcedureDoctorFees.SyncOperatingFeesAsync(db, 1, 1);
        await db.SaveChangesAsync();
        Assert.Equal(800, Posted(db, FeeHead));
        Assert.Equal(-800, Posted(db, PayableHead));
        var voucher = Assert.Single(db.AccountVouchers, v => v.IsPosted);
        Assert.Equal(ProcedureDoctorFees.OperatingReference(1, EchoTest, Operator), voucher.Reference);
        Assert.Equal(Day.Date, voucher.VoucherDate.Date);   // dated the day it was completed

        // Running it again posts nothing twice.
        await ProcedureDoctorFees.SyncOperatingFeesAsync(db, 1, 1);
        await db.SaveChangesAsync();
        Assert.Equal(800, Posted(db, FeeHead));
    }

    [Fact]
    public async Task Changing_the_operating_doctor_moves_the_fee_and_removing_him_reverses_it()
    {
        await using var db = NewDb();
        db.ProcedureDoctorFees.AddRange(Fee(Operator, Echo, ProcedureFeeRoles.Operating, amount: 500), Fee(0, Echo, ProcedureFeeRoles.Operating, amount: 300));
        db.EmergencyMemos.Add(Bill(2, Line(2, 1, EchoTest, 2000)));
        await db.SaveChangesAsync();
        await CompleteAsync(db, 2, EchoTest);
        await ProcedureDoctorFees.SyncOperatingFeesAsync(db, 2, 1);
        await db.SaveChangesAsync();
        Assert.Equal(500, Posted(db, FeeHead));

        var line = db.EmergencyMemoItems.Single(x => x.ID == 2);
        line.OperatingDoctorID = OtherOperator;   // no own rate: the every-doctor rate (৳300)
        await db.SaveChangesAsync();
        await ProcedureDoctorFees.SyncOperatingFeesAsync(db, 2, 1);
        await db.SaveChangesAsync();
        Assert.Equal(300, Posted(db, FeeHead));

        line.OperatingDoctorID = null;
        await db.SaveChangesAsync();
        await ProcedureDoctorFees.SyncOperatingFeesAsync(db, 2, 1);
        await db.SaveChangesAsync();
        Assert.Equal(0, Posted(db, FeeHead));
    }

    [Fact]
    public async Task A_returned_test_loses_its_operating_fee()
    {
        await using var db = NewDb();
        db.ProcedureDoctorFees.Add(Fee(Operator, Usg, ProcedureFeeRoles.Operating, amount: 200));
        db.EmergencyMemos.Add(Bill(3, Line(3, 1, UsgTest, 1500, qty: 2)));
        await db.SaveChangesAsync();
        await CompleteAsync(db, 3, UsgTest);
        await ProcedureDoctorFees.SyncOperatingFeesAsync(db, 3, 1);
        await db.SaveChangesAsync();
        Assert.Equal(400, Posted(db, FeeHead));

        db.DiagnosticCashMemoReturns.Add(new DiagnosticCashMemoReturn { ID = 1, MemoID = 3, Status = "Posted", EnteredBy = 1, TransDate = Day.AddDays(1) });
        db.DiagnosticCashMemoReturnItems.Add(new DiagnosticCashMemoReturnItem { ReturnID = 1, CashMemoItemID = 3, Quantity = 1 });
        await db.SaveChangesAsync();
        await ProcedureDoctorFees.SyncOperatingFeesAsync(db, 3, 1);
        await db.SaveChangesAsync();
        Assert.Equal(200, Posted(db, FeeHead));   // one of two tests returned
    }

    [Fact]
    public async Task Referral_commission_uses_the_procedure_rate_when_one_is_set()
    {
        await using var db = NewDb();
        db.ProcedureDoctorFees.Add(Fee(Referrer, Echo, ProcedureFeeRoles.Referral, amount: 250));
        await db.SaveChangesAsync();

        // Echo: ৳250 per test × 2. USG: no procedure rate, so the default 20% commission of ৳1,000.
        var commission = await AccountingSetup.DiagnosticCommissionAsync(db, Referrer, [(EchoTest, 2000m, 2m), (UsgTest, 1000m, 1m)]);
        Assert.Equal(500 + 200, commission);
    }

    [Fact]
    public async Task Report_lists_each_test_with_both_doctors_and_sums_per_doctor()
    {
        await using var db = NewDb();
        db.ProcedureDoctorFees.AddRange(
            Fee(Operator, Echo, ProcedureFeeRoles.Operating, pct: 40),
            Fee(Operator, Usg, ProcedureFeeRoles.Operating, amount: 300),
            Fee(Referrer, Echo, ProcedureFeeRoles.Referral, pct: 10));
        db.EmergencyMemos.Add(Bill(4, Line(4, 1, EchoTest, 2000), Line(5, 2, UsgTest, 1500)));
        await db.SaveChangesAsync();
        await CompleteAsync(db, 4, EchoTest);   // USG not done yet

        var lines = await ProcedureDoctorReport.LoadAsync(db, Day.Date, Day.Date.AddDays(1));
        Assert.Equal(2, lines.Count);
        var echo = lines.Single(l => l.ServiceId == EchoTest);
        Assert.Equal((Referrer, 200m, Operator, 800m, true), (echo.ReferralDoctorId!.Value, echo.ReferralCommission, echo.OperatingDoctorId!.Value, echo.OperatingFee, echo.Completed));

        var totals = ProcedureDoctorReport.Totals(lines);
        var op = totals.Single(t => t.DoctorId == Operator);
        Assert.Equal((1, 800m, 1, 300m), (op.Performed, op.OperatingFee, op.PendingTests, op.PendingFee));
        var rf = totals.Single(t => t.DoctorId == Referrer);
        Assert.Equal(2, rf.Referred);
        Assert.Equal(200 + 300, rf.ReferralCommission);   // Echo 10%; USG the default 20%
    }
}
