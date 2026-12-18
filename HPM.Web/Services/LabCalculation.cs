using System.Globalization;
using HPM.Web.Data.Entities;

namespace HPM.Web.Services;

/// <summary>
/// Result rows worked out from the measured ones, while results are entered:
/// lipid profile (Friedewald), LFT (indirect bilirubin, globulin, A/G ratio), HbA1c (eAG),
/// iron profile (UIBC/TIBC, transferrin saturation), PSA (free/total ratio) and HOMA-IR (fasting glucose × insulin).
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
        FastingGlucose, FastingInsulin, HomaIr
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
        if (Has("direct ldl") || Has("ldl direct") || Has("ldl (direct)") || Has("urin")) return Kind.None;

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

        // HOMA-IR: insulin resistance from fasting glucose and fasting insulin.
        if (Has("homa")) return Kind.HomaIr;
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

    private sealed class Ctx(IList<LabTestResult> rows, LabTestResult? changed)
    {
        public LabTestResult? Changed { get; } = changed;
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

        // PSA
        new(Kind.PsaRatio, [Kind.FreePsa, Kind.TotalPsa], c => PsaPercent(c) ? "Free ÷ Total PSA × 100" : "Free ÷ Total PSA",
            c => c.N(Kind.TotalPsa) is > 0 && c.N(Kind.FreePsa) is { } free
                ? (free > c.N(Kind.TotalPsa) ? new(null, 0, "Free PSA is more than total PSA: check the values.")
                    : PsaPercent(c) ? Value(free / c.N(Kind.TotalPsa) * 100, 1) : Value(free / c.N(Kind.TotalPsa), 2))
                : Missing),
    ];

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
    public static List<LabTestResult> Recalculate(IList<LabTestResult> rows, LabTestResult typed)
    {
        var changed = new List<LabTestResult>();
        var kind = KindOf(typed.ParameterName);
        if (kind == Kind.None) return changed;
        var touched = new HashSet<Kind> { kind };
        var c = new Ctx(rows, typed);
        foreach (var f in Formulas)
            if (f.Inputs.Any(touched.Contains) && Run(rows, f, c, onlyEmpty: false, changed)) touched.Add(f.Output);
        return changed;
    }

    /// <summary>On opening a report: fill worked-out rows that are still empty. Rows with a value are left alone.</summary>
    public static List<LabTestResult> FillMissing(IList<LabTestResult> rows)
    {
        var changed = new List<LabTestResult>();
        var c = new Ctx(rows, null);
        foreach (var f in Formulas) Run(rows, f, c, onlyEmpty: true, changed);
        return changed;
    }

    /// <summary>A short note for a worked-out row, shown under its input; null for other rows.</summary>
    public static Note? NoteFor(LabTestResult row, IList<LabTestResult> rows)
    {
        if (FromMachine(row)) return null;
        var kind = KindOf(row.ParameterName);
        if (kind == Kind.None) return null;
        var c = new Ctx(rows, null);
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
