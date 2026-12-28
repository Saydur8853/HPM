using System.Globalization;
using HPM.Web.Data.Entities;

namespace HPM.Web.Services;

/// <summary>
/// Result rows worked out from the measured ones, while results are entered:
/// lipid profile (Friedewald), LFT (indirect bilirubin, globulin, A/G ratio), HbA1c (eAG),
/// iron profile (UIBC/TIBC, transferrin saturation), PSA (free/total ratio), HOMA-IR (fasting glucose × insulin),
/// CBC (MCV, MCH, MCHC and absolute counts), RFT (BUN from urea, eGFR CKD-EPI 2021 from creatinine, age and sex)
/// and urine ACR (albumin ÷ creatinine).
/// A row is found by its parameter name; a formula runs only when the test has its output row and every input row.
/// A value that came from the analyzer is never replaced.
/// </summary>
public static class LabCalculation
{
    public enum Kind
    {
        None,
        TotalCholesterol, Triglycerides, Hdl, Ldl, Vldl, TcHdlRatio, LdlHdlRatio,
        TotalBilirubin, DirectBilirubin, IndirectBilirubin,
        TotalProtein, Albumin, Globulin, AgRatio,
        HbA1c, Eag,
        Iron, Tibc, Uibc, TransferrinSaturation,
        TotalPsa, FreePsa, PsaRatio,
        FastingGlucose, FastingInsulin, HomaIr,
        Haemoglobin, Haematocrit, RbcCount, Mcv, Mch, Mchc,
        Wbc, NeutrophilPct, LymphocytePct, MonocytePct, EosinophilPct, BasophilPct,
        AbsNeutrophil, AbsLymphocyte, AbsMonocyte, AbsEosinophil, AbsBasophil,
        Urea, Bun, Creatinine, Egfr,
        UrineAlbumin, UrineCreatinine, Acr
    }

    /// <summary>The patient, for formulas that need age and sex (eGFR). Null when not known.</summary>
    public sealed record Patient(int? AgeYears, bool? Female)
    {
        /// <summary>From the bill's "45Y" / "Female" text. An age in months or days only is under a year.</summary>
        public static Patient From(string? age, string? sex)
        {
            int? years = null;
            var a = (age ?? "").Trim().ToUpperInvariant();
            var digits = new string(a.TakeWhile(char.IsDigit).ToArray());
            if (digits.Length > 0 && int.TryParse(digits, out var n))
            {
                var rest = a[digits.Length..].TrimStart();
                if (rest.Length == 0 || rest[0] == 'Y') years = n;
                else if (rest[0] is 'M' or 'D' or 'W') years = 0;
            }
            var s = (sex ?? "").Trim().ToUpperInvariant();
            bool? female = s.StartsWith('F') ? true : s.StartsWith('M') ? false : null;
            return new(years, female);
        }
    }

    public sealed record Note(string Text, bool IsWarning);

    public const double TgLimitMgDl = 400;
    public const double TgLimitMmol = 4.52;

    // ---------- Recognizing a row by its parameter name ----------

