using HPM.Web.Services;
using Xunit;

namespace HPM.Web.Tests;

public class LabAutoTubePlanTests
{
    private static readonly Dictionary<int, int?> Material = new() { [1] = 10, [2] = 20, [3] = 20, [4] = 30, [5] = null };
    private static readonly Dictionary<int, string> Names = new() { [10] = "Tube Purple (EDTA)", [20] = "Tube Red (Serum)", [30] = "Urine Pot" };

    private static LabAutoTubePlan.Plan Plan(params LabAutoTubePlan.Order[] orders) =>
        LabAutoTubePlan.Build(orders, id => Material.GetValueOrDefault(id), id => Names.GetValueOrDefault(id));

    [Theory]
    [InlineData("Tube Purple (EDTA)", "Whole Blood")]
    [InlineData("Tube Red (Serum)", "Serum")]
    [InlineData("Tube Gray (Fluoride)", "Plasma")]
    [InlineData("Tube Blue (Citrate)", "Plasma")]
    [InlineData("Tube X (Gel)", "Gel")]
    [InlineData("Urine Pot", "Urine")]
    [InlineData("Stool Container", "Stool")]
    [InlineData("Tube", "Tube")]
    public void Specimen_type_comes_from_the_material_name(string material, string expected) =>
        Assert.Equal(expected, LabAutoTubePlan.SpecimenTypeOf(material));

    [Fact]
    public void One_tube_per_material_and_tests_without_one_stay_manual()
    {
        var plan = Plan(new(100, 1, 1, "CBC"), new(101, 2, 1, "Lipid"), new(102, 3, 1, "TSH"),
            new(103, 4, 1, "Urine R/M/E"), new(104, 5, 1, "BT, CT"));

        Assert.Equal(["Whole Blood", "Serum", "Urine"], plan.Tubes.Select(x => x.SpecimenType));
        Assert.Equal(["Lipid", "TSH"], plan.Tubes[1].Orders.Select(x => x.Name));
        Assert.Equal("BT, CT", Assert.Single(plan.Manual).Name);
    }

    [Fact]
    public void A_test_ordered_twice_gets_a_tube_per_sample()
    {
        var plan = Plan(new(100, 2, 1, "Glucose"), new(100, 2, 2, "Glucose"), new(101, 3, 1, "TSH"));

        Assert.Equal(2, plan.Tubes.Count);
        Assert.Equal([100L, 101L], plan.Tubes[0].Orders.Select(x => x.ItemID));
        Assert.Equal(2, plan.Tubes[1].Occurrence);
    }

    [Fact]
    public void The_specimen_set_on_the_tube_wins_over_its_name()
    {
        var plan = LabAutoTubePlan.Build([new(100, 1, 1, "CBC"), new(101, 2, 1, "Lipid")],
            id => Material.GetValueOrDefault(id), id => Names.GetValueOrDefault(id), id => id == 10 ? "EDTA Plasma" : null);
        Assert.Equal(["EDTA Plasma", "Serum"], plan.Tubes.Select(x => x.SpecimenType));
    }

    [Fact]
    public void A_missing_material_service_leaves_the_test_manual()
    {
        var plan = LabAutoTubePlan.Build([new(100, 1, 1, "CBC")], _ => 99, _ => null);
        Assert.Empty(plan.Tubes);
        Assert.Single(plan.Manual);
    }

    [Fact]
    public void Each_sample_of_a_timed_test_gets_its_own_tube()
    {
        // OGTT's three samples go in Gray tubes (40); a Fasting glucose on the same bill uses Red (20) as its own material.
        var plan = LabAutoTubePlan.Build(
            [new(100, 2, 1, "Glucose"), new(200, 9, 1, "OGTT · Fasting", 1, 40), new(200, 9, 1, "OGTT · 1 hr", 2, 40), new(200, 9, 1, "OGTT · 2 hrs", 3, 40)],
            id => Material.GetValueOrDefault(id), id => id == 40 ? "Tube Gray (Fluoride)" : Names.GetValueOrDefault(id));

        Assert.Equal(4, plan.Tubes.Count);
        Assert.Equal(["Glucose", "OGTT · Fasting", "OGTT · 1 hr", "OGTT · 2 hrs"], plan.Tubes.Select(x => Assert.Single(x.Orders).Name));
        Assert.Equal([1, 1, 2, 3], plan.Tubes.Select(x => x.Orders[0].SampleNo));
        Assert.All(plan.Tubes.Skip(1), x => Assert.Equal("Plasma", x.SpecimenType));
    }
    [Fact]
    public void A_test_with_its_own_material_gets_a_tube_of_its_own()
    {
        var material = new Dictionary<int, int?>(Material) { [6] = 30 };
        var plan = LabAutoTubePlan.Build([new(100, 4, 1, "Urine R/M/E"), new(101, 6, 1, "Urine for C/S")],
            id => material.GetValueOrDefault(id), id => Names.GetValueOrDefault(id), ownMaterial: id => id == 6);
        Assert.Equal(2, plan.Tubes.Count);
        Assert.All(plan.Tubes, x => { Assert.Single(x.Orders); Assert.Equal("Urine", x.SpecimenType); });
    }
    [Fact]
    public void A_tube_group_takes_a_tube_of_the_same_material_apart()
    {
        // 2 and 3 are Tube Red tests; 6 and 7 are Tube Red hormone tests.
        var material = new Dictionary<int, int?>(Material) { [6] = 20, [7] = 20 };
        var groups = new Dictionary<int, string?> { [6] = "Hormone", [7] = " hormone " };
        var plan = LabAutoTubePlan.Build(
            [new(100, 2, 1, "Creatinine"), new(101, 6, 1, "TSH"), new(102, 3, 1, "LFT"), new(103, 7, 1, "FT4"), new(104, 1, 1, "CBC")],
            id => material.GetValueOrDefault(id), id => Names.GetValueOrDefault(id), tubeGroupOf: id => groups.GetValueOrDefault(id));
        Assert.Equal(3, plan.Tubes.Count);
        Assert.Equal(["Creatinine", "LFT"], plan.Tubes[0].Orders.Select(x => x.Name));
        Assert.Equal(["TSH", "FT4"], plan.Tubes[1].Orders.Select(x => x.Name));
        Assert.All(plan.Tubes.Take(2), x => Assert.Equal("Tube Red (Serum)", x.MaterialName));
    }
}
