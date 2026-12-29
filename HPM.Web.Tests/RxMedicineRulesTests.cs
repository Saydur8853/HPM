using HPM.Web.Services;

namespace HPM.Web.Tests;

public sealed class RxMedicineRulesTests
{
    [Theory]
    [InlineData("1 + 0 + 1", 2)]
    [InlineData("১+০+১", 2)]
    [InlineData("½ + 0 + ½", 1)]
    [InlineData("1/2 + 0 + 1/2", 1)]
    [InlineData("১/২+০+১/২", 1)]
    [InlineData("1½ + 0 + 1½", 3)]
    [InlineData("1 1/2 + 0 + 0", 1.5)]
    [InlineData("3/4 + 0 + 0", 0.75)]
    [InlineData("¾ + 0 + ¼", 1)]
    [InlineData("1 + 1 + 1 + 1", 4)]
    [InlineData("2-0-2", 4)]
    [InlineData("As needed (PRN)", 0)]
    [InlineData("1 time daily", 1)]
    [InlineData("", 1)]
    public void PatternsCountDosesADay(string pattern, decimal expected) =>
        Assert.Equal(expected, RxMedicineRules.DailyUnits(pattern));

    [Theory]
    [InlineData("1 + 0 + 1", 7, false, 14)]
    [InlineData("1 + 0 + 1", 7, true, 1)]
    [InlineData("0 + 0 + 1", RxMedicineRules.ContinueDays, false, 30)]
    [InlineData("As needed (PRN)", null, false, 10)]
    [InlineData("১+১+১", 5, false, 15)]
    public void QuantityFollowsTheForm(string pattern, int? days, bool pack, int expected) =>
        Assert.Equal(expected, RxMedicineRules.AutoQuantity(pattern, days, pack));

    [Theory]
    [InlineData("Syrup", "Tusca", true)]
    [InlineData("Suspension", null, true)]
    [InlineData("Eye Drop", null, true)]
    [InlineData("Tablet", "Napa", false)]
    [InlineData("Capsule", null, false)]
    [InlineData(null, "Syp. Ace", true)]
    [InlineData(null, null, false)]
    public void PackFormsAreRecognised(string? type, string? name, bool expected) =>
        Assert.Equal(expected, RxMedicineRules.IsPackForm(type, name));

    [Theory]
    [InlineData("1 ", "1 + ")]
    [InlineData("1 + 0 ", "1 + 0 + ")]
    [InlineData("1 0 1", "1 + 0 + 1")]
    [InlineData("1+0+1", "1 + 0 + 1")]
    [InlineData("1-0-1", "1 + 0 + 1")]
    [InlineData("0.5", "½")]
    [InlineData("0.5 0 0.5", "½ + 0 + ½")]
    [InlineData("1.5 ", "1½ + ")]
    [InlineData("1/2 ", "½ + ")]
    [InlineData("০.৫ ০ ১", "½ + ০ + ১")]
    [InlineData("1.", "1.")]
    [InlineData("0.2", "0.2")]
    [InlineData("2 tsf", "2 tsf")]
    [InlineData("As needed (PRN)", "As needed (PRN)")]
    [InlineData("1 + 0 + ", "1 + 0 + ")]
    public void DoseTidiesAsItIsTyped(string typed, string expected) =>
        Assert.Equal(expected, RxMedicineRules.FormatDoseInput(typed));

    [Theory]
    [InlineData(7, "7 Days")]
    [InlineData(RxMedicineRules.ContinueDays, "Continue (চলবে)")]
    [InlineData(null, null)]
    public void DurationReads(int? days, string? expected) =>
        Assert.Equal(expected, RxMedicineRules.DurationText(days));

    [Theory]
    [InlineData("Penicillin", "Moxacil 500", "Amoxicillin", "penicillin")]
    [InlineData("Sulfa drugs", "Cotrim", "Co-trimoxazole", "sulfa")]
    [InlineData("NSAID", "Clofenac", "Diclofenac Sodium", "nsaid")]
    [InlineData("Metronidazole", "Amodis", "Metronidazole", "metronidazole")]
    [InlineData("Penicillin", "Napa", "Paracetamol", null)]
    [InlineData("None known", "Napa", "Paracetamol", null)]
    [InlineData(null, "Napa", "Paracetamol", null)]
    public void AllergyMatchesNameGenericOrClass(string? allergy, string name, string generic, string? expected) =>
        Assert.Equal(expected, RxMedicineRules.AllergyConflict(allergy, name, generic));

