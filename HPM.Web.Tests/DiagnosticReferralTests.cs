using HPM.Web.Data;
using HPM.Web.Data.Entities;
using HPM.Web.Services;
using Microsoft.EntityFrameworkCore;

namespace HPM.Web.Tests;

public sealed class DiagnosticReferralTests
{
    [Fact]
    public void Outside_doctor_is_used_only_without_a_listed_doctor()
    {
        Assert.Equal("Dr. Rahim (DMCH)", DiagnosticReferral.OutsideDoctor(new CashMemoDInvestigation { ReferredByName = "  Dr. Rahim (DMCH) " }));
        Assert.Null(DiagnosticReferral.OutsideDoctor(new CashMemoDInvestigation { DoctorID = 12, ReferredByName = "Dr. Rahim" }));
        Assert.Equal("Dr. Rahim", DiagnosticReferral.OutsideDoctor(0, "Dr. Rahim"));
        Assert.Null(DiagnosticReferral.OutsideDoctor(new CashMemoDInvestigation { ReferredByName = "  " }));
        Assert.Null(DiagnosticReferral.OutsideDoctor(null));
    }

    [Fact]
    public async Task Saved_outside_doctors_come_back_most_recent_first_once_each()
    {
        await using var db = new HpmDbContext(new DbContextOptionsBuilder<HpmDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning)).Options);
        db.EmergencyMemos.AddRange(
            new CashMemoDInvestigation { ID = 1, ReferredByName = "Dr. Karim (DMCH)" },
            new CashMemoDInvestigation { ID = 2, ReferredByName = "Dr. Rahim" },
            new CashMemoDInvestigation { ID = 3, ReferredByName = "Dr. Listed", DoctorID = 5 }, // listed doctor wins: not an outside name
            new CashMemoDInvestigation { ID = 4, ReferredByName = " dr. karim (dmch) " },
            new CashMemoDInvestigation { ID = 5 });
        await db.SaveChangesAsync();

        var names = await DiagnosticReferral.RecentOutsideDoctorsAsync(db);

        Assert.Equal(["dr. karim (dmch)", "Dr. Rahim"], names);
    }

    [Fact]
    public void Typed_letters_find_saved_names_starting_with_them_first()
    {
        string[] saved = ["Prof. Dr. Karim", "Dr. Karima Begum", "Dr. Rahim"];

        Assert.Equal(["Prof. Dr. Karim", "Dr. Karima Begum"], DiagnosticReferral.Matching(saved, "kar"));
        Assert.Equal(["Dr. Karima Begum", "Dr. Rahim", "Prof. Dr. Karim"], DiagnosticReferral.Matching(saved, "Dr"));
        Assert.Empty(DiagnosticReferral.Matching(saved, "k")); // one letter is too few
        Assert.Equal("Dr. Rahim", DiagnosticReferral.SavedSpelling(saved, "  dr. rahim "));
        Assert.Null(DiagnosticReferral.SavedSpelling(saved, "Dr. New"));
    }
}
