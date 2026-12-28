namespace HPM.Web.Services;

/// <summary>
/// Rules for one medicine line on a prescription: how many doses a pattern means, how much to hand out,
/// how the duration reads, and whether the patient's recorded allergy matches the medicine.
/// </summary>
public static class RxMedicineRules
{
    /// <summary>Days value meaning "continue" (চলবে): a long-term medicine with no end date.</summary>
    public const int ContinueDays = 0;

    /// <summary>The pattern written for "as needed".</summary>
    public const string PrnPattern = "As needed (PRN)";

    /// <summary>The word that starts a later step of a tapering dose: "তারপর 0 + 0 + 1 — 7 Days".</summary>
    public const string ThenWord = "তারপর";

    /// <summary>
    /// True when the line continues the medicine of the line before it: a "তারপর" step of a tapering dose
    /// (first 7 days 1 + 1 + 1, then 0 + 0 + 1). Steps are consecutive lines of the same medicine.
    /// </summary>
    public static bool IsStep<T>(IReadOnlyList<T> lines, int index, Func<T, long> medicineOf) =>
        index > 0 && index < lines.Count && medicineOf(lines[index]) == medicineOf(lines[index - 1]);

    /// <summary>The lines grouped into medicines: each group is the line indexes of one medicine and its তারপর steps, in order.</summary>
    public static List<List<int>> GroupSteps<T>(IReadOnlyList<T> lines, Func<T, long> medicineOf)
    {
        var groups = new List<List<int>>();
        for (var i = 0; i < lines.Count; i++)
        {
            if (IsStep(lines, i, medicineOf)) groups[^1].Add(i);
            else groups.Add([i]);
        }
        return groups;
    }

