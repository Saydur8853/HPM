using HPM.Web.Data;
using HPM.Web.Data.Entities;
using HPM.Web.Services;

namespace HPM.Web.Tests;

public sealed class DiagnosticAutoNeedleTests
{
    private const int Cbc = 10, Urine = 11, Esr = 12, NeedleId = 99;
    private static readonly HashSet<int> BloodTests = [Cbc, Esr];

    private static DiagnosticAutoNeedle NewNeedle() => new()
    {
        Needle = new Service { ID = NeedleId, Name = "Needle", SaleRate = 20m, DiagnosticType = DiagnosticTestRouting.Material, IsAutoNeedle = true }
    };

    private static CashMemoSubDInvestigation Row(int testId, int? packageId = null) =>
        new() { TestID = testId, Rate = 100m, Quantity = 1, PackageId = packageId };

    private static bool Sync(DiagnosticAutoNeedle needle, List<CashMemoSubDInvestigation> items, bool isNewBill = true, bool isOpd = true) =>
        needle.Sync(items, isNewBill, isOpd, BloodTests.Contains);

    [Fact]
    public void One_needle_is_added_for_any_number_of_blood_tests()
    {
        var needle = NewNeedle();
        var items = new List<CashMemoSubDInvestigation> { Row(Cbc) };

        Assert.True(Sync(needle, items));
        items.Add(Row(Esr));
        Assert.True(Sync(needle, items));
        Assert.False(Sync(needle, items));

        var row = Assert.Single(items, x => x.TestID == NeedleId);
        Assert.Same(row, items[^1]);
        Assert.Equal([1, 2, 3], items.Select(x => x.SLNo));
        Assert.Equal(20m, row.Rate);
        Assert.Equal(1, row.Quantity);
        Assert.True(needle.IsAutoRow(row));
    }

    [Fact]
    public void Tests_without_blood_add_no_needle()
    {
        var needle = NewNeedle();
        var items = new List<CashMemoSubDInvestigation> { Row(Urine) };
        Assert.False(Sync(needle, items));
        Assert.DoesNotContain(items, x => x.TestID == NeedleId);
    }

    [Fact]
    public void Needle_goes_when_the_last_blood_test_goes()
    {
        var needle = NewNeedle();
        var items = new List<CashMemoSubDInvestigation> { Row(Urine), Row(Cbc) };
        Sync(needle, items);
        items.RemoveAll(x => x.TestID == Cbc);

        Assert.True(Sync(needle, items));
        var only = Assert.Single(items);
        Assert.Equal(Urine, only.TestID);
        Assert.Equal(1, only.SLNo);
    }

    [Fact]
    public void A_needle_removed_by_hand_does_not_come_back()
    {
        var needle = NewNeedle();
        var items = new List<CashMemoSubDInvestigation> { Row(Cbc) };
        Sync(needle, items);
        var auto = items.Single(x => x.TestID == NeedleId);
        needle.NoteRemoved(auto);
        items.Remove(auto);

        items.Add(Row(Esr));
        Assert.False(Sync(needle, items));
        Assert.DoesNotContain(items, x => x.TestID == NeedleId);

        needle.Reset();
        Assert.True(Sync(needle, items));
    }

    [Fact]
    public void Saved_ipd_and_package_bills_are_left_alone()
    {
        var needle = NewNeedle();
        var saved = new List<CashMemoSubDInvestigation> { Row(Cbc) };
        Assert.False(Sync(needle, saved, isNewBill: false));
        Assert.DoesNotContain(saved, x => x.TestID == NeedleId);

        var ipd = new List<CashMemoSubDInvestigation> { Row(Cbc) };
        Assert.False(Sync(needle, ipd, isOpd: false));
        Assert.DoesNotContain(ipd, x => x.TestID == NeedleId);

        var package = new List<CashMemoSubDInvestigation> { Row(Cbc, packageId: 5) };
        Assert.False(Sync(needle, package));
        Assert.DoesNotContain(package, x => x.TestID == NeedleId);
    }

