using HPM.Web.Data;

namespace HPM.Web.Tests;

public sealed class CurrencyWordsHelperTests
{
    [Theory]
    [InlineData("1645", "One Thousand Six Hundred Forty Five Taka Only")]
    [InlineData("0", "Zero Taka Only")]
    [InlineData("150000", "One Lakh Fifty Thousand Taka Only")]
    [InlineData("20.50", "Twenty Taka and Fifty Paisa Only")]
    [InlineData("0.25", "Twenty Five Paisa Only")]
    public void Taka_comes_after_the_amount(string amount, string expected) =>
        Assert.Equal(expected, CurrencyWordsHelper.ToTakaWords(decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture)));
}
