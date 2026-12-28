using System.Text.RegularExpressions;

namespace HPM.Web.Services;

// The short name of a test on a tube label: the test's own Label name when set, else a short form made from its
// name: "Complete Blood Count" -> CBC, "Fasting Blood Sugar (FBS)" -> FBS, "ESR (Erythrocyte Sedimentation Rate)" -> ESR,
// "Serum Creatinine" -> S.Creat, "24 hrs. Urinary Sodium (Na)" -> 24 h U.Na. Nothing is cut off.
public static partial class LabTestShortName
{
    public const int MaxLength = 40;

    private static readonly (Regex Pattern, string Short)[] Phrases =
    [
        (Phrase("complete blood count"), "CBC"), (Phrase("fasting blood (sugar|glucose)"), "FBS"), (Phrase("random blood (sugar|glucose)"), "RBS"),
        (Phrase("glyc(at|osyl)ated ha?emoglobin"), "HbA1c"), (Phrase("thyroid stimulating hormone"), "TSH"),
        (Phrase("erythrocyte sedimentation rate"), "ESR"), (Phrase("c[- ]reactive protein"), "CRP"), (Phrase("prothrombin time"), "PT"),
        (Phrase("routine (and|&) microscopic|routine examination"), "R/E"), (Phrase("culture (and|&) sensitivity"), "C/S"),
        (Phrase("post ?prandial"), "PP"), (Phrase("after breakfast"), "ABF"), (Phrase("malignant cells?"), "Mal.cells"), (Phrase("gram stain"), "Gram"),
        (Phrase("blood group (and|&) rh( factor)?"), "Group & Rh"), (Phrase("liver function tests?"), "LFT"), (Phrase("renal function tests?"), "RFT"),
        (Phrase("thyroid function tests?"), "TFT"), (Phrase("lipid profile"), "Lipid"), (Phrase("serum electrolytes?"), "S.Elec"),
    ];

    private static readonly Dictionary<string, string> Words = new(StringComparer.OrdinalIgnoreCase)
    {
        ["serum"] = "S.", ["plasma"] = "P.", ["urine"] = "U.", ["urinary"] = "U.", ["hours"] = "h", ["hour"] = "h", ["hrs"] = "h", ["hrs."] = "h",
        ["fluid"] = "Fl.", ["antibody"] = "Ab", ["antibodies"] = "Ab", ["antigen"] = "Ag", ["creatinine"] = "Creat", ["glucose"] = "Glu",
        ["cholesterol"] = "Chol", ["triglycerides"] = "TG", ["triglyceride"] = "TG", ["bilirubin"] = "Bil", ["haemoglobin"] = "Hb", ["hemoglobin"] = "Hb",
        ["electrolytes"] = "Elec", ["calcium"] = "Ca", ["potassium"] = "K", ["sodium"] = "Na", ["chloride"] = "Cl", ["magnesium"] = "Mg",
        ["phosphate"] = "PO4", ["phosphorus"] = "P", ["protein"] = "Prot", ["microalbumin"] = "MAU", ["cytology"] = "Cyto", ["examination"] = "Exam",
        ["qualitative"] = "Ql", ["quantitative"] = "Qn", ["total"] = "T.", ["alkaline"] = "Alk", ["phosphatase"] = "Phos", ["vitamin"] = "Vit",
        ["test"] = "", ["for"] = "", ["of"] = "", ["the"] = "",
    };

    public static string For(string? labelName, string? name) =>
        !string.IsNullOrWhiteSpace(labelName) ? labelName.Trim() : Auto(name);

    public static string Auto(string? name)
    {
        var n = Regex.Replace(name?.Trim() ?? "", @"\s+", " ");
        if (n.Length == 0) return "";
        var m = Regex.Match(n, @"^(.*?)\s*\(([^()]+)\)\s*(.*)$");
        if (m.Success)
        {
            var before = m.Groups[1].Value.Trim();
            var inside = m.Groups[2].Value.Trim();
            var after = m.Groups[3].Value.Trim();
            if (IsAcronym(before) && (IsExpansion(inside) || IsAcronym(inside))) n = Join(before, after);  // ESR (Erythrocyte …), AST (SGOT)
            else if (!IsAcronym(before) && Abbreviates(inside, before)) n = Join(inside, after);             // Fasting Blood Sugar (FBS)
            else if (Regex.IsMatch(inside, @"^[A-Za-z&\- ]+$") && Expands(before.Split(' ')[^1], inside)) n = Join(before, after); // Urine R/M/E (Routine & Microscopic)
        }
        foreach (var (pattern, shortForm) in Phrases) n = pattern.Replace(n, shortForm);
        n = string.Join(' ', n.Split(' ').Select(w => Words.TryGetValue(w, out var s) ? s : w).Where(w => w.Length > 0));
        // "(Na)" right after a word that already says Na.
        n = Regex.Replace(n, @" \(([^()]+)\)", x => n[..x.Index].Contains(x.Groups[1].Value, StringComparison.Ordinal) ? "" : x.Value);
        n = Regex.Replace(n, @"\b(S|P|U|T|Fl)\. ", "$1.");
        n = Regex.Replace(n, @"\s+", " ").Trim();
        return n.Length > 0 ? n : name!.Trim();
    }

    private static Regex Phrase(string pattern) => new($@"\b(?:{pattern})\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static string Join(string a, string b) => b.Length > 0 ? $"{a} {b}" : a;
    private static bool IsAcronym(string s) => AcronymRegex().IsMatch(s);
    private static bool IsExpansion(string s) => ExpansionRegex().IsMatch(s) && s.Split(' ').Length >= 2;

    // "FBS" abbreviates "Fasting Blood Sugar": same first letter, and its letters appear in that order in the name.
    private static bool Abbreviates(string shortForm, string full)
    {
        if (!AbbreviationRegex().IsMatch(shortForm) || full.Length == 0 || char.ToLowerInvariant(shortForm[0]) != char.ToLowerInvariant(full[0])) return false;
        var letters = shortForm.ToLowerInvariant().Where(char.IsAsciiLetter).ToArray();
        var i = 0;
        foreach (var c in full.ToLowerInvariant()) if (i < letters.Length && c == letters[i]) i++;
        return i == letters.Length;
    }

    // "Routine & Microscopic" spells out "R/M/E": the words' first letters appear in order in the short form.
    private static bool Expands(string shortForm, string phrase)
    {
        if (!SlashAcronymRegex().IsMatch(shortForm)) return false;
        var initials = phrase.Split([' ', '-'], StringSplitOptions.RemoveEmptyEntries)
            .Where(w => char.IsAsciiLetter(w[0]) && !Words.TryGetValue(w, out var s) | s != "")
            .Select(w => char.ToUpperInvariant(w[0])).ToArray();
        var i = 0;
        foreach (var c in shortForm) if (i < initials.Length && c == initials[i]) i++;
        return initials.Length >= 2 && i == initials.Length;
    }

    [GeneratedRegex(@"^[A-Z][A-Z0-9\-]{1,7}$")] private static partial Regex AcronymRegex();
    [GeneratedRegex(@"^[A-Z](?:[A-Z0-9/\-]){1,7}$")] private static partial Regex SlashAcronymRegex();
    [GeneratedRegex(@"^[A-Za-z][A-Za-z\- ]+$")] private static partial Regex ExpansionRegex();
    [GeneratedRegex(@"^[A-Z][A-Za-z0-9\-]{0,7}$")] private static partial Regex AbbreviationRegex();
}