    public static Kind KindOf(string? parameterName)
    {
        if (string.IsNullOrWhiteSpace(parameterName)) return Kind.None;
        var n = parameterName.ToLowerInvariant();
        var tokens = n.Split([' ', '.', '/', '-', '(', ')', ':', ','], StringSplitOptions.RemoveEmptyEntries);
        bool Has(string s) => n.Contains(s, StringComparison.Ordinal);
        bool Token(string s) => tokens.Contains(s);
        bool Ratio = Has("ratio") || Has("a/g") || Has("a:g");
        if (Has("direct ldl") || Has("ldl direct") || Has("ldl (direct)")) return Kind.None;

        // Urine albumin / creatinine ratio. Any other urine row is measured, never worked out.
        if (Has("urin"))
        {
            if (Has("24") || Has("protein")) return Kind.None;
            if (Has("albumin") && Has("creatinine") || Token("acr")) return Ratio || Token("acr") ? Kind.Acr : Kind.None;
            if (Has("albumin")) return Kind.UrineAlbumin;
            if (Has("creatinine")) return Kind.UrineCreatinine;
            return Kind.None;
        }

        // Lipid profile
        if (Has("vldl")) return Ratio ? Kind.None : Kind.Vldl;
        if (Has("ldl") && Has("hdl") && Ratio) return Kind.LdlHdlRatio;
        if (Has("ldl")) return Ratio ? Kind.None : Kind.Ldl;
        if (Has("hdl") && Ratio && (Has("chol") || Token("tc"))) return Kind.TcHdlRatio;
        if (Has("hdl")) return Ratio || Has("non") ? Kind.None : Kind.Hdl;
        if (Has("triglycer") || Token("tg") && !Has("anti") && !Has("globulin")) return Kind.Triglycerides;

        // PSA
        if (Has("psa"))
        {
            if (Ratio || Has("%")) return Kind.PsaRatio;
            if (Has("free")) return Kind.FreePsa;
            return Has("complex") ? Kind.None : Kind.TotalPsa;
        }

        // HbA1c
        if (Token("eag") || Has("average glucose") || Has("avg glucose")) return Kind.Eag;
        if (Has("a1c") || Has("glycated") || Has("glycosylated")) return Kind.HbA1c;

        // CBC: red cell indices from Hb, HCT and RBC; absolute counts from total WBC and the differential %.
        if (Token("mchc") || Has("corpuscular") && Has("concentration")) return Kind.Mchc;
        if (Token("mch") || Has("corpuscular") && (Has("haemoglobin") || Has("hemoglobin"))) return Kind.Mch;
        if (Token("mcv") || Has("corpuscular volume")) return Kind.Mcv;
        if (Has("haematocrit") || Has("hematocrit") || Token("pcv") || Token("hct")) return Kind.Haematocrit;
        if ((Has("haemoglobin") || Has("hemoglobin") || Token("hb") || Token("hgb"))
            && !Has("variant") && !Has("abnormal") && !Has("blood (") && !Has("electro") && !Has("plasma")) return Kind.Haemoglobin;
        if ((Has("rbc") || Has("red blood cell") || Has("red cell")) && Has("count") && !Token("nrbc") && !Has("nucleated")) return Kind.RbcCount;
        if ((Has("wbc") || Has("leucocyte") || Has("leukocyte") || Has("white blood cell") || Has("white cell")) && Has("count")
            && !Has("pus") && !Has("differential")) return Kind.Wbc;
        var cell = Has("neutrophil") ? 1 : Has("lymphocyte") ? 2 : Has("monocyte") ? 3 : Has("eosinophil") ? 4 : Has("basophil") ? 5 : 0;
        if (cell > 0)
        {
            if (Ratio || Has("fluid") || Has("plasma") || Has("atypical") || Has("reactive") || Has("phosphatase") || Has("sputum")
                || Has("nasal") || Has("mononucleosis") || Has("cd")) return Kind.None;
            var absolute = Has("absolute") || Token("anc") || Token("alc") || Token("aec") || Has("count") && (Has("total") || Has("circulating"));
            return (cell, absolute) switch
            {
                (1, true) => Kind.AbsNeutrophil, (2, true) => Kind.AbsLymphocyte, (3, true) => Kind.AbsMonocyte,
                (4, true) => Kind.AbsEosinophil, (5, true) => Kind.AbsBasophil,
                (1, _) => Kind.NeutrophilPct, (2, _) => Kind.LymphocytePct, (3, _) => Kind.MonocytePct,
                (4, _) => Kind.EosinophilPct, _ => Kind.BasophilPct
            };
        }

        // RFT
        if (Token("egfr") || Has("glomerular filtration")) return Kind.Egfr;
        if (Token("bun") || Has("urea nitrogen")) return Kind.Bun;
        if (Has("urea") && !Has("breath") && !Has("clearance")) return Kind.Urea;
        if (Has("creatinine") && !Has("clearance") && !Has("kinase") && !Ratio) return Kind.Creatinine;

        // HOMA-IR: insulin resistance from fasting glucose and fasting insulin.
        if (Token("homa")) return Kind.HomaIr; // a word of its own: "trachomatis" is not HOMA
        if (Has("insulin")) return Has("anti") || Has("resist") || Has("growth") || Has("like") || Has("free") ? Kind.None : Kind.FastingInsulin;
        if (Has("glucose") || Has("sugar") || Token("fbs") || Token("fpg"))
            return Has("after") || Has("random") || Has("hour") || Token("hr") || Token("hrs") || Token("2h") || Token("abf")
                || Token("pp") || Token("rbs") || Has("tolerance") ? Kind.None : Kind.FastingGlucose;

        // Iron profile
        if (Has("saturation")) return Has("transferrin") || Has("iron") || Token("tsat") ? Kind.TransferrinSaturation : Kind.None;
        if (Token("tsat")) return Kind.TransferrinSaturation;
        if (Token("uibc") || Has("unsaturated iron")) return Kind.Uibc;
        if (Token("tibc") || Has("total iron binding")) return Kind.Tibc;
        if (Has("iron") && !Has("binding") && !Has("stain")) return Kind.Iron;

        // LFT
        if (Has("bilirubin"))
        {
            if (Has("indirect") || Has("unconjugated")) return Kind.IndirectBilirubin;
            if (Has("direct") || Has("conjugated")) return Kind.DirectBilirubin;
            return Has("total") || tokens.Length <= 2 ? Kind.TotalBilirubin : Kind.None;
        }
        if (Has("a/g") || Has("a:g") || Has("albumin") && Has("globulin")) return Ratio ? Kind.AgRatio : Kind.None;
        if (Ratio) return Kind.None;
        if (Has("globulin"))
            // Electrophoresis fractions (alpha-1, beta, gamma …) are measured, not total protein − albumin.
            return Has("micro") || Has("thyro") || Has("immuno") || Has("anti") || Has("β2") || Has("b2")
                || Has("alpha") || Has("beta") || Has("gamma") || Has("α") || Has("β") || Has("γ") ? Kind.None : Kind.Globulin;
        if (Has("albumin")) return Has("micro") || Has("creatinine") || Has("pre") ? Kind.None : Kind.Albumin;
        if (Has("protein") && Has("total")) return Kind.TotalProtein;

        if (Has("chol") || Token("tc")) return Has("non") ? Kind.None : Kind.TotalCholesterol;
        return Kind.None;
    }

