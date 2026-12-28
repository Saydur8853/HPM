using HPM.Web.Services;
using Xunit;

namespace HPM.Web.Tests;

// Short test names on tube labels.
public sealed class LabTestShortNameTests
{
    [Theory]
    [InlineData("CBC (Complete Blood Count) with ESR", "CBC with ESR")]
    [InlineData("Complete Blood Count", "CBC")]
    [InlineData("Fasting Blood Sugar (FBS)", "FBS")]
    [InlineData("ESR (Erythrocyte Sedimentation Rate)", "ESR")]
    [InlineData("ALT (SGPT)", "ALT")]
    [InlineData("Anti-Mullerian Hormone (AMH)", "AMH")]
    [InlineData("Serum Creatinine", "S.Creat")]
    [InlineData("24 hrs. Urinary Sodium (Na)", "24 h U.Na")]
    [InlineData("Urine R/M/E (Routine & Microscopic)", "U.R/M/E")]
    [InlineData("Urine R/E (Routine Examination)", "U.R/E")]
    [InlineData("BILIRUBIN (DIRECT)", "Bil (DIRECT)")]
    [InlineData("Abscess Fluid for GeneXpert (MTB)", "Abscess Fl.GeneXpert (MTB)")]
    [InlineData("Cardiac Troponin I (ES)", "Cardiac Troponin I (ES)")]
    [InlineData("Lipid Profile (F)", "Lipid (F)")]
    [InlineData("TSH", "TSH")]
    public void Auto_short_form_keeps_what_tells_tests_apart(string name, string expected) =>
        Assert.Equal(expected, LabTestShortName.Auto(name));

    [Fact]
    public void The_tests_own_label_name_wins() =>
        Assert.Equal("Creat", LabTestShortName.For(" Creat ", "Serum Creatinine"));
}
