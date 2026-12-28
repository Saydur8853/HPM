using HPM.Web.Data.Entities;
using HPM.Web.Services;
using Microsoft.EntityFrameworkCore;

namespace HPM.Web.Tests;

// Eye button in result entry: a result kept in the database but left out of this patient's report.
public sealed class HiddenResultTests
{
    private static readonly LabTestParameter Hb = new() { ID = 1, ServiceID = 9, ParameterName = "Haemoglobin", Unit = "g/dL" };
    private static readonly LabTestParameter Esr = new() { ID = 2, ServiceID = 9, ParameterName = "ESR", Unit = "mm" };

    private static LabTestResult Row(LabTestParameter p, string value, bool hidden = false) => new()
    {
        ServiceID = 9, ParameterID = p.ID, ParameterName = p.ParameterName, Unit = p.Unit, ResultValue = value,
        Status = hidden ? LabReportRules.HiddenStatus : "Active"
    };

    [Fact]
    public void Hidden_result_is_not_required_for_publishing()
    {
        Assert.Null(LabReportRules.CheckComplete([Hb, Esr], [Row(Hb, "13"), Row(Esr, "25", hidden: true)]));
        Assert.Null(LabReportRules.CheckComplete([Hb, Esr], [Row(Hb, "13"), Row(Esr, "", hidden: true)]));
        Assert.Contains("ESR", LabReportRules.CheckComplete([Hb, Esr], [Row(Hb, "13"), Row(Esr, "")]));
    }

    [Fact]
    public void Every_result_hidden_cannot_be_published()
    {
        Assert.Contains("hidden", LabReportRules.CheckComplete([Hb, Esr], [Row(Hb, "13", hidden: true), Row(Esr, "25", hidden: true)]));
    }

    [Fact]
    public async Task Final_report_validation_accepts_a_bill_with_a_hidden_result_and_keeps_its_value()
    {
        var f = await LabSpecimenWorkflowTests.SeedAsync();
        await using (var db = f.CreateDbContext())
        {
            db.LabTestParameters.Add(new LabTestParameter { ID = 3, ServiceID = 41, ParameterName = "AST", Unit = "U/L" });
            db.LabTestResults.AddRange(
                new LabTestResult { MemoID = 5201, ServiceID = 41, ParameterID = 1, ParameterName = "ALT", Unit = "U/L", ResultValue = "20", IsVerified = true },
                new LabTestResult { MemoID = 5201, ServiceID = 41, ParameterID = 3, ParameterName = "AST", Unit = "U/L", ResultValue = "31", IsVerified = true, Status = LabReportRules.HiddenStatus });
            await db.SaveChangesAsync();
        }

        await using (var db = f.CreateDbContext())
            await LabReportReleaseService.ValidateAsync(db, 5201, [41], true);

        await using var check = f.CreateDbContext();
        var ast = await check.LabTestResults.SingleAsync(x => x.ParameterName == "AST");
        Assert.Equal("31", ast.ResultValue);
        Assert.True(LabReportRules.IsHidden(ast));
    }
}
