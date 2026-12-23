using HPM.Web.Data;
using HPM.Web.Data.Entities;
using HPM.Web.Services;

namespace HPM.Web.Tests;

public sealed class PatientReportHistoryTests
{
    [Fact]
    public async Task A_patients_reports_come_newest_first_with_each_tests_published_state()
    {
        var f = await LabSpecimenWorkflowTests.SeedAsync();
        await using (var db = f.CreateDbContext())
        {
            db.LabTestResults.AddRange(
                new LabTestResult { MemoID = 5201, ServiceID = 41, ParameterName = "ALT", ResultValue = "20", IsVerified = true, ReportedAt = new DateTime(2026, 12, 1, 10, 0, 0) },
                new LabTestResult { MemoID = 5201, ServiceID = 42, ParameterName = "Creatinine", ResultValue = "1.0", IsVerified = false },
                new LabTestResult { MemoID = 5278, ServiceID = 41, ParameterName = "ALT", ResultValue = "30", IsVerified = true, ReportedAt = new DateTime(2026, 12, 20, 9, 0, 0) });
            await db.SaveChangesAsync();
        }

        var timeline = await new PatientReportHistoryService(f).TimelineAsync("P000125");

        Assert.Equal([5278L, 5201L], timeline.Select(x => x.BillID));
        Assert.All(timeline, x => Assert.Equal(DiagnosticTestRouting.Pathology, x.Kind));
        var older = timeline[1];
        Assert.Equal(["ALT", "Creatinine"], older.Tests.Select(x => x.Name));
        Assert.True(older.Tests.Single(x => x.ServiceID == 41).Published);
        Assert.False(older.Tests.Single(x => x.ServiceID == 42).Published);
        Assert.True(older.AnyPublished);
        Assert.False(older.AllPublished);
        Assert.Empty(await new PatientReportHistoryService(f).TimelineAsync("P999999"));
    }
}