    // ---------- Formulas ----------

    private readonly record struct Outcome(double? Value, int Decimals, string? Warning = null);

    private sealed class Ctx(IList<LabTestResult> rows, LabTestResult? changed, Patient? patient = null)
    {
        public LabTestResult? Changed { get; } = changed;
        public Patient? Patient { get; } = patient;
        public string Unit(Kind k) => (Row(k)?.Unit ?? "").Trim().ToLowerInvariant();
        public LabTestResult? Row(Kind k) => Find(rows, k);
        public double? N(Kind k) => Number(Row(k));
        public int D(params Kind[] ks) => ks.Max(k => Decimals(Row(k)));
        public bool HasValue(Kind k) => !string.IsNullOrWhiteSpace(Row(k)?.ResultValue);
        public bool Mmol(Kind k) => (Row(k)?.Unit ?? "").Contains("mmol", StringComparison.OrdinalIgnoreCase);
        public bool LipidMmol => Mmol(Kind.Triglycerides) || (Row(Kind.Triglycerides)?.Unit == null && Mmol(Kind.TotalCholesterol));
        public double TgDivisor => LipidMmol ? 2.2 : 5;
        public int LipidDecimals => Math.Max(LipidMmol ? 2 : 0, D(Kind.TotalCholesterol, Kind.Triglycerides, Kind.Hdl));
        public string? TgWarning => N(Kind.Triglycerides) is { } tg && tg > (LipidMmol ? TgLimitMmol : TgLimitMgDl)
            ? (LipidMmol ? "TG > 4.52 mmol/L: Friedewald is not valid. Measure direct LDL." : "TG > 400 mg/dL: Friedewald is not valid. Measure direct LDL.")
            : null;
    }

    private sealed record Formula(Kind Output, Kind[] Inputs, Func<Ctx, string> Text, Func<Ctx, Outcome> Compute, Func<Ctx, bool>? Applies = null);

    private static readonly Outcome Missing = new(null, 0);

