using HPM.Web.Data;
using HPM.Web.Data.Entities;
using HPM.Web.Services;
using Microsoft.EntityFrameworkCore;

namespace HPM.Web.Tests;

// Suggestions while a doctor writes C/C, Dx, Ix and Advice: own lines first, then other doctors', then the common or test list.
public sealed class ClinicalSuggestionsTests
{
    [Fact]
    public async Task Own_lines_come_first_most_used_on_top_then_other_doctors_then_the_common_list()
    {
        await using var db = new HpmDbContext(new DbContextOptionsBuilder<HpmDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning)).Options);
        db.Prescriptions.AddRange(
            new Prescription { ReferredBy = 3, Complain = "Fever for 2 days, cough", Diagnosis = "Viral fever", Remark = "Drink plenty of water\nReview after 5 days" },
            new Prescription { ReferredBy = 3, Complain = "fever for 2 days\nHeadache", Investigation = "1. CBC\n2. CRP" },
            new Prescription { ReferredBy = 4, Complain = "Fever with rash", Investigation = "Dengue NS1" });
        await db.SaveChangesAsync();

        var set = await ClinicalSuggestions.LoadAsync(db, 3, ["CBC", "Lipid Profile", "S. Creatinine"]);
        var cc = set.For(RxSuggestField.Complaints);

        var matches = ClinicalSuggestions.Match(cc, "fe", []);
        Assert.Equal("Fever for 2 days", matches[0]);          // this doctor, written twice (any case)
        Assert.Equal("Fever with rash", matches[1]);           // another doctor
        Assert.Contains("Fever with chills", matches);         // common list
        var favourites = set.Favourites(RxSuggestField.Complaints);
        Assert.Equal("Fever for 2 days", favourites[0]);             // the most written first
        Assert.Equal(3, favourites.Count);
        Assert.Contains("Headache", favourites);
        Assert.Contains("cough", favourites);
        Assert.DoesNotContain("Fever with rash", favourites);        // only this doctor's own lines

        // Ix: numbering dropped, the hospital's own test names offered.
        Assert.Contains(set.For(RxSuggestField.Investigations), x => x.Text == "CRP" && x.Source == 0);
        Assert.Contains("Lipid Profile", ClinicalSuggestions.Match(set.For(RxSuggestField.Investigations), "lip", []));
        // Advice keeps whole lines.
        Assert.Equal("Review after 5 days", ClinicalSuggestions.Match(set.For(RxSuggestField.Advice), "review", [])[0]);
    }

    [Fact]
    public void Match_prefers_a_start_then_a_word_start_and_skips_lines_already_written()
    {
        var items = new List<RxSuggestion>
        {
            new("Chest pain", 5, 0), new("Abdominal pain", 9, 0), new("Painful urination", 1, 2), new("Spain flu", 1, 2)
        };
        var m = ClinicalSuggestions.Match(items, "pain", ["Chest pain"]);
        Assert.Equal(["Painful urination", "Abdominal pain", "Spain flu"], m);
        Assert.Empty(ClinicalSuggestions.Match(items, " ", []));
    }

    [Theory]
    [InlineData("• Fever\n- Cough\n3) Headache", new[] { "Fever", "Cough", "Headache" })]
    [InlineData("CBC, RBS;  Urine R/E", new[] { "CBC", "RBS", "Urine R/E" })]
    public void Short_boxes_split_on_lines_and_commas_and_drop_bullets(string text, string[] expected) =>
        Assert.Equal(expected, ClinicalSuggestions.SplitShortLines(text).ToArray());
}
