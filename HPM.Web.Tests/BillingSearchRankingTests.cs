using HPM.Web.Services;

namespace HPM.Web.Tests;

public sealed class BillingSearchRankingTests
{
    private static readonly (string Name, string Code, string Id)[] Catalog =
    [
        ("1 hour postprandial Plasma glucose", "PAT-1551", "1551"),
        ("Bicarbonate (HCO3)", "PAT-1612", "1612"),
        ("Carbamazepine", "PAT-1249", "1249"),
        ("CBC", "PAT-1660", "1660"),
        ("CBC, ESR", "PAT-1170", "1170"),
        ("RBC Count", "PAT-1300", "1300"),
        ("RBS", "PAT-1301", "1301"),
        ("Serum Creatinine", "PAT-1400", "1400"),
    ];

    private static List<string> Search(string query) => Catalog
        .Select(x => (x.Name, Rank: BillingSearchRanking.Rank(x.Name, x.Code, x.Id, query)))
        .Where(x => x.Rank != BillingSearchRanking.NoMatch)
        .OrderBy(x => x.Rank).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
        .Select(x => x.Name).ToList();

    [Fact]
    public void Names_that_start_with_the_text_come_before_names_that_only_contain_it() =>
        Assert.Equal(["RBC Count", "RBS", "Bicarbonate (HCO3)", "Carbamazepine"], Search("rb"));

    [Fact]
    public void Single_letter_lists_starting_names_then_word_starts_then_the_rest()
    {
        var results = Search("c");
        Assert.Equal(["Carbamazepine", "CBC", "CBC, ESR", "RBC Count", "Serum Creatinine"], results.Take(5));
        Assert.Contains("1 hour postprandial Plasma glucose", results.Skip(5));
    }

    [Fact]
    public void Exact_name_is_first() => Assert.Equal("CBC", Search("cbc")[0]);

    [Theory]
    [InlineData("1612")]
    [InlineData("PAT-1612")]
    [InlineData("pat-1612")]
    public void Code_or_its_number_finds_the_test_first(string query) => Assert.Equal("Bicarbonate (HCO3)", Search(query)[0]);

    [Fact]
    public void Several_words_match_in_any_order()
    {
        Assert.Equal(["CBC, ESR"], Search("esr cbc"));
        Assert.Equal(["1 hour postprandial Plasma glucose"], Search("plasma glu"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("xyz")]
    public void Blank_or_unknown_text_matches_nothing(string query) => Assert.Empty(Search(query));
}