    /// <summary>How many doses a day a pattern such as "1 + 0 + 1", "½+0+½" or "১+০+১" means; 0 for "as needed".</summary>
    public static decimal DailyUnits(string? pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern)) return 1m;
        var text = NormalizeDigits(pattern.Trim());
        if (IsPrn(text)) return 0m;
        if (text.Contains("time daily", StringComparison.OrdinalIgnoreCase) || text.Contains("once", StringComparison.OrdinalIgnoreCase)) return 1m;

        decimal sum = 0;
        var any = false;
        foreach (var part in text.Split(['+', '-', ' ', '–'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (DoseAmount(part.Trim()) is decimal v) { sum += v; any = true; }
        }
        return any && sum > 0 ? sum : 1m;
    }

    /// <summary>One dose: "1", "1.5", "½", "1½", "1/2", "3/4" (Bangla digits already turned to Latin); null if it is not a number.</summary>
    private static decimal? DoseAmount(string p)
    {
        if (p.Length == 0) return null;
        decimal whole = 0;
        var tail = p[^1];
        var glyph = tail switch { '½' => 0.5m, '¼' => 0.25m, '¾' => 0.75m, _ => -1m };
        if (glyph >= 0)
        {
            var head = p[..^1];
            if (head.Length > 0 && !decimal.TryParse(head, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out whole)) return null;
            return whole + glyph;
        }
        var slash = p.IndexOf('/');
        if (slash > 0 && decimal.TryParse(p[..slash], System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var top)
            && decimal.TryParse(p[(slash + 1)..], System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var bottom) && bottom > 0)
            return top / bottom;
        return decimal.TryParse(p, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var v) && v >= 0 ? v : null;
    }

    /// <summary>
    /// Tidies a dose as it is typed: a space (or "-") after a number becomes " + ", and 0.5 / 1/2 become ½
    /// (0.25 ¼, 0.75 ¾, 1.5 1½). Text with words in it ("2 tsf", "As needed") is left alone.
    /// </summary>
    public static string FormatDoseInput(string? text)
    {
        if (string.IsNullOrEmpty(text)) return text ?? "";
        if (text.Any(c => !(char.IsDigit(c) || "½¼¾/.+- ".Contains(c)))) return text;
        var endsWithSeparator = text[^1] is ' ' or '+' or '-';
        var tokens = text.Split(['+', ' ', '-'], StringSplitOptions.RemoveEmptyEntries).Select(FractionGlyph).ToList();
        if (tokens.Count == 0) return "";
        var result = string.Join(" + ", tokens);
        return endsWithSeparator ? result + " + " : result;
    }

    private static string FractionGlyph(string token)
    {
        var latin = NormalizeDigits(token);
        if (latin is "1/2") return "½";
        if (latin is "1/4") return "¼";
        if (latin is "3/4") return "¾";
        var dot = latin.IndexOf('.');
        if (dot < 0) return token;
        var whole = token[..dot];
        var glyph = latin[(dot + 1)..] switch { "5" or "50" => "½", "25" => "¼", "75" => "¾", _ => null };
        if (glyph is null) return token;
        return (whole is "" or "0" or "০" ? "" : whole) + glyph;
    }

    public static bool IsPrn(string? pattern) =>
        !string.IsNullOrWhiteSpace(pattern) && (pattern.Contains("PRN", StringComparison.OrdinalIgnoreCase)
            || pattern.Contains("as needed", StringComparison.OrdinalIgnoreCase) || pattern.Contains("প্রয়োজনে", StringComparison.Ordinal));

    /// <summary>Bangla digits to Latin, so "১+০+১" counts like "1+0+1".</summary>
    public static string NormalizeDigits(string text)
    {
        var chars = text.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
            if (chars[i] >= '০' && chars[i] <= '৯') chars[i] = (char)('0' + (chars[i] - '০'));
        return new string(chars);
    }

    private static readonly string[] PackWords =
        ["syrup", "syp", "susp", "suspension", "drop", "solution", "sol.", "cream", "ointment", "oint", "gel", "lotion",
         "inhaler", "spray", "powder", "bottle", "shampoo", "mouthwash", "eye", "ear", "nasal", "elixir", "liquid", "paediatric drop", "respule", "rotacap"];

    /// <summary>True for a form handed out as a whole pack (syrup, drops, cream, inhaler...), not counted per dose.</summary>
    public static bool IsPackForm(string? typeName, string? medicineName = null)
    {
        var text = $"{typeName} {medicineName}".Trim();
        if (string.IsNullOrWhiteSpace(text)) return false;
        var first = (typeName ?? medicineName ?? "").Trim().ToLowerInvariant();
        if (first.StartsWith("tab") || first.StartsWith("cap")) return false;
        return PackWords.Any(w => text.Contains(w, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// How much to hand out: tablets = doses a day × days (a month for "continue", 10 for "as needed");
    /// a syrup, drop, cream or inhaler = one pack.
    /// </summary>
    public static int AutoQuantity(string? pattern, int? days, bool packForm)
    {
        if (packForm) return 1;
        var daily = DailyUnits(pattern);
        if (daily <= 0) return 10;
        var d = days is null ? 1 : days.Value == ContinueDays ? 30 : Math.Max(1, days.Value);
        return Math.Max(1, (int)Math.Ceiling(daily * d));
    }

    /// <summary>How the duration reads on the prescription: "7 Days", "Continue (চলবে)", or nothing for "as needed".</summary>
    public static string? DurationText(int? days) => days switch
    {
        null => null,
        ContinueDays => "Continue (চলবে)",
        1 => "1 Day",
        _ => $"{days} Days"
    };

    private static readonly (string[] Allergy, string[] Medicines)[] AllergyGroups =
    [
        (["penicillin"], ["penicillin", "amoxicillin", "amoxycillin", "ampicillin", "cloxacillin", "flucloxacillin", "amoxiclav", "co-amoxiclav", "clavulan", "piperacillin", "benzathine", "phenoxymethyl"]),
        (["sulfa", "sulpha", "sulfonamide"], ["sulfamethoxazole", "cotrimoxazole", "co-trimoxazole", "sulfasalazine", "sulfadiazine"]),
        (["nsaid", "aspirin"], ["aspirin", "acetylsalicylic", "ibuprofen", "diclofenac", "naproxen", "ketorolac", "aceclofenac", "etoricoxib", "celecoxib", "mefenamic", "indomethacin", "piroxicam"]),
        (["cephalosporin"], ["cef"]),
        (["quinolone"], ["floxacin"]),
        (["macrolide"], ["thromycin"])
    ];

    /// <summary>The word of the patient's allergy note that matches this medicine (its name, generic or class), or null.</summary>
    public static string? AllergyConflict(string? allergies, string? medicineName, string? genericName)
    {
        if (string.IsNullOrWhiteSpace(allergies)) return null;
        var med = $"{medicineName} {genericName}".ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(med)) return null;
        var words = allergies.ToLowerInvariant()
            .Split([',', ';', '/', ' ', '\n', '(', ')', '.'], StringSplitOptions.RemoveEmptyEntries)
            .Where(w => w.Length >= 4 && w is not "allergy" and not "allergic" and not "drug" and not "drugs" and not "none" and not "known")
            .ToList();
        foreach (var word in words)
        {
            if (med.Contains(word, StringComparison.Ordinal)) return word;
            foreach (var (allergy, medicines) in AllergyGroups)
                if (allergy.Any(a => word.StartsWith(a, StringComparison.Ordinal)) && medicines.Any(m => med.Contains(m, StringComparison.Ordinal)))
                    return word;
        }
        return null;
    }
}