    [Fact]
    public void Switching_to_ipd_removes_the_auto_needle_but_not_one_added_by_hand()
    {
        var needle = NewNeedle();
        var items = new List<CashMemoSubDInvestigation> { Row(Cbc) };
        Sync(needle, items);
        Assert.True(Sync(needle, items, isOpd: false));
        Assert.DoesNotContain(items, x => x.TestID == NeedleId);

        var byHand = new List<CashMemoSubDInvestigation> { Row(NeedleId), Row(Cbc) };
        var other = NewNeedle();
        Assert.False(Sync(other, byHand));
        Assert.False(Sync(other, byHand, isOpd: false));
        Assert.Single(byHand, x => x.TestID == NeedleId);
    }

    [Fact]
    public void A_package_with_its_own_needle_replaces_the_auto_one()
    {
        var needle = NewNeedle();
        var items = new List<CashMemoSubDInvestigation> { Row(Cbc) };
        Sync(needle, items);

        needle.YieldTo(items, [Esr, NeedleId]);
        items.Add(Row(Esr, packageId: 7));
        items.Add(Row(NeedleId, packageId: 7));

        Assert.False(Sync(needle, items));
        Assert.Single(items, x => x.TestID == NeedleId);
        Assert.False(needle.IsAutoRow(items.Single(x => x.TestID == NeedleId)));
    }

    private const int Lipid = 13, Creatinine = 14, TubeRed = 90, TubeBlue = 91, UrinePot = 92;

    private static DiagnosticAutoNeedle WithMaterials()
    {
        var needle = NewNeedle();
        needle.Materials = new[] { (TubeRed, "Tube Red"), (TubeBlue, "Tube Blue"), (UrinePot, "Urine Pot") }
            .ToDictionary(x => x.Item1, x => new Service { ID = x.Item1, Name = x.Item2, SaleRate = 20m, DiagnosticType = DiagnosticTestRouting.Material });
        return needle;
    }

    private static readonly Dictionary<int, int?> MaterialOf = new()
    {
        [Cbc] = TubeBlue, [Esr] = TubeBlue, [Lipid] = TubeRed, [Creatinine] = TubeRed, [Urine] = UrinePot
    };

    private static bool SyncAll(DiagnosticAutoNeedle needle, List<CashMemoSubDInvestigation> items, bool isOpd = true) =>
        needle.Sync(items, isNewBill: true, isOpd, BloodTests.Contains, MaterialOf.GetValueOrDefault);

    [Fact]
    public void Each_material_is_added_once_after_the_tests_with_the_needle_first()
    {
        var needle = WithMaterials();
        var items = new List<CashMemoSubDInvestigation> { Row(Cbc), Row(Lipid), Row(Esr), Row(Creatinine), Row(Urine) };

        Assert.True(SyncAll(needle, items));
        Assert.False(SyncAll(needle, items));

        Assert.Equal([Cbc, Lipid, Esr, Creatinine, Urine, NeedleId, TubeBlue, TubeRed, UrinePot], items.Select(x => x.TestID));
        Assert.Equal(Enumerable.Range(1, 9), items.Select(x => x.SLNo));
        Assert.All(items.Skip(5), x => { Assert.True(needle.IsAutoRow(x)); Assert.Equal(1, x.Quantity); Assert.Equal(20m, x.Rate); });
    }

    [Fact]
    public void A_material_goes_with_its_last_test_and_new_tests_stay_above_the_materials()
    {
        var needle = WithMaterials();
        var items = new List<CashMemoSubDInvestigation> { Row(Lipid), Row(Creatinine) };
        SyncAll(needle, items);
        items.RemoveAll(x => x.TestID == Lipid);
        Assert.False(SyncAll(needle, items));
        Assert.Contains(items, x => x.TestID == TubeRed);

        items.Add(Row(Urine));
        Assert.True(SyncAll(needle, items));
        Assert.Equal([Creatinine, Urine, TubeRed, UrinePot], items.Select(x => x.TestID));

        items.RemoveAll(x => x.TestID == Creatinine);
        Assert.True(SyncAll(needle, items));
        Assert.Equal([Urine, UrinePot], items.Select(x => x.TestID));
    }

