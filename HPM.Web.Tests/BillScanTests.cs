using HPM.Web.Data.Entities;
using HPM.Web.Services;
using Microsoft.EntityFrameworkCore;

namespace HPM.Web.Tests;

public sealed class BillScanTests
{
    private static readonly BillScanRoles Admin = new(Admin: true, Lab: true, Billing: true, CanPrint: true);
    private static readonly BillScanRoles LabTech = new(Admin: false, Lab: true, Billing: false, CanPrint: true);
    private static readonly BillScanRoles Cashier = new(Admin: false, Lab: false, Billing: true, CanPrint: true);
    private static readonly BillScanRoles Doctor = new(Admin: false, Lab: false, Billing: false, CanPrint: true);
    private static readonly BillScanRoles Nurse = new(Admin: false, Lab: false, Billing: false, CanPrint: false);

    private static BillScanInfo Bill(decimal due = 0, bool ipd = false, string[]? ready = null, string[]? pending = null) =>
        new(5201, "Test Rahim", due, ipd,
            (ready ?? []).Select((n, i) => new BillScanTest(100 + i, n)).ToList(),
            (pending ?? []).Select((n, i) => new BillScanTest(200 + i, n)).ToList());

    [Fact]
    public void Paid_bill_with_every_report_published_prints_for_anyone_who_may_print()
    {
        var bill = Bill(ready: ["CBC"]);
        Assert.All(new[] { Admin, LabTech, Cashier, Doctor }, r => Assert.Equal(BillScanStep.Print, BillScanRules.Decide(bill, r)));
        Assert.Equal(BillScanStep.ShowStatus, BillScanRules.Decide(bill, Nurse));
    }

    [Fact]
    public void Paid_bill_with_some_reports_published_asks_to_print_only_those()
    {
        var bill = Bill(ready: ["CBC"], pending: ["Lipid Profile"]);
        Assert.Equal(BillScanStep.AskPrintReady, BillScanRules.Decide(bill, Cashier));
        Assert.Equal(BillScanStep.AskPrintReady, BillScanRules.Decide(bill, LabTech));
        Assert.Equal(BillScanStep.ShowStatus, BillScanRules.Decide(bill, Nurse));
    }

    [Fact]
    public void Paid_bill_with_nothing_published_opens_result_entry_for_lab_staff_and_says_not_published_to_others()
    {
        var bill = Bill(pending: ["CBC"]);
        Assert.Equal(BillScanStep.OpenResults, BillScanRules.Decide(bill, LabTech));
        Assert.Equal(BillScanStep.OpenResults, BillScanRules.Decide(bill, Admin));
        Assert.Equal(BillScanStep.NotPublished, BillScanRules.Decide(bill, Cashier));
        Assert.Equal(BillScanStep.NotPublished, BillScanRules.Decide(bill, Nurse));
    }

    [Fact]
    public void Bill_with_money_due_opens_billing_for_admin_and_counter_staff_and_result_entry_for_lab_staff()
    {
        var bill = Bill(due: 500, ready: ["CBC"]);
        Assert.Equal(BillScanStep.OpenBilling, BillScanRules.Decide(bill, Admin));
        Assert.Equal(BillScanStep.OpenBilling, BillScanRules.Decide(bill, Cashier));
        Assert.Equal(BillScanStep.OpenResults, BillScanRules.Decide(bill, LabTech));
        Assert.Equal(BillScanStep.ShowDue, BillScanRules.Decide(bill, Doctor));
    }

    [Fact]
    public void Ipd_bill_is_settled_at_discharge_so_its_due_does_not_block_the_report()
    {
        Assert.Equal(BillScanStep.Print, BillScanRules.Decide(Bill(due: 500, ipd: true, ready: ["CBC"]), Cashier));
    }

    [Fact]
    public void Unknown_bill_and_bill_without_lab_tests()
    {
        Assert.Equal(BillScanStep.NotFound, BillScanRules.Decide(null, Admin));
        Assert.Equal(BillScanStep.OpenBilling, BillScanRules.Decide(Bill(), Cashier));
        Assert.Equal(BillScanStep.NoLabReport, BillScanRules.Decide(Bill(), LabTech));
    }

    [Fact]
    public async Task Load_reports_due_and_which_tests_are_published()
    {
        var f = await LabSpecimenWorkflowTests.SeedAsync();
        await using (var db = f.CreateDbContext())
        {
            var bill = await db.EmergencyMemos.Include(x => x.Items).SingleAsync(x => x.ID == 5201);
            foreach (var item in bill.Items) item.Rate = 300;
            bill.Discount = 100; bill.Paid = 400;
            db.LabTestResults.AddRange(
                new LabTestResult { MemoID = 5201, ServiceID = 41, ParameterName = "ALT", ResultValue = "20", IsVerified = true },
                new LabTestResult { MemoID = 5201, ServiceID = 42, ParameterName = "Creatinine", ResultValue = "1.0", IsVerified = false });
            await db.SaveChangesAsync();
        }

        var info = await new BillScanService(f).LoadAsync(5201);

        Assert.NotNull(info);
        Assert.Equal(100m, info.Due); // 600 - 100 discount - 400 paid
        Assert.False(info.Paid);
        Assert.Equal(["ALT"], info.Ready.Select(x => x.Name));
        Assert.Equal(["Creatinine"], info.Pending.Select(x => x.Name));
        Assert.Null(await new BillScanService(f).LoadAsync(99999));
    }

    [Fact]
    public async Task Load_leaves_out_returned_tests()
    {
        var f = await LabSpecimenWorkflowTests.SeedAsync();
        await using (var db = f.CreateDbContext())
        {
            var ret = new DiagnosticCashMemoReturn { MemoID = 5201, Reason = "Test returned", Status = "Posted" };
            db.Add(ret);
            await db.SaveChangesAsync();
            db.DiagnosticCashMemoReturnItems.Add(new DiagnosticCashMemoReturnItem { ReturnID = ret.ID, CashMemoItemID = 12, ServiceID = 42, Quantity = 1 });
            await db.SaveChangesAsync();
        }

        var info = await new BillScanService(f).LoadAsync(5201);

        Assert.Equal(["ALT"], info!.Pending.Select(x => x.Name));
        Assert.True(info.Paid);
    }
    [Fact]
    public void A_scan_for_sample_collection_opens_the_bills_tubes_whatever_its_state()
    {
        var collector = new BillScanRoles(Admin: false, Lab: false, Billing: false, CanPrint: false, Collect: true);
        Assert.Equal(BillScanStep.CreateTubes, BillScanRules.Decide(Bill(pending: ["CBC"]), collector));
        Assert.Equal(BillScanStep.CreateTubes, BillScanRules.Decide(Bill(due: 300, pending: ["CBC"]), collector));
        Assert.Equal(BillScanStep.CreateTubes, BillScanRules.Decide(Bill(ready: ["CBC"]), collector));
        Assert.Equal(BillScanStep.CreateTubes, BillScanRules.Decide(Bill(due: 300, pending: ["CBC"]), Admin with { Collect = true }));
        Assert.Equal(BillScanStep.NoLabReport, BillScanRules.Decide(Bill(), collector));
        Assert.Equal(BillScanStep.NotFound, BillScanRules.Decide(null, collector));
    }

    [Fact]
    public void Lab_staff_scans_work_as_before_away_from_sample_collection()
    {
        Assert.Equal(BillScanStep.OpenResults, BillScanRules.Decide(Bill(pending: ["CBC"]), LabTech));
        Assert.Equal(BillScanStep.OpenBilling, BillScanRules.Decide(Bill(due: 300, pending: ["CBC"]), Admin));
    }
}
