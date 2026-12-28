using HPM.Web.Data.Entities;
using HPM.Web.Services;
using Microsoft.EntityFrameworkCore;

namespace HPM.Web.Tests;

public sealed class ReportDeliveryTests
{
    [Fact]
    public async Task A_report_moves_from_in_progress_to_not_from_lab_to_counter_to_delivered()
    {
        var f = await LabSpecimenWorkflowTests.SeedAsync(); var s = new ReportDeliveryService(f);
        Assert.All((await s.LoadAsync(5201))!.Reports, r => Assert.Equal(ReportCopyState.InProgress, r.State));

        await PublishAsync(f, 5201, 41);
        var info = (await s.LoadAsync(5201))!;
        Assert.Equal(ReportCopyState.NotFromLab, info.Reports.Single(x => x.ServiceID == 41).State);
        Assert.Equal(ReportCopyState.InProgress, info.Reports.Single(x => x.ServiceID == 42).State);

        var receipt = await s.ReceiveAtCounterAsync(5201, 7);
        Assert.Equal(1, receipt.Received);
        var alt = receipt.Info!.Reports.Single(x => x.ServiceID == 41);
        Assert.Equal(ReportCopyState.AtCounter, alt.State);
        Assert.NotNull(alt.AtCounterAt);
        Assert.Equal(ReportCopyState.InProgress, receipt.Info.Reports.Single(x => x.ServiceID == 42).State);

        var again = await s.ReceiveAtCounterAsync(5201, 8);
        Assert.Equal(0, again.Received);
        Assert.Equal(1, again.AlreadyThere);

        var delivered = await s.DeliverAsync(5201, [41], 9);
        Assert.Equal(ReportCopyState.Delivered, delivered.Reports.Single(x => x.ServiceID == 41).State);
        await using var db = f.CreateDbContext();
        var row = await db.ReportDeliveries.SingleAsync(x => x.MemoID == 5201 && x.ServiceID == 41);
        Assert.Equal(7, row.AtCounterBy);
        Assert.Equal(9, row.DeliveredBy);
        Assert.NotNull(row.DeliveredAt);
    }

    [Fact]
    public async Task Only_reports_at_the_counter_of_a_paid_bill_can_be_delivered()
    {
        var f = await LabSpecimenWorkflowTests.SeedAsync(); var s = new ReportDeliveryService(f);
        await PublishAsync(f, 5201, 41);
        await Assert.ThrowsAsync<InvalidOperationException>(() => s.DeliverAsync(5201, [41], 9));
        await Assert.ThrowsAsync<InvalidOperationException>(() => s.ReceiveAtCounterAsync(5201, 7, serviceId: 42));

        await s.ReceiveAtCounterAsync(5201, 7, serviceId: 41);
        await using (var db = f.CreateDbContext())
        {
            (await db.EmergencyMemoItems.SingleAsync(x => x.ID == 11)).Rate = 500;
            await db.SaveChangesAsync();
        }
        var due = (await s.LoadAsync(5201))!;
        Assert.False(due.Paid);
        Assert.Equal(500, due.Due);
        await Assert.ThrowsAsync<InvalidOperationException>(() => s.DeliverAsync(5201, [41], 9));
        Assert.Equal(ReportCopyState.AtCounter, (await s.LoadAsync(5201))!.Reports.Single(x => x.ServiceID == 41).State);
    }

    [Fact]
    public async Task An_undone_delivery_is_back_at_the_counter()
    {
        var f = await LabSpecimenWorkflowTests.SeedAsync(); var s = new ReportDeliveryService(f);
        await PublishAsync(f, 5201, 41);
        await s.ReceiveAtCounterAsync(5201, 7);
        await s.DeliverAsync(5201, [41], 9);

        var info = await s.UndoDeliveryAsync(5201, 41);

        var alt = info.Reports.Single(x => x.ServiceID == 41);
        Assert.Equal(ReportCopyState.AtCounter, alt.State);
        Assert.Null(alt.DeliveredAt);
        await Assert.ThrowsAsync<InvalidOperationException>(() => s.UndoDeliveryAsync(5201, 41));
    }

