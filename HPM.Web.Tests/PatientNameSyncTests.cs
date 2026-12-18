using HPM.Web.Data;
using HPM.Web.Data.Entities;
using HPM.Web.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;

namespace HPM.Web.Tests;

// A name corrected on the patient's profile reaches the name copies on that patient's bills.
public sealed class PatientNameSyncTests
{
    [Fact]
    public async Task Corrected_name_reaches_the_patients_bills_and_orders_only()
    {
        await using var db = new HpmDbContext(new DbContextOptionsBuilder<HpmDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options);
        db.EmergencyMemos.AddRange(
            new CashMemoDInvestigation { ID = 15, PatientID = "P0000000002", PatientName = "MR.DIDARUL IUSLAM" },
            new CashMemoDInvestigation { ID = 16, PatientID = "P0000000003", PatientName = "Someone Else" });
        db.DiagnosticOrders.Add(new DiagnosticOrder { PatientID = "P0000000002", PatientName = "MR.DIDARUL IUSLAM" });
        await db.SaveChangesAsync();

        var changed = await PatientNameSync.ApplyAsync(db, "P0000000002", " MR.DIDARUL ISLAM ");
        await db.SaveChangesAsync();

        Assert.Equal(2, changed);
        Assert.Equal("MR.DIDARUL ISLAM", (await db.EmergencyMemos.SingleAsync(x => x.ID == 15)).PatientName);
        Assert.Equal("MR.DIDARUL ISLAM", (await db.DiagnosticOrders.SingleAsync()).PatientName);
        Assert.Equal("Someone Else", (await db.EmergencyMemos.SingleAsync(x => x.ID == 16)).PatientName);
        Assert.Equal(0, await PatientNameSync.ApplyAsync(db, "P0000000002", "MR.DIDARUL ISLAM"));
    }
}
