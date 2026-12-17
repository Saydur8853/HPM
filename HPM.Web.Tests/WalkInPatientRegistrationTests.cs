using HPM.Web.Data;
using HPM.Web.Data.Entities;
using HPM.Web.Services;
using Microsoft.EntityFrameworkCore;

namespace HPM.Web.Tests;

public sealed class WalkInPatientRegistrationTests
{
    private static HpmDbContext Database() => new(new DbContextOptionsBuilder<HpmDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString())
        .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning)).Options);

    [Fact]
    public async Task Walk_in_gets_the_next_running_patient_id_and_bill_and_registration_save_together()
    {
        await using var db = Database();
        // An old date-format patient, and a deleted patient who still holds running number 1.
        db.Registrations.Add(new() { PatientID = "P2612170003", Name = "Earlier patient", Sex = "Female" });
        db.Registrations.Add(new() { PatientID = PatientIdGenerator.Format(1), Name = "Deleted patient", Sex = "Female", IsDeleted = true });
        await db.SaveChangesAsync();
        var bill = new CashMemoDInvestigation { PatientName = " Walk-in Patient ", Contact = "01700000000", Sex = "Male", Age = "30 Y", ModuleID = 2 };
        await WalkInPatientRegistration.EnsureAsync(db, bill, 7);
        Assert.Equal("P0000000002", bill.PatientID); // number 1 is never given out again
        Assert.Equal(1, await db.Registrations.CountAsync()); // No independent save inside the helper; deleted rows are hidden.
        await WalkInPatientRegistration.EnsureAsync(db, bill, 7); // Same unsaved bill must not allocate again.
        db.EmergencyMemos.Add(bill);
        await db.SaveChangesAsync();
        Assert.Equal(2, await db.Registrations.CountAsync());
        var patient = await db.Registrations.SingleAsync(x => x.PatientID == bill.PatientID);
        Assert.Equal("Walk-in Patient", patient.Name);
        Assert.Equal(bill.Contact, patient.Contact);
        Assert.Equal("Male", patient.Sex);
        Assert.Null(patient.DateOfBirth); // Age alone is not an exact date of birth.
        Assert.Equal(7, patient.EnteredBy);
        var staleEditor = new CashMemoDInvestigation { ID = bill.ID, PatientName = bill.PatientName };
        await WalkInPatientRegistration.EnsureAsync(db, staleEditor, 7);
        Assert.Equal(bill.PatientID, staleEditor.PatientID);
        Assert.Equal(2, await db.Registrations.CountAsync());
    }

    [Fact]
    public async Task Explicit_patient_is_preserved_and_shared_phone_does_not_merge_two_people()
    {
        await using var db = Database();
        db.Registrations.Add(new() { PatientID = "KNOWN", Name = "Same name", Contact = "01700000000", Sex = "Male" });
        await db.SaveChangesAsync();
        var linked = new CashMemoDInvestigation { PatientID = "KNOWN", PatientName = "Same name" };
        await WalkInPatientRegistration.EnsureAsync(db, linked, 7);
        Assert.Equal("KNOWN", linked.PatientID);
        var walkIn = new CashMemoDInvestigation { PatientName = "Same name", Contact = "01700000000" };
        await WalkInPatientRegistration.EnsureAsync(db, walkIn, 7);
        Assert.NotEqual("KNOWN", walkIn.PatientID);
        Assert.Equal("Unknown", db.Registrations.Local.Single(x => x.PatientID == walkIn.PatientID).Sex);
        await Assert.ThrowsAsync<InvalidOperationException>(() => WalkInPatientRegistration.EnsureAsync(db,
            new() { PatientID = "WRONG", PatientName = "Example" }, 7));
        await Assert.ThrowsAsync<InvalidOperationException>(() => WalkInPatientRegistration.EnsureAsync(db,
            new() { PatientType = "2", PatientName = "Example" }, 7));
    }

    [Fact]
    public async Task Old_walk_in_bill_can_create_a_real_printable_tube_without_separate_registration()
    {
        var factory = await LabSpecimenWorkflowTests.SeedAsync();
        await using (var db = factory.CreateDbContext())
        {
            var bill = await db.EmergencyMemos.SingleAsync(x => x.ID == 5201);
            bill.PatientID = null;
            await db.SaveChangesAsync();
        }
        var service = new LabSpecimenService(factory);
        var tubeId = await service.CreateAsync(5201, "Configured container", [new(11, 1)], 7);
        await using var check = factory.CreateDbContext();
        var savedBill = await check.EmergencyMemos.SingleAsync(x => x.ID == 5201);
        var tube = await check.LabSpecimens.SingleAsync(x => x.ID == tubeId);
        Assert.False(string.IsNullOrWhiteSpace(savedBill.PatientID));
        Assert.Equal(savedBill.PatientID, tube.PatientID);
        Assert.Equal(LabTubeCode.DayPrefix(DateTime.Now) + "0001", tube.Barcode);
        Assert.True(await check.Registrations.AnyAsync(x => x.PatientID == tube.PatientID));
        Assert.Equal(2, await check.Registrations.CountAsync());
        await service.TransitionAsync(tube.ID, "Label print requested", 7);
        Assert.True(await check.LabSpecimenEvents.AnyAsync(x => x.SpecimenID == tube.ID && x.Action == "Label print requested"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreateAsync(5201, "Configured container", [new(11, 1)], 7));
        Assert.Equal(2, await check.Registrations.CountAsync());
    }
}
