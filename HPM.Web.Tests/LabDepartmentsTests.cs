using HPM.Web.Data;
using HPM.Web.Data.Entities;

namespace HPM.Web.Tests;

public sealed class LabDepartmentsTests
{
    [Fact]
    public void Empty_selection_means_every_department()
    {
        Assert.Null(LabDepartments.Parse(null));
        Assert.Null(LabDepartments.Parse(" | "));
        Assert.Null(LabDepartments.Format([]));
    }

    [Fact]
    public void Selection_round_trips_case_insensitively()
    {
        var stored = LabDepartments.Format(["Hematology", " biochemistry ", "HEMATOLOGY"]);
        Assert.Equal("biochemistry|Hematology", stored);
        var parsed = LabDepartments.Parse(stored)!;
        Assert.Contains("Biochemistry", parsed);
        Assert.Contains("hematology", parsed);
        Assert.DoesNotContain("Serology", parsed);
    }

    [Fact]
    public void Department_comes_from_report_setting_then_category()
    {
        var categories = new Dictionary<int, ServiceCategory> { [7] = new() { ID = 7, Name = "Biochemistry" } };
        var settings = new Dictionary<int, string> { [1] = "Hematology" };
        Assert.Equal("Hematology", LabDepartments.Of(new Service { ID = 1, CategoryID = 7 }, categories, settings));
        Assert.Equal("Biochemistry", LabDepartments.Of(new Service { ID = 2, CategoryID = 7 }, categories, settings));
        Assert.Equal(LabDepartments.Unassigned, LabDepartments.Of(new Service { ID = 3 }, categories, settings));
    }
}
