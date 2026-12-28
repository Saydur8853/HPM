using HPM.Web.Data.Entities;
using HPM.Web.Services;
using K = HPM.Web.Services.LabCalculation.Kind;

namespace HPM.Web.Tests;

// Worked-out result rows: lipid profile (Friedewald), LFT, HbA1c (eAG), iron profile and PSA ratio.
public sealed class LabCalculationTests
{
    private static List<LabTestResult> Rows(params (string Name, string Unit, string Value)[] rows) =>
        rows.Select(r => new LabTestResult { ParameterName = r.Name, Unit = r.Unit, ResultValue = r.Value }).ToList();

    private static List<LabTestResult> Lipid(string tc, string tg, string hdl, string unit = "mg/dL") => Rows(
        ("Total Cholesterol", unit, tc), ("Triglycerides", unit, tg), ("HDL Cholesterol", unit, hdl),
        ("LDL Cholesterol", unit, ""), ("VLDL Cholesterol", unit, ""), ("Cholesterol / HDL Ratio", "Ratio", ""));

    private static LabTestResult Row(List<LabTestResult> rows, string name) => rows.Single(r => r.ParameterName == name);
    private static string Value(List<LabTestResult> rows, string name) => Row(rows, name).ResultValue;

    private static List<LabTestResult> Type(List<LabTestResult> rows, string name, string value)
    {
        var row = Row(rows, name);
        row.ResultValue = value;
        return LabCalculation.Recalculate(rows, row);
    }

    [Theory]
    [InlineData("Total Cholesterol", K.TotalCholesterol)]
    [InlineData("S. Cholesterol", K.TotalCholesterol)]
    [InlineData("Triglycerides", K.Triglycerides)]
    [InlineData("TG", K.Triglycerides)]
    [InlineData("HDL Cholesterol", K.Hdl)]
    [InlineData("LDL Cholesterol", K.Ldl)]
    [InlineData("Direct LDL", K.None)]
    [InlineData("VLDL Cholesterol", K.Vldl)]
    [InlineData("Cholesterol / HDL Ratio", K.TcHdlRatio)]
    [InlineData("Total Cholesterol / HDL Ratio", K.TcHdlRatio)]
    [InlineData("LDL/HDL Ratio", K.LdlHdlRatio)]
    [InlineData("Non-HDL Cholesterol", K.None)]
    [InlineData("Serum Bilirubin (Total)", K.TotalBilirubin)]
    [InlineData("Serum Bilirubin (Direct)", K.DirectBilirubin)]
    [InlineData("Serum Bilirubin (Indirect)", K.IndirectBilirubin)]
    [InlineData("Urine for Bilirubin", K.None)]
    [InlineData("Serum Total Protein", K.TotalProtein)]
    [InlineData("Serum Albumin", K.Albumin)]
    [InlineData("Serum Globulin", K.Globulin)]
    [InlineData("A/G Ratio", K.AgRatio)]
    [InlineData("Albumin Globulin Ratio", K.AgRatio)]
    [InlineData("Serum β2-Microglobulin", K.None)]
    [InlineData("Alpha-1 Globulin", K.None)]
    [InlineData("Gamma Globulin", K.None)]
    [InlineData("Anti-Thyroglobulin (Anti-Tg) Antibody", K.None)]
    [InlineData("Serum Immunoglobulin G (IgG)", K.None)]
    [InlineData("Urine Albumin/Creatinine Ratio (ACR)", K.Acr)]
    [InlineData("HbA1c", K.HbA1c)]
    [InlineData("Estimated Average Glucose (eAG)", K.Eag)]
    [InlineData("Serum Iron", K.Iron)]
    [InlineData("Total Iron Binding Capacity (TIBC)", K.Tibc)]
    [InlineData("Unsaturated Iron Binding Capacity (UIBC)", K.Uibc)]
    [InlineData("Transferrin Saturation", K.TransferrinSaturation)]
    [InlineData("Oxygen Saturation (SaO2)", K.None)]
    [InlineData("Serum Ferritin", K.None)]
    [InlineData("Serum Total PSA", K.TotalPsa)]
    [InlineData("PSA", K.TotalPsa)]
    [InlineData("Serum Free PSA", K.FreePsa)]
    [InlineData("Free / Total PSA Ratio", K.PsaRatio)]
    [InlineData("Haemoglobin", K.Haemoglobin)]
    [InlineData("SGPT (ALT)", K.None)]
    public void Recognizes_parameters(string name, K kind) => Assert.Equal(kind, LabCalculation.KindOf(name));