    [Fact]
    public void ConsecutiveLinesOfOneMedicineAreItsSteps()
    {
        // Napa, Pred 1+1+1 then 0+0+1, Omep, then Napa again (not next to the first Napa: its own medicine).
        int[] meds = [5, 9, 9, 9, 7, 5];
        var groups = RxMedicineRules.GroupSteps(meds, m => m);
        Assert.Equal(4, groups.Count);
        Assert.Equal([0], groups[0]);
        Assert.Equal([1, 2, 3], groups[1]);
        Assert.Equal([4], groups[2]);
        Assert.Equal([5], groups[3]);
        Assert.False(RxMedicineRules.IsStep(meds, 1, m => m));
        Assert.True(RxMedicineRules.IsStep(meds, 2, m => m));
        Assert.False(RxMedicineRules.IsStep(meds, 5, m => m));
        Assert.Empty(RxMedicineRules.GroupSteps(Array.Empty<int>(), m => m));
    }

    [Theory]
    [InlineData("Tablet", "Amdocal 5mg Tablet", "Tab: Amdocal 5mg")]
    [InlineData("CAPSULE", "Seclo 20mg", "Cap: Seclo 20mg")]
    [InlineData("Injection", "Emistat 8mg/4ml Injection", "Inj: Emistat 8mg/4ml")]
    [InlineData(null, "Napa Suppository 500mg", "Supp: Napa Suppository 500mg")]
    [InlineData(null, "Tab. Napa 500mg", "Tab: Napa 500mg")]
    [InlineData("Syrup", "Napa Syrup", "Syp: Napa")]
    [InlineData("Eye Drops", "Optimox Eye Drops", "Drop: Optimox Eye")]
    [InlineData(null, "Seclo 20mg", "Seclo 20mg")]
    [InlineData("Inhaler", "Azmasol HFA Inhaler", "Inh: Azmasol HFA")]
    public void TitleHasTheFormThenTheName(string? type, string name, string expected) =>
        Assert.Equal(expected, RxMedicineRules.RxTitle(name, type));

    [Fact]
    public void RoutesFitTheForm()
    {
        Assert.Equal(["IV", "IM", "SC"], RxMedicineRules.RoutesFor("Inj").Select(r => r.Code));
        Assert.Equal("Rectal", RxMedicineRules.DefaultRoute("Supp"));
        Assert.Null(RxMedicineRules.DefaultRoute("Inj"));
        Assert.Empty(RxMedicineRules.RoutesFor("Tab"));
        Assert.Null(RxMedicineRules.RoutePrint("Oral"));
        Assert.Null(RxMedicineRules.RoutePrint(null));
        Assert.Equal("শিরায় (IV)", RxMedicineRules.RoutePrint("IV"));
    }

    [Theory]
    [InlineData(null, "1 + 0 + 1", "After meal (ভরা পেটে)", 7, "১ + ০ + ১ — ভরা পেটে — ৭ দিন")]
    [InlineData("IV", "1 + 0 + 1", null, 3, "শিরায় (IV) — ১ + ০ + ১ — ৩ দিন")]
    [InlineData("Rectal", "As needed (PRN)", "If fever over 102°", null, "পায়ুপথে — প্রয়োজনে — If fever over 102°")]
    [InlineData(null, "1 + 0 + 0", "Before meal (খালি পেটে)", 0, "১ + ০ + ০ — খালি পেটে — চলবে")]
    public void SecondLineReadsInBangla(string? route, string pattern, string? instruction, int? days, string expected) =>
        Assert.Equal(expected, RxMedicineRules.LineBn(route, pattern, instruction, days));

    [Fact]
    public void NamedMedicineHasItsOwnKey()
    {
        Assert.Equal(12, RxMedicineRules.LineKey(12, null));
        var key = RxMedicineRules.LineKey(null, "Tab Monas 10mg");
        Assert.True(key < 0);
        Assert.Equal(key, RxMedicineRules.LineKey(null, " tab monas 10MG "));
        Assert.NotEqual(key, RxMedicineRules.LineKey(null, "Tab Napa"));
        Assert.Equal("Tab: Monas 10mg", RxMedicineRules.RxTitle("Tab Monas 10mg", null));
    }
}
