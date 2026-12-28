using HPM.Web.Data;
using HPM.Web.Data.Entities;
using HPM.Web.Services;
using Microsoft.EntityFrameworkCore;

namespace HPM.Web.Tests;

public sealed class ClinicalQueueSignalTests
{
    [Fact]
    public async Task SavingAVisitTellsTheDoctorsOpenQueue()
    {
        const int doctorId = 987_651;
        var options = new DbContextOptionsBuilder<HpmDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning)).Options;
        var heard = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Listen(int id) { if (id == doctorId) heard.TrySetResult(id); }
        ClinicalQueueSignal.Changed += Listen;
        try
        {
            await using var db = new HpmDbContext(options);
            db.PatientEncounters.Add(new PatientEncounter { PatientName = "Check-in", DoctorID = doctorId, QueueNo = 1 });
            await db.SaveChangesAsync();

            var winner = await Task.WhenAny(heard.Task, Task.Delay(5000));
            Assert.Same(heard.Task, winner);
        }
        finally
        {
            ClinicalQueueSignal.Changed -= Listen;
        }
    }

    [Fact]
    public async Task OtherSavesStayQuiet()
    {
        const int doctorId = 987_652;
        var options = new DbContextOptionsBuilder<HpmDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning)).Options;
        var heard = false;
        void Listen(int id) { if (id == doctorId) heard = true; }
        ClinicalQueueSignal.Changed += Listen;
        try
        {
            await using var db = new HpmDbContext(options);
            db.Doctors.Add(new DoctorsProfile { ID = doctorId, Name = "Not a visit" });
            await db.SaveChangesAsync();
            await Task.Delay(300);
            Assert.False(heard);
        }
        finally
        {
            ClinicalQueueSignal.Changed -= Listen;
        }
    }
}