    // ---------- Lipid profile ----------

    [Fact]
    public void Lipid_typing_works_out_ldl_vldl_and_ratio()
    {
        var rows = Lipid("200", "150", "");
        LabCalculation.FillMissing(rows); // VLDL from TG
        var changed = Type(rows, "HDL Cholesterol", "45");

        Assert.Equal("125", Value(rows, "LDL Cholesterol"));
        Assert.Equal("30", Value(rows, "VLDL Cholesterol"));
        Assert.Equal("4.44", Value(rows, "Cholesterol / HDL Ratio"));
        Assert.Equal(2, changed.Count); // VLDL was already worked out from TG
    }

    [Fact]
    public void Lipid_mmol_divides_by_2_2()
    {
        var rows = Lipid("", "1.70", "1.10", "mmol/L");
        LabCalculation.FillMissing(rows);
        Type(rows, "Total Cholesterol", "5.20");

        Assert.Equal("3.33", Value(rows, "LDL Cholesterol")); // 5.20 − 1.10 − 0.7727
        Assert.Equal("0.77", Value(rows, "VLDL Cholesterol"));
        Assert.Equal("Auto: TC − HDL − TG ÷ 2.2", LabCalculation.NoteFor(Row(rows, "LDL Cholesterol"), rows)!.Text);
    }

    [Fact]
    public void Lipid_high_triglycerides_leave_ldl_and_vldl_empty_with_a_warning()
    {
        var rows = Lipid("200", "", "45");
        LabCalculation.FillMissing(rows); // TC/HDL ratio
        Type(rows, "Triglycerides", "150");
        Type(rows, "Triglycerides", "450");

        Assert.Equal("", Value(rows, "LDL Cholesterol"));
        Assert.Equal("", Value(rows, "VLDL Cholesterol"));
        Assert.Equal("4.44", Value(rows, "Cholesterol / HDL Ratio"));
        var note = LabCalculation.NoteFor(Row(rows, "LDL Cholesterol"), rows)!;
        Assert.True(note.IsWarning);
        Assert.StartsWith("TG > 400", note.Text);
    }

    [Fact]
    public void Machine_measured_value_is_never_replaced()
    {
        var rows = Lipid("", "150", "45");
        Row(rows, "LDL Cholesterol").ResultValue = Row(rows, "LDL Cholesterol").MachineValue = "118";
        Type(rows, "Total Cholesterol", "200");

        Assert.Equal("118", Value(rows, "LDL Cholesterol"));
        Assert.Null(LabCalculation.NoteFor(Row(rows, "LDL Cholesterol"), rows));
    }

    [Fact]
    public void Opening_fills_only_empty_rows()
    {
        var rows = Lipid("200", "150", "45");
        Row(rows, "LDL Cholesterol").ResultValue = "120"; // typed by hand earlier
        var changed = LabCalculation.FillMissing(rows);

        Assert.Equal("120", Value(rows, "LDL Cholesterol"));
        Assert.Equal("30", Value(rows, "VLDL Cholesterol"));
        Assert.Equal(2, changed.Count);
    }

    [Fact]
    public void Clearing_an_input_clears_what_was_worked_out()
    {
        var rows = Lipid("", "150", "45");
        LabCalculation.FillMissing(rows);
        Type(rows, "Total Cholesterol", "200");
        Type(rows, "Total Cholesterol", "");

        Assert.Equal("", Value(rows, "LDL Cholesterol"));
        Assert.Equal("30", Value(rows, "VLDL Cholesterol")); // needs only TG
    }