    [Fact]
    public void A_material_removed_by_hand_or_on_the_bill_already_is_left_alone()
    {
        var needle = WithMaterials();
        var items = new List<CashMemoSubDInvestigation> { Row(TubeRed), Row(Lipid), Row(Urine) };
        Assert.True(SyncAll(needle, items));
        Assert.Single(items, x => x.TestID == TubeRed);
        Assert.False(needle.IsAutoRow(items[0]));

        var pot = items.Single(x => x.TestID == UrinePot);
        needle.NoteRemoved(pot);
        items.Remove(pot);
        Assert.False(SyncAll(needle, items));
        Assert.DoesNotContain(items, x => x.TestID == UrinePot);
    }

    [Fact]
    public void Ipd_bills_and_package_tests_add_no_material()
    {
        var needle = WithMaterials();
        var ipd = new List<CashMemoSubDInvestigation> { Row(Lipid) };
        Assert.False(SyncAll(needle, ipd, isOpd: false));
        var package = new List<CashMemoSubDInvestigation> { Row(Lipid, packageId: 3) };
        Assert.False(SyncAll(needle, package));
        Assert.Single(package);
    }

    [Fact]
    public void No_needle_chosen_in_setup_means_nothing_is_added()
    {
        var needle = new DiagnosticAutoNeedle();
        var items = new List<CashMemoSubDInvestigation> { Row(Cbc) };
        Assert.False(Sync(needle, items));
        Assert.Single(items);
    }

    private const int Ogtt = 15, Homa = 16, TubeGray = 93;
    private static readonly HashSet<int> BloodWithSugar = [Cbc, Esr, Ogtt, Homa];

    private static readonly Dictionary<int, IReadOnlyList<LabTestSample>> Samples = new()
    {
        [Ogtt] = [Sample(Ogtt, "Fasting", TubeGray), Sample(Ogtt, "1 hr after 75 g glucose", TubeGray), Sample(Ogtt, "2 hrs after 75 g glucose", TubeGray)],
        // HOMA-IR: insulin and glucose from the same fasting draw, in two tubes.
        [Homa] = [Sample(Homa, "Fasting Insulin", TubeRed), Sample(Homa, "Fasting Glucose", TubeGray, newDraw: false)]
    };

    private static LabTestSample Sample(int serviceId, string label, int tube, bool newDraw = true) =>
        new() { ServiceID = serviceId, Label = label, MaterialID = tube, NewDraw = newDraw };

    private static DiagnosticAutoNeedle WithGray()
    {
        var needle = WithMaterials();
        needle.Materials[TubeGray] = new Service { ID = TubeGray, Name = "Tube Gray", SaleRate = 20m, DiagnosticType = DiagnosticTestRouting.Material };
        return needle;
    }

    private static bool SyncSamples(DiagnosticAutoNeedle needle, List<CashMemoSubDInvestigation> items) =>
        needle.Sync(items, isNewBill: true, isOpd: true, BloodWithSugar.Contains, MaterialOf.GetValueOrDefault,
            id => Samples.GetValueOrDefault(id) ?? []);

    private static int Qty(List<CashMemoSubDInvestigation> items, int id) => items.Where(x => x.TestID == id).Sum(x => x.Quantity);

    [Fact]
    public void A_test_in_three_timed_samples_brings_three_needles_and_three_tubes()
    {
        var needle = WithGray();
        var items = new List<CashMemoSubDInvestigation> { Row(Ogtt) };

        Assert.True(SyncSamples(needle, items));
        Assert.False(SyncSamples(needle, items));

        Assert.Equal([Ogtt, NeedleId, TubeGray], items.Select(x => x.TestID));
        Assert.Equal(3, Qty(items, NeedleId));
        Assert.Equal(3, Qty(items, TubeGray));
    }

