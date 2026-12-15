using HPM.Web.Services;
using Xunit;

namespace HPM.Web.Tests;

public class LabReportHighLowTests
{
    [Theory]
    [InlineData("55", "Male: 65 - 175 Female: 50 - 170", "Male", "L")]
    [InlineData("55", "Male: 65 - 175 Female: 50 - 170", "Female", "N")]
    [InlineData("8", "Male: 30 - 400 Female: 13 - 150", "Male", "L")]
    [InlineData("210.0", "Desirable: < 200", "Male", "H")]
    [InlineData("445.0", "Normal: < 150", "Male", "H")]
    [InlineData("75.0", "Optimal: < 100", "Male", "N")]
    [InlineData("36.0", "Men: > 40, Women: > 50", "Male", "L")]
    [InlineData("45", "Men: > 40, Women: > 50", "Female", "L")]
    [InlineData("250", "250 - 450", "Male", "N")]
    [InlineData("451", "250 - 450", "Male", "H")]
    [InlineData("8.0", "Desirable: < 4.5", "Male", "H")]
    [InlineData("12", "Men: 0–10, Women: 0–20", "Male", "H")]
    public void Marks_results_outside_the_reference_value(string value, string range, string sex, string expected) =>
        Assert.Equal(expected, LabReportRules.HighLowMark(value, range, sex));

    [Theory]
    [InlineData("Positive", "Negative", "Male")]
    [InlineData("12", "", "Male")]
    [InlineData("300", "Adult: 150 - 450, Neonate: 100 - 400", "Male")]
    [InlineData("55", "Male: 65 - 175 Female: 50 - 170", "")]
    public void Does_not_guess_when_the_range_is_unclear(string value, string range, string sex) =>
        Assert.Null(LabReportRules.HighLowMark(value, range, sex));
}