    // ---------- LFT ----------

    private static List<LabTestResult> Lft() => Rows(
        ("Serum Bilirubin (Total)", "mg/dL", ""), ("Serum Bilirubin (Direct)", "mg/dL", ""), ("Serum Bilirubin (Indirect)", "mg/dL", ""),
        ("SGPT (ALT)", "U/L", ""), ("Serum Total Protein", "g/dL", ""), ("Serum Albumin", "g/dL", ""),
        ("Serum Globulin", "g/dL", ""), ("A/G Ratio", "", ""));

    [Fact]
    public void Lft_works_out_indirect_bilirubin_globulin_and_ag_ratio()
    {
        var rows = Lft();
        Type(rows, "Serum Bilirubin (Total)", "1.2");
        Type(rows, "Serum Bilirubin (Direct)", "0.3");
        Type(rows, "Serum Total Protein", "7.2");
        var changed = Type(rows, "Serum Albumin", "4.0");

        Assert.Equal("0.9", Value(rows, "Serum Bilirubin (Indirect)"));
        Assert.Equal("3.2", Value(rows, "Serum Globulin"));
        Assert.Equal("1.25", Value(rows, "A/G Ratio"));      // 4.0 ÷ 3.2, follows the globulin just worked out
        Assert.Equal(2, changed.Count);
        Assert.Equal("", Value(rows, "SGPT (ALT)"));
    }

    [Fact]
    public void Lft_direct_more_than_total_is_a_warning()
    {
        var rows = Lft();
        Type(rows, "Serum Bilirubin (Total)", "0.5");
        Type(rows, "Serum Bilirubin (Direct)", "0.8");

        Assert.Equal("", Value(rows, "Serum Bilirubin (Indirect)"));
        Assert.True(LabCalculation.NoteFor(Row(rows, "Serum Bilirubin (Indirect)"), rows)!.IsWarning);
    }

    [Fact]
    public void A_test_with_only_total_bilirubin_is_left_alone()
    {
        var rows = Rows(("Serum Bilirubin (Total)", "mg/dL", ""));
        Assert.Empty(Type(rows, "Serum Bilirubin (Total)", "1.0"));
    }

    // ---------- HbA1c ----------

    [Theory]
    [InlineData("mmol/L", "7.0", "8.5")]   // 1.59 × 7 − 2.59
    [InlineData("mg/dL", "7.0", "154")]    // 28.7 × 7 − 46.7
    public void HbA1c_works_out_estimated_average_glucose(string eagUnit, string a1c, string eag)
    {
        var rows = Rows(("HbA1c", "%", ""), ("Estimated Average Glucose (eAG)", eagUnit, ""));
        Type(rows, "HbA1c", a1c);
        Assert.Equal(eag, Value(rows, "Estimated Average Glucose (eAG)"));
    }

    [Fact]
    public void HbA1c_in_mmol_per_mol_is_turned_into_percent_first()
    {
        var rows = Rows(("HbA1c", "mmol/mol", ""), ("Estimated Average Glucose (eAG)", "mg/dL", ""));
        Type(rows, "HbA1c", "53"); // ≈ 7.0 %
        Assert.Equal("154", Value(rows, "Estimated Average Glucose (eAG)"));
    }

    // ---------- Iron profile ----------

    private static List<LabTestResult> Iron() => Rows(
        ("Serum Iron", "µg/dL", ""), ("Total Iron Binding Capacity (TIBC)", "µg/dL", ""),
        ("Unsaturated Iron Binding Capacity (UIBC)", "µg/dL", ""), ("Transferrin Saturation", "%", ""), ("Serum Ferritin", "ng/mL", ""));