    [Fact]
    public void Other_blood_tests_share_the_first_draw_of_a_timed_test()
    {
        var needle = WithGray();
        var items = new List<CashMemoSubDInvestigation> { Row(Cbc), Row(Ogtt) };

        SyncSamples(needle, items);

        Assert.Equal([Cbc, Ogtt, NeedleId, TubeBlue, TubeGray], items.Select(x => x.TestID));
        Assert.Equal(3, Qty(items, NeedleId));
        Assert.Equal(1, Qty(items, TubeBlue));
        Assert.Equal(3, Qty(items, TubeGray));
    }

    [Fact]
    public void Two_tubes_from_one_draw_take_one_needle()
    {
        var needle = WithGray();
        var items = new List<CashMemoSubDInvestigation> { Row(Homa) };

        SyncSamples(needle, items);

        Assert.Equal(1, Qty(items, NeedleId));
        Assert.Equal(1, Qty(items, TubeRed));
        Assert.Equal(1, Qty(items, TubeGray));
    }

    [Fact]
    public void Quantities_follow_the_timed_test_and_go_with_it()
    {
        var needle = WithGray();
        var items = new List<CashMemoSubDInvestigation> { Row(Cbc), Row(Ogtt) };
        SyncSamples(needle, items);

        items[1].Quantity = 2;
        Assert.True(SyncSamples(needle, items));
        Assert.Equal(5, Qty(items, NeedleId));
        Assert.Equal(6, Qty(items, TubeGray));

        items.RemoveAll(x => x.TestID == Ogtt);
        Assert.True(SyncSamples(needle, items));
        Assert.Equal([Cbc, NeedleId, TubeBlue], items.Select(x => x.TestID));
        Assert.Equal(1, Qty(items, NeedleId));
    }
    [Fact]
    public void A_test_with_its_own_material_gets_a_pot_of_its_own()
    {
        const int UrineCs = 15;
        var needle = WithMaterials();
        var materialOf = new Dictionary<int, int?>(MaterialOf) { [UrineCs] = UrinePot };
        var items = new List<CashMemoSubDInvestigation> { Row(Urine), Row(UrineCs) };

        Assert.True(needle.Sync(items, true, true, BloodTests.Contains, materialOf.GetValueOrDefault, ownMaterial: id => id == UrineCs));
        Assert.Equal(2, Assert.Single(items, x => x.TestID == UrinePot).Quantity);

        items.RemoveAll(x => x.TestID == Urine);
        Assert.True(needle.Sync(items, true, true, BloodTests.Contains, materialOf.GetValueOrDefault, ownMaterial: id => id == UrineCs));
        Assert.Equal(1, Assert.Single(items, x => x.TestID == UrinePot).Quantity);

        var shared = new List<CashMemoSubDInvestigation> { Row(Urine), Row(UrineCs) };
        WithMaterials().Sync(shared, true, true, BloodTests.Contains, materialOf.GetValueOrDefault);
        Assert.Equal(1, Assert.Single(shared, x => x.TestID == UrinePot).Quantity);
    }
    [Fact]
    public void A_tube_group_adds_one_more_tube_of_the_same_material()
    {
        const int Tsh = 17, Ft4 = 18;
        var needle = WithMaterials();
        var materialOf = new Dictionary<int, int?>(MaterialOf) { [Tsh] = TubeRed, [Ft4] = TubeRed };
        var groups = new Dictionary<int, string?> { [Tsh] = "Hormone", [Ft4] = "HORMONE" };
        var items = new List<CashMemoSubDInvestigation> { Row(Lipid), Row(Creatinine), Row(Tsh), Row(Ft4) };

        Assert.True(needle.Sync(items, true, true, BloodTests.Contains, materialOf.GetValueOrDefault, tubeGroupOf: groups.GetValueOrDefault));
        Assert.Equal(2, Assert.Single(items, x => x.TestID == TubeRed).Quantity);

        items.RemoveAll(x => x.TestID is Lipid or Creatinine);
        Assert.True(needle.Sync(items, true, true, BloodTests.Contains, materialOf.GetValueOrDefault, tubeGroupOf: groups.GetValueOrDefault));
        Assert.Equal(1, Assert.Single(items, x => x.TestID == TubeRed).Quantity);
    }
}
