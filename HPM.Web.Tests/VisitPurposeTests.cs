using HPM.Web.Data;
using HPM.Web.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace HPM.Web.Tests;

/// <summary>Why a patient comes (new, follow-up, report): read from the ticket type and carried to the doctor's visit.</summary>
public sealed class VisitPurposeTests
{
    [Theory]
    [InlineData("Follow-up", VisitPurposes.FollowUp)]
    [InlineData("Follow Up Patient", VisitPurposes.FollowUp)]
    [InlineData("Old Patient", VisitPurposes.FollowUp)]
    [InlineData("ফলোআপ", VisitPurposes.FollowUp)]
    [InlineData("Report Showing", VisitPurposes.Report)]
    [InlineData("রিপোর্ট দেখানো", VisitPurposes.Report)]
    [InlineData("New Patient", VisitPurposes.New)]
    [InlineData("General", VisitPurposes.New)]
    [InlineData(null, VisitPurposes.New)]
    public void TicketTypeNamesMapToAPurpose(string? name, string expected) =>
        Assert.Equal(expected, VisitPurposes.FromTicketTypeName(name));

    [Theory]
    [InlineData(null, VisitPurposes.New)]
    [InlineData("followup", VisitPurposes.FollowUp)]
    [InlineData("Report", VisitPurposes.Report)]
    [InlineData("something", VisitPurposes.New)]
    public void OldAndOddValuesCountAsNew(string? stored, string expected) =>
        Assert.Equal(expected, VisitPurposes.Normalize(stored));

    private static HpmDbContext NewDb() => new(new DbContextOptionsBuilder<HpmDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString())
        .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning)).Options);

    [Fact]
    public async Task AFollowUpTicketMarksTheVisit()
    {
        await using var db = NewDb();
        db.TicketTypes.Add(new TicketType { ID = 5, Name = "Follow-up", Amount = 300 });
        var ticket = new OPDTicket { ID = 77, Name = "Navif", RegNo = "P0000000003", DoctorID = 10, DeptID = 1, TicketRate = "5", TransDate = DateTime.Today };
        db.OPDTickets.Add(ticket);
        db.PatientEncounters.Add(new PatientEncounter { PatientName = "Navif", DoctorID = 10, TicketID = 77, QueueNo = 1 });
        await db.SaveChangesAsync();

        var encounter = await ClinicalEncounterWorkflow.AttachTicketAsync(db, ticket, 1);

        Assert.Equal(VisitPurposes.FollowUp, encounter.VisitPurpose);
    }

    [Fact]
    public async Task APlainTicketKeepsWhatTheBookingSaid()
    {
        await using var db = NewDb();
        db.TicketTypes.Add(new TicketType { ID = 1, Name = "New Patient", Amount = 500 });
        db.PatientEncounters.Add(new PatientEncounter
        {
            PatientName = "Navif", PatientID = "P0000000003", DoctorID = 10, QueueNo = 1, AppointmentID = 3003,
            VisitDate = DateTime.Today, Status = EncounterStatuses.Waiting, VisitPurpose = VisitPurposes.Report
        });
        var ticket = new OPDTicket { ID = 78, Name = "Navif", RegNo = "P0000000003", DoctorID = 10, DeptID = 1, TicketRate = "1", TransDate = DateTime.Today };
        db.OPDTickets.Add(ticket);
        await db.SaveChangesAsync();

        var encounter = await ClinicalEncounterWorkflow.AttachTicketAsync(db, ticket, 1);

        Assert.Equal(VisitPurposes.Report, encounter.VisitPurpose);
        Assert.Equal(78, encounter.TicketID);
    }
}