    [Fact]
    public void Iron_with_tibc_works_out_uibc_and_saturation()
    {
        var rows = Iron();
        Type(rows, "Serum Iron", "100");
        Type(rows, "Total Iron Binding Capacity (TIBC)", "350");

        Assert.Equal("250", Value(rows, "Unsaturated Iron Binding Capacity (UIBC)"));
        Assert.Equal("28.6", Value(rows, "Transferrin Saturation"));

        Type(rows, "Serum Iron", "70"); // TIBC stays, UIBC follows
        Assert.Equal("350", Value(rows, "Total Iron Binding Capacity (TIBC)"));
        Assert.Equal("280", Value(rows, "Unsaturated Iron Binding Capacity (UIBC)"));
        Assert.Equal("20.0", Value(rows, "Transferrin Saturation"));
    }

    [Fact]
    public void Iron_with_uibc_works_out_tibc_and_saturation()
    {
        var rows = Iron();
        Type(rows, "Serum Iron", "100");
        Type(rows, "Unsaturated Iron Binding Capacity (UIBC)", "250");

        Assert.Equal("350", Value(rows, "Total Iron Binding Capacity (TIBC)"));
        Assert.Equal("28.6", Value(rows, "Transferrin Saturation"));
        Assert.Equal("", Value(rows, "Serum Ferritin"));
    }

    [Fact]
    public void Iron_uibc_from_the_machine_moves_tibc()
    {
        var rows = Iron();
        Row(rows, "Unsaturated Iron Binding Capacity (UIBC)").ResultValue = Row(rows, "Unsaturated Iron Binding Capacity (UIBC)").MachineValue = "250";
        Row(rows, "Serum Iron").ResultValue = "100";
        LabCalculation.FillMissing(rows);
        Assert.Equal("350", Value(rows, "Total Iron Binding Capacity (TIBC)"));

        Type(rows, "Serum Iron", "80");
        Assert.Equal("330", Value(rows, "Total Iron Binding Capacity (TIBC)"));
        Assert.Equal("250", Value(rows, "Unsaturated Iron Binding Capacity (UIBC)"));
    }

    // ---------- PSA ----------

    [Fact]
    public void Psa_works_out_free_to_total_percent()
    {
        var rows = Rows(("Serum Total PSA", "ng/mL", ""), ("Serum Free PSA", "ng/mL", ""), ("Free / Total PSA Ratio", "%", ""));
        Type(rows, "Serum Total PSA", "6.0");
        Type(rows, "Serum Free PSA", "1.2");
        Assert.Equal("20.0", Value(rows, "Free / Total PSA Ratio"));

        Type(rows, "Serum Free PSA", "7.0");
        Assert.Equal("", Value(rows, "Free / Total PSA Ratio"));
        Assert.True(LabCalculation.NoteFor(Row(rows, "Free / Total PSA Ratio"), rows)!.IsWarning);
    }

    [Fact]
    public void Other_tests_are_left_alone()
    {
        var rows = Rows(("LDL Cholesterol", "mg/dL", ""), ("HDL Cholesterol", "mg/dL", ""), ("Haemoglobin", "g/dL", ""));
        Assert.Empty(Type(rows, "HDL Cholesterol", "45"));
        Assert.Empty(Type(rows, "Haemoglobin", "13"));
        Assert.Empty(LabCalculation.FillMissing(rows));
    }

    [Theory]
    [InlineData("HOMA-IR", K.HomaIr)]
    [InlineData("Fasting Glucose", K.FastingGlucose)]
    [InlineData("Fasting Plasma Glucose", K.FastingGlucose)]
    [InlineData("Insulin (Fasting)", K.FastingInsulin)]
    [InlineData("Fasting Insulin", K.FastingInsulin)]
    [InlineData("Plasma Glucose 2 hours after 75 g", K.None)]
    [InlineData("Random blood glucose", K.None)]
    [InlineData("Anti-insulin antibody", K.None)]
    [InlineData("Estimated Average Glucose", K.Eag)]
    [InlineData("Urine Glucose", K.None)]
    [InlineData("Chlamydia trachomatis IgG", K.None)]
    public void Homa_rows_are_recognized(string name, K expected) => Assert.Equal(expected, LabCalculation.KindOf(name));