    [Fact]
    public async Task Lists_show_copies_not_from_lab_at_the_counter_and_delivered()
    {
        var f = await LabSpecimenWorkflowTests.SeedAsync(); var s = new ReportDeliveryService(f);
        await using (var db = f.CreateDbContext())
        {
            foreach (var memo in await db.EmergencyMemos.ToListAsync()) memo.TransDate = DateTime.Today;
            await db.SaveChangesAsync();
        }
        await PublishAsync(f, 5201, 41);
        await PublishAsync(f, 5278, 41);
        var today = DateTime.Today;

        var notFromLab = await s.ListAsync(ReportDeliveryList.NotFromLab, today, today, null);
        Assert.Equal([5278L, 5201L], notFromLab.Select(x => x.BillID));

        await s.ReceiveAtCounterAsync(5201, 7);
        Assert.Equal([5278L], (await s.ListAsync(ReportDeliveryList.NotFromLab, today, today, null)).Select(x => x.BillID));
        var atCounter = await s.ListAsync(ReportDeliveryList.AtCounter, today, today, "B5201");
        Assert.Equal("ALT", Assert.Single(atCounter).Tests.Single());
        Assert.Empty(await s.ListAsync(ReportDeliveryList.AtCounter, today, today, "B5278"));

        await s.DeliverAsync(5201, [41], 9);
        Assert.Empty(await s.ListAsync(ReportDeliveryList.AtCounter, today, today, null));
        Assert.Equal(5201, Assert.Single(await s.ListAsync(ReportDeliveryList.Delivered, today, today, "Rahim")).BillID);
    }

    [Fact]
    public async Task The_lab_sends_a_report_with_its_name_and_role_and_the_counter_receives_it()
    {
        var f = await LabSpecimenWorkflowTests.SeedAsync(); var s = new ReportDeliveryService(f);
        await using (var db = f.CreateDbContext())
        {
            foreach (var memo in await db.EmergencyMemos.ToListAsync()) memo.TransDate = DateTime.Today;
            db.Users.Add(new HPM.Web.Security.AppUser { Id = 21, UserName = "bio", DisplayName = "Dr. Nasrin" });
            db.Roles.Add(new Microsoft.AspNetCore.Identity.IdentityRole<int> { Id = 5, Name = HPM.Web.Security.RoleNames.Biochemist });
            db.UserRoles.Add(new Microsoft.AspNetCore.Identity.IdentityUserRole<int> { UserId = 21, RoleId = 5 });
            await db.SaveChangesAsync();
        }
        var today = DateTime.Today;
        Assert.Equal(0, (await s.SendFromLabAsync(5201, 21)).Received); // nothing published yet
        await Assert.ThrowsAsync<InvalidOperationException>(() => s.SendFromLabAsync(5201, 21, serviceId: 41));

        await PublishAsync(f, 5201, 41);
        var sent = await s.SendFromLabAsync(5201, 21);
        Assert.Equal(1, sent.Received);
        var alt = sent.Info!.Reports.Single(x => x.ServiceID == 41);
        Assert.Equal(ReportCopyState.Sent, alt.State);
        Assert.Equal("Dr. Nasrin (Biochemist)", alt.SentBy);
        Assert.Equal(1, (await s.SendFromLabAsync(5201, 21)).AlreadyThere); // scanned again: nothing changes
        Assert.Empty(await s.ListAsync(ReportDeliveryList.NotFromLab, today, today, null));
        var waiting = Assert.Single(await s.ListAsync(ReportDeliveryList.Sent, today, today, null));
        Assert.Equal((5201L, "Dr. Nasrin (Biochemist)"), (waiting.BillID, waiting.By));

        var received = await s.ReceiveAtCounterAsync(5201, 7);
        Assert.Equal(1, received.Received);
        alt = received.Info!.Reports.Single(x => x.ServiceID == 41);
        Assert.Equal(ReportCopyState.AtCounter, alt.State);
        Assert.Equal("Dr. Nasrin (Biochemist)", alt.SentBy);
        Assert.Empty(await s.ListAsync(ReportDeliveryList.Sent, today, today, null));
        Assert.Single(await s.ListAsync(ReportDeliveryList.AtCounter, today, today, null));
        Assert.Equal(0, (await s.SendFromLabAsync(5201, 21)).Received); // already at the counter
    }

    private static async Task PublishAsync(LabSpecimenWorkflowTests.Factory f, long memo, int service)
    {
        await using var db = f.CreateDbContext();
        db.LabTestResults.Add(new LabTestResult { MemoID = memo, ServiceID = service, ParameterName = "Result", ResultValue = "1", IsVerified = true });
        await db.SaveChangesAsync();
    }
}