    private static Outcome Value(double? v, int decimals, string? warningIfNegative = null) =>
        v is null ? Missing : v < 0 ? new(null, 0, warningIfNegative ?? "Below zero: check the entered values.") : new(v, decimals);

    // In order: a formula may use the output of one above it.
    private static readonly Formula[] Formulas =
    [
        // Lipid profile (Friedewald)
        new(Kind.Vldl, [Kind.Triglycerides], c => $"TG ÷ {(c.LipidMmol ? "2.2" : "5")}",
            c => c.TgWarning is { } w ? new(null, 0, w) : Value(c.N(Kind.Triglycerides) / c.TgDivisor, c.LipidDecimals)),
        new(Kind.Ldl, [Kind.TotalCholesterol, Kind.Hdl, Kind.Triglycerides], c => $"TC − HDL − TG ÷ {(c.LipidMmol ? "2.2" : "5")}",
            c => c.TgWarning is { } w ? new(null, 0, w)
                : Value(c.N(Kind.TotalCholesterol) - c.N(Kind.Hdl) - c.N(Kind.Triglycerides) / c.TgDivisor, c.LipidDecimals)),
        new(Kind.TcHdlRatio, [Kind.TotalCholesterol, Kind.Hdl], _ => "TC ÷ HDL",
            c => c.N(Kind.Hdl) is > 0 ? Value(c.N(Kind.TotalCholesterol) / c.N(Kind.Hdl), 2) : Missing),
        new(Kind.LdlHdlRatio, [Kind.Ldl, Kind.Hdl], _ => "LDL ÷ HDL",
            c => c.N(Kind.Hdl) is > 0 ? Value(c.N(Kind.Ldl) / c.N(Kind.Hdl), 2) : Missing),

        // LFT
        new(Kind.IndirectBilirubin, [Kind.TotalBilirubin, Kind.DirectBilirubin], _ => "Total − Direct bilirubin",
            c => Value(c.N(Kind.TotalBilirubin) - c.N(Kind.DirectBilirubin), Math.Max(1, c.D(Kind.TotalBilirubin, Kind.DirectBilirubin)),
                "Direct bilirubin is more than total: check the values.")),
        new(Kind.Globulin, [Kind.TotalProtein, Kind.Albumin], _ => "Total protein − Albumin",
            c => Value(c.N(Kind.TotalProtein) - c.N(Kind.Albumin), Math.Max(1, c.D(Kind.TotalProtein, Kind.Albumin)),
                "Albumin is more than total protein: check the values.")),
        new(Kind.AgRatio, [Kind.Albumin, Kind.Globulin], _ => "Albumin ÷ Globulin",
            c => c.N(Kind.Globulin) is > 0 ? Value(c.N(Kind.Albumin) / c.N(Kind.Globulin), 2) : Missing),

        // HbA1c → estimated average glucose (ADAG). HbA1c in mmol/mol (IFCC) is turned into % (NGSP) first.
        new(Kind.Eag, [Kind.HbA1c], c => c.Mmol(Kind.Eag) ? "1.59 × HbA1c − 2.59" : "28.7 × HbA1c − 46.7",
            c =>
            {
                if (c.N(Kind.HbA1c) is not { } a1c) return Missing;
                if ((c.Row(Kind.HbA1c)?.Unit ?? "").Contains("mol/mol", StringComparison.OrdinalIgnoreCase)) a1c = 0.09148 * a1c + 2.152;
                return c.Mmol(Kind.Eag) ? Value(1.59 * a1c - 2.59, 1) : Value(28.7 * a1c - 46.7, 0);
            }),

        // HOMA-IR = fasting glucose (mg/dL) × fasting insulin (µIU/mL) ÷ 405; with glucose in mmol/L, ÷ 22.5.
        new(Kind.HomaIr, [Kind.FastingGlucose, Kind.FastingInsulin], c => c.Mmol(Kind.FastingGlucose) ? "Glucose × Insulin ÷ 22.5" : "Glucose × Insulin ÷ 405",
            c => Value(c.N(Kind.FastingGlucose) * c.N(Kind.FastingInsulin) / (c.Mmol(Kind.FastingGlucose) ? 22.5 : 405), 2)),

        // Iron profile. TIBC measured: UIBC = TIBC − Iron. UIBC measured (typed, or from the analyzer, or TIBC empty): TIBC = Iron + UIBC.
        new(Kind.Uibc, [Kind.Tibc, Kind.Iron], _ => "TIBC − Iron",
            c => Value(c.N(Kind.Tibc) - c.N(Kind.Iron), c.D(Kind.Tibc, Kind.Iron), "Iron is more than TIBC: check the values."),
            c => c.HasValue(Kind.Tibc) && !UibcMeasured(c)),
        new(Kind.Tibc, [Kind.Iron, Kind.Uibc], _ => "Iron + UIBC",
            c => Value(c.N(Kind.Iron) + c.N(Kind.Uibc), c.D(Kind.Iron, Kind.Uibc)),
            UibcMeasured),
        new(Kind.TransferrinSaturation, [Kind.Iron, Kind.Tibc], _ => "Iron ÷ TIBC × 100",
            c => c.N(Kind.Tibc) is > 0 && c.N(Kind.Iron) is { } fe
                ? (fe > c.N(Kind.Tibc) ? new(null, 0, "Iron is more than TIBC: check the values.") : Value(fe / c.N(Kind.Tibc) * 100, 1))
                : Missing),

        // CBC red cell indices: MCV = HCT % × 10 ÷ RBC; MCH = Hb (g/dL) × 10 ÷ RBC; MCHC = Hb ÷ HCT % × 100.
        new(Kind.Mcv, [Kind.Haematocrit, Kind.RbcCount], _ => "HCT × 10 ÷ RBC",
            c => c.N(Kind.RbcCount) is > 0 ? Value(c.N(Kind.Haematocrit) * 10 / c.N(Kind.RbcCount), 1) : Missing, CbcUnitsOk),
        new(Kind.Mch, [Kind.Haemoglobin, Kind.RbcCount], _ => "Hb × 10 ÷ RBC",
            c => c.N(Kind.RbcCount) is > 0 ? Value(c.N(Kind.Haemoglobin) * 10 / c.N(Kind.RbcCount), 1) : Missing, CbcUnitsOk),
        new(Kind.Mchc, [Kind.Haemoglobin, Kind.Haematocrit], _ => "Hb ÷ HCT × 100",
            c => c.N(Kind.Haematocrit) is > 0 ? Value(c.N(Kind.Haemoglobin) / c.N(Kind.Haematocrit) * 100, 1) : Missing, CbcUnitsOk),

        // CBC absolute counts: total WBC × the cell's % ÷ 100 (in the WBC's own unit).
        Absolute(Kind.AbsNeutrophil, Kind.NeutrophilPct, "Neutrophil"),
        Absolute(Kind.AbsLymphocyte, Kind.LymphocytePct, "Lymphocyte"),
        Absolute(Kind.AbsMonocyte, Kind.MonocytePct, "Monocyte"),
        Absolute(Kind.AbsEosinophil, Kind.EosinophilPct, "Eosinophil"),
        Absolute(Kind.AbsBasophil, Kind.BasophilPct, "Basophil"),

        // RFT: BUN = urea ÷ 2.14 (mg/dL); in mmol/L they are the same number.
        new(Kind.Bun, [Kind.Urea], c => c.Unit(Kind.Urea).Contains("mmol") ? "Urea (mmol/L)" : "Urea ÷ 2.14",
            c => c.Unit(Kind.Urea).Contains("mmol") ? Value(c.N(Kind.Urea), Math.Max(1, c.D(Kind.Urea))) : Value(c.N(Kind.Urea) / 2.14, 1),
            c => c.Unit(Kind.Urea).Contains("mmol") == c.Unit(Kind.Bun).Contains("mmol")),
        // eGFR, CKD-EPI 2021 (no race term): 142 × min(Scr/κ,1)^α × max(Scr/κ,1)^−1.200 × 0.9938^age (× 1.012 if female).
        new(Kind.Egfr, [Kind.Creatinine], _ => "CKD-EPI 2021 (creatinine, age, sex)", Egfr,
            c => c.Patient is { AgeYears: >= 18, Female: not null }),

        // Urine ACR: albumin (mg/L) ÷ creatinine (mg/dL) × 100 = mg/g; with creatinine in mmol/L, ÷ creatinine = mg/mmol.
        new(Kind.Acr, [Kind.UrineAlbumin, Kind.UrineCreatinine], c => c.Unit(Kind.Acr).Contains("mmol") ? "Albumin ÷ Creatinine" : "Albumin ÷ Creatinine × 100",
            c => c.N(Kind.UrineCreatinine) is > 0
                ? Value(c.N(Kind.UrineAlbumin) / c.N(Kind.UrineCreatinine) * (c.Unit(Kind.Acr).Contains("mmol") ? 1 : 100), 1) : Missing,
            c => c.Unit(Kind.UrineAlbumin) is "" or "mg/l"
                && (c.Unit(Kind.Acr).Contains("mmol") ? c.Unit(Kind.UrineCreatinine).Contains("mmol") : c.Unit(Kind.UrineCreatinine) is "" or "mg/dl")),

        // PSA
        new(Kind.PsaRatio, [Kind.FreePsa, Kind.TotalPsa], c => PsaPercent(c) ? "Free ÷ Total PSA × 100" : "Free ÷ Total PSA",
            c => c.N(Kind.TotalPsa) is > 0 && c.N(Kind.FreePsa) is { } free
                ? (free > c.N(Kind.TotalPsa) ? new(null, 0, "Free PSA is more than total PSA: check the values.")
                    : PsaPercent(c) ? Value(free / c.N(Kind.TotalPsa) * 100, 1) : Value(free / c.N(Kind.TotalPsa), 2))
                : Missing),
    ];