    [Fact]
    public void Homa_ir_comes_from_fasting_glucose_and_insulin()
    {
        var rows = Rows(("Fasting Insulin", "µIU/mL", "10"), ("Fasting Glucose", "mg/dL", ""), ("HOMA-IR", "", ""));
        Type(rows, "Fasting Glucose", "90");
        Assert.Equal("2.22", Value(rows, "HOMA-IR"));

        var mmol = Rows(("Fasting Insulin", "µIU/mL", "10"), ("Fasting Glucose", "mmol/L", ""), ("HOMA-IR", "", ""));
        Type(mmol, "Fasting Glucose", "5.0");
        Assert.Equal("2.22", Value(mmol, "HOMA-IR"));
    }

    // ---------- CBC, RFT, urine ACR ----------

    [Theory]
    [InlineData("Haemoglobin", K.Haemoglobin)]
    [InlineData("Hemoglobin (Hb)", K.Haemoglobin)]
    [InlineData("HbA1c (Glycated Hemoglobin)", K.HbA1c)]
    [InlineData("Abnormal Haemoglobin Variant (HbE/HbS/HbD)", K.None)]
    [InlineData("Blood (Haemoglobin)", K.None)]
    [InlineData("Urine Haemoglobin (Blood)", K.None)]
    [InlineData("Haematocrit/PCV", K.Haematocrit)]
    [InlineData("Hematocrit (PCV / HCT)", K.Haematocrit)]
    [InlineData("RBC Count", K.RbcCount)]
    [InlineData("Total RBC Count", K.RbcCount)]
    [InlineData("Red Blood Cells (RBC)", K.None)]
    [InlineData("RBC Morphology", K.None)]
    [InlineData("NRBC", K.None)]
    [InlineData("MCV", K.Mcv)]
    [InlineData("MCH", K.Mch)]
    [InlineData("MCHC", K.Mchc)]
    [InlineData("Mean Corpuscular Haemoglobin Concentration", K.Mchc)]
    [InlineData("Total WBC Count", K.Wbc)]
    [InlineData("Total Leucocyte Count", K.Wbc)]
    [InlineData("Pus Cells (WBC)", K.None)]
    [InlineData("WBC Morphology", K.None)]
    [InlineData("Neutrophil", K.NeutrophilPct)]
    [InlineData("Lymphocytes", K.LymphocytePct)]
    [InlineData("Absolute Neutrophil", K.AbsNeutrophil)]
    [InlineData("Absolute Basophil", K.AbsBasophil)]
    [InlineData("Total Circulating Eosinophil Count", K.AbsEosinophil)]
    [InlineData("Neutrophils (Fluid)", K.None)]
    [InlineData("Lymphocytes & Plasma Cells", K.None)]
    [InlineData("Sputum Eosinophils", K.None)]
    [InlineData("Infectious Mononucleosis (Heterophile Antibody)", K.None)]
    [InlineData("Neutrophil/Lymphocyte Ratio", K.None)]
    [InlineData("Serum Urea", K.Urea)]
    [InlineData("Blood Urea", K.Urea)]
    [InlineData("Blood Urea Nitrogen (BUN)", K.Bun)]
    [InlineData("Serum Creatinine", K.Creatinine)]
    [InlineData("Creatinine Clearance", K.None)]
    [InlineData("Serum Creatine Kinase (CK/CPK)", K.None)]
    [InlineData("eGFR (CKD-EPI 2021)", K.Egfr)]
    [InlineData("Urine Microalbumin", K.UrineAlbumin)]
    [InlineData("Urine Creatinine", K.UrineCreatinine)]
    [InlineData("24-hour Urine Creatinine", K.None)]
    [InlineData("Urine Protein/Creatinine Ratio (UPCR)", K.None)]
    public void Cbc_rft_and_acr_rows_are_recognized(string name, K expected) => Assert.Equal(expected, LabCalculation.KindOf(name));

