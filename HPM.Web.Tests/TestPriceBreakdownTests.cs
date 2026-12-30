using HPM.Web.Data;

namespace HPM.Web.Tests;

// A combined test's price explained on the bill: "CBC, ESR" 600 = (CBC 400 + ESR 200).
public sealed class TestPriceBreakdownTests
{
    [Fact]
    public void Parts_round_trip_and_print_as_a_sum()
    {
        var json = TestPriceBreakdown.Format([new PricePart(" CBC ", 400), new PricePart("ESR", 200)]);
        Assert.Equal([new PricePart("CBC", 400), new PricePart("ESR", 200)], TestPriceBreakdown.Parse(json));
        Assert.Equal("CBC 400 + ESR 200", TestPriceBreakdown.ForLine(json, 600));
        Assert.Equal("(400 + 200)", TestPriceBreakdown.RateText(json, 600));
        Assert.Null(TestPriceBreakdown.RateText(json, 650));
        Assert.Equal("A 1,250.50 + B 49.50", TestPriceBreakdown.Text([new PricePart("A", 1250.5m), new PricePart("B", 49.5m)]));
    }

    [Fact]
    public void Shown_only_when_the_parts_add_up_to_the_rate_on_the_bill()
    {
        var json = TestPriceBreakdown.Format([new PricePart("CBC", 400), new PricePart("ESR", 200)]);
        Assert.Null(TestPriceBreakdown.ForLine(json, 650)); // rate changed at the counter or since
        Assert.Null(TestPriceBreakdown.ForLine(null, 600));
        Assert.Null(TestPriceBreakdown.ForLine("not json", 600));
    }

    [Fact]
    public void One_part_or_blank_parts_store_nothing()
    {
        Assert.Null(TestPriceBreakdown.Format([new PricePart("CBC", 600)]));
        Assert.Null(TestPriceBreakdown.Format([new PricePart("CBC", 600), new PricePart(" ", 0)]));
        Assert.Empty(TestPriceBreakdown.Parse(null));
    }
}
