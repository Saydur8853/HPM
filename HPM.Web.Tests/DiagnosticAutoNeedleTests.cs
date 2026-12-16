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

    [Fact]
    public void No_needle_chosen_in_setup_means_nothing_is_added()
    {
        var needle = new DiagnosticAutoNeedle();
        var items = new List<CashMemoSubDInvestigation> { Row(Cbc) };
        Assert.False(Sync(needle, items));
        Assert.Single(items);
    }
}