    [Fact]
    public void Cbc_indices_and_absolute_counts_follow_the_typed_values()
    {
        var rows = Rows(("Haemoglobin", "g/dL", ""), ("Haematocrit/PCV", "%", ""), ("RBC Count", "10^12/L", ""),
            ("MCV", "fL", ""), ("MCH", "pg", ""), ("MCHC", "g/dL", ""),
            ("Total WBC Count", "10^9/L", ""), ("Neutrophil", "%", ""), ("Lymphocyte", "%", ""),
            ("Absolute Neutrophil", "10^9/L", ""), ("Absolute Lymphocyte", "10^9/L", ""));
        Type(rows, "Haemoglobin", "13.5");
        Type(rows, "Haematocrit/PCV", "40");
        Type(rows, "RBC Count", "4.5");
        Assert.Equal(("88.9", "30.0", "33.8"), (Value(rows, "MCV"), Value(rows, "MCH"), Value(rows, "MCHC")));

        Type(rows, "Total WBC Count", "8.0");
        Type(rows, "Neutrophil", "60");
        Assert.Equal("4.80", Value(rows, "Absolute Neutrophil"));
        Assert.Equal("", Value(rows, "Absolute Lymphocyte"));
        Type(rows, "Lymphocyte", "30");
        Assert.Equal("2.40", Value(rows, "Absolute Lymphocyte"));
        Type(rows, "Total WBC Count", "10"); // a new WBC moves every absolute count
        Assert.Equal(("6.00", "3.00"), (Value(rows, "Absolute Neutrophil"), Value(rows, "Absolute Lymphocyte")));

        // The analyzer's own absolute count is never replaced.
        Row(rows, "Absolute Neutrophil").MachineValue = "5.9";
        Row(rows, "Absolute Neutrophil").ResultValue = "5.9";
        Type(rows, "Neutrophil", "50");
        Assert.Equal("5.9", Value(rows, "Absolute Neutrophil"));
    }

    [Fact]
    public void Absolute_counts_in_cells_per_cumm_have_no_decimals()
    {
        var rows = Rows(("Total WBC Count", "/cumm", "7500"), ("Neutrophil", "%", ""), ("Absolute Neutrophil", "/cumm", ""));
        Type(rows, "Neutrophil", "62");
        Assert.Equal("4650", Value(rows, "Absolute Neutrophil"));
    }

    [Fact]
    public void Bun_comes_from_urea()
    {
        var rows = Rows(("Serum Urea", "mg/dL", ""), ("Blood Urea Nitrogen (BUN)", "mg/dL", ""));
        Type(rows, "Serum Urea", "30");
        Assert.Equal("14.0", Value(rows, "Blood Urea Nitrogen (BUN)"));
    }

    [Fact]
    public void Egfr_needs_the_patients_age_and_sex()
    {
        var rows = Rows(("Serum Creatinine", "mg/dL", ""), ("eGFR (CKD-EPI 2021)", "mL/min/1.73m²", ""));
        var creatinine = Row(rows, "Serum Creatinine");
        creatinine.ResultValue = "1.0";
        LabCalculation.Recalculate(rows, creatinine); // no patient: left empty
        Assert.Equal("", Value(rows, "eGFR (CKD-EPI 2021)"));

        LabCalculation.Recalculate(rows, creatinine, LabCalculation.Patient.From("50Y", "Male"));
        Assert.Equal("92", Value(rows, "eGFR (CKD-EPI 2021)"));
        LabCalculation.Recalculate(rows, creatinine, LabCalculation.Patient.From("50Y", "Female"));
        Assert.Equal("69", Value(rows, "eGFR (CKD-EPI 2021)"));
        Assert.Equal(new LabCalculation.Patient(0, true), LabCalculation.Patient.From("8M", "Female"));
    }

    [Fact]
    public void Urine_acr_comes_from_albumin_and_creatinine()
    {
        var rows = Rows(("Urine Microalbumin", "mg/L", "30"), ("Urine Creatinine", "mg/dL", ""), ("Urine Albumin/Creatinine Ratio (ACR)", "mg/g", ""));
        Type(rows, "Urine Creatinine", "100");
        Assert.Equal("30.0", Value(rows, "Urine Albumin/Creatinine Ratio (ACR)"));
    }
}
