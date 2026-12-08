using HPM.Web.Services;

namespace HPM.Web.Tests;

public sealed class LabValueConversionTests
{
    [Theory]
    [InlineData("4.12", 1000, "#,##0", "4,120")]          // WBC 10^3/uL → /Cmm
    [InlineData("0.28", 1000, "#,##0", "280")]            // Eosinophils 10^3/uL → /Cmm
    [InlineData("352", 1000, "#,##,##0", "3,52,000")]     // Platelets, lakh grouping
    [InlineData("161", 1000, "#,##,##0", "1,61,000")]
    [InlineData("37.5", 0.01, "0.00", "0.38")]            // HCT % → l/l
    [InlineData("11.45", 1, "0.0", "11.5")]               // rounds half away from zero
    [InlineData("3.4", 1, "00", "03")]                    // differential count, two digits
    [InlineData("63.0", 1, "0", "63")]
    [InlineData("5.520925", 1, "0.00", "5.52")]
    public void Converts_analyzer_values(string raw, double factor, string format, string expected)
    {
        Assert.True(LabValueConversion.TryConvert(raw, (decimal)factor, format, out var value));
        Assert.Equal(expected, value);
    }

    [Fact]
    public void Unconfigured_values_pass_through_and_text_cannot_be_converted()
    {
        Assert.True(LabValueConversion.TryConvert("Positive", 1, null, out var same)); Assert.Equal("Positive", same);
        Assert.False(LabValueConversion.TryConvert("Positive", 1000, "#,##0", out _));
        Assert.False(LabValueConversion.IsConfigured(1, "", null));
        Assert.True(LabValueConversion.IsConfigured(1000, null, null));
    }

    [Fact]
    public void Headings_are_skipped_and_optional_parameters_may_be_empty()
    {
        var parameters = new[]
        {
            new HPM.Web.Data.Entities.LabTestParameter { ID = 1, ParameterName = "Red Blood Cells", IsHeading = true },
            new HPM.Web.Data.Entities.LabTestParameter { ID = 2, ParameterName = "Haemoglobin (HGB)", Unit = "g/dl" },
            new HPM.Web.Data.Entities.LabTestParameter { ID = 3, ParameterName = "ESR", Unit = "mm", IsOptional = true },
        };
        var results = new[] { new HPM.Web.Data.Entities.LabTestResult { ParameterID = 2, ParameterName = "Haemoglobin (HGB)", ResultValue = "11.4", Unit = "g/dl" } };
        Assert.Null(LabReportRules.CheckComplete(parameters, results));
        Assert.Contains("unit", LabReportRules.CheckComplete(parameters, [new() { ParameterID = 2, ParameterName = "x", ResultValue = "11.4", Unit = "g/dL" }]));
        Assert.Null(LabReportRules.CheckComplete(parameters, [new() { ParameterID = 2, ParameterName = "x", ResultValue = "11.4", Unit = "g/dL" }], checkUnits: false));
    }
}