    private static Formula Absolute(Kind output, Kind percent, string name) =>
        new(output, [Kind.Wbc, percent], _ => "WBC × %",
            c => c.N(Kind.Wbc) is { } wbc && c.N(percent) is { } pct
                ? (pct > 100 ? new(null, 0, $"{name} is more than 100 %: check the value.") : Value(wbc * pct / 100, wbc >= 100 ? 0 : 2))
                : Missing,
            c => !c.Unit(percent).Contains('/') && (c.Unit(output) == "" || c.Unit(Kind.Wbc) == "" || c.Unit(output) == c.Unit(Kind.Wbc)));

    // Hb in g/dL, HCT in % and RBC in 10^12/L (million/cmm): other units (g/L, L/L) are left to the lab.
    private static bool CbcUnitsOk(Ctx c) =>
        c.Unit(Kind.Haemoglobin) is "" or "g/dl" or "gm/dl" or "gm%" or "g%"
        && c.Unit(Kind.Haematocrit) is "" or "%"
        && (c.Unit(Kind.RbcCount) is "" || c.Unit(Kind.RbcCount).Contains("12") || c.Unit(Kind.RbcCount).Contains("million"));

    private static Outcome Egfr(Ctx c)
    {
        if (c.N(Kind.Creatinine) is not { } scr || scr <= 0 || c.Patient is not { AgeYears: { } age, Female: { } female }) return Missing;
        if (c.Unit(Kind.Creatinine).Contains("mol")) scr /= 88.4; // µmol/L → mg/dL
        var kappa = female ? 0.7 : 0.9;
        var alpha = female ? -0.241 : -0.302;
        var ratio = scr / kappa;
        var egfr = 142 * Math.Pow(Math.Min(ratio, 1), alpha) * Math.Pow(Math.Max(ratio, 1), -1.200) * Math.Pow(0.9938, age) * (female ? 1.012 : 1);
        return Value(egfr, 0);
    }

    private static bool UibcMeasured(Ctx c) =>
        c.HasValue(Kind.Uibc) && (ReferenceEquals(c.Changed, c.Row(Kind.Uibc)) || !c.HasValue(Kind.Tibc) || FromMachine(c.Row(Kind.Uibc)!) && !FromMachine(c.Row(Kind.Tibc)!));

    private static bool PsaPercent(Ctx c)
    {
        var row = c.Row(Kind.PsaRatio);
        return row != null && ((row.Unit ?? "").Contains('%') || row.ParameterName.Contains('%'));
    }

    // ---------- Running them ----------

    private static bool Usable(LabTestResult r) => !string.Equals(r.Flag, "Header", StringComparison.OrdinalIgnoreCase);

    private static LabTestResult? Find(IList<LabTestResult> rows, Kind k) =>
        rows.FirstOrDefault(r => Usable(r) && KindOf(r.ParameterName) == k);

    /// <summary>The analyzer measured this row itself: keep its value.</summary>
    private static bool FromMachine(LabTestResult r) => r.MachineValue != null;

    private static double? Number(LabTestResult? r)
    {
        if (r == null || string.IsNullOrWhiteSpace(r.ResultValue)) return null;
        return double.TryParse(r.ResultValue.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v >= 0 ? v : null;
    }

    private static int Decimals(LabTestResult? r)
    {
        var s = r?.ResultValue?.Trim() ?? "";
        var dot = s.IndexOf('.');
        return dot < 0 ? 0 : Math.Min(2, s.Length - dot - 1);
    }

    private static string Format(double v, int decimals) =>
        Math.Round(v, decimals, MidpointRounding.AwayFromZero).ToString("F" + decimals, CultureInfo.InvariantCulture);

    private static bool Present(IList<LabTestResult> rows, Formula f, out LabTestResult output)
    {
        output = Find(rows, f.Output)!;
        return output != null && f.Inputs.All(k => Find(rows, k) != null);
    }

    private static bool Run(IList<LabTestResult> rows, Formula f, Ctx c, bool onlyEmpty, List<LabTestResult> changed)
    {
        if (!Present(rows, f, out var row) || FromMachine(row) || ReferenceEquals(row, c.Changed)) return false;
        if (f.Applies?.Invoke(c) == false) return false;
        var o = f.Compute(c);
        var value = o.Value is { } v ? Format(v, o.Decimals) : "";
        if (onlyEmpty && (!string.IsNullOrWhiteSpace(row.ResultValue) || value.Length == 0)) return false;
        if (string.Equals(row.ResultValue?.Trim() ?? "", value, StringComparison.Ordinal)) return false;
        row.ResultValue = value;
        if (!changed.Contains(row)) changed.Add(row);
        return true;
    }

    /// <summary>
    /// A value was typed in <paramref name="typed"/>: work out the rows that depend on it (and on those, in turn).
    /// Returns the rows whose value changed; their flags need evaluating again.
    /// </summary>
    public static List<LabTestResult> Recalculate(IList<LabTestResult> rows, LabTestResult typed, Patient? patient = null)
    {
        var changed = new List<LabTestResult>();
        var kind = KindOf(typed.ParameterName);
        if (kind == Kind.None) return changed;
        var touched = new HashSet<Kind> { kind };
        var c = new Ctx(rows, typed, patient);
        foreach (var f in Formulas)
            if (f.Inputs.Any(touched.Contains) && Run(rows, f, c, onlyEmpty: false, changed)) touched.Add(f.Output);
        return changed;
    }

    /// <summary>On opening a report: fill worked-out rows that are still empty. Rows with a value are left alone.</summary>
    public static List<LabTestResult> FillMissing(IList<LabTestResult> rows, Patient? patient = null)
    {
        var changed = new List<LabTestResult>();
        var c = new Ctx(rows, null, patient);
        foreach (var f in Formulas) Run(rows, f, c, onlyEmpty: true, changed);
        return changed;
    }

    /// <summary>A short note for a worked-out row, shown under its input; null for other rows.</summary>
    public static Note? NoteFor(LabTestResult row, IList<LabTestResult> rows, Patient? patient = null)
    {
        if (FromMachine(row)) return null;
        var kind = KindOf(row.ParameterName);
        if (kind == Kind.None) return null;
        var c = new Ctx(rows, null, patient);
        foreach (var f in Formulas)
        {
            if (f.Output != kind || !Present(rows, f, out var output) || !ReferenceEquals(output, row)) continue;
            if (f.Applies?.Invoke(c) == false) continue;
            var o = f.Compute(c);
            return o.Warning != null ? new(o.Warning, true) : new("Auto: " + f.Text(c), false);
        }
        return null;
    }
}
