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

    /// <summary>
    /// Tells one prescribed medicine from another: a pharmacy medicine by its ID, one written by name (not in the list)
    /// by a negative number made from the name, so the same name groups its তারপর steps.
    /// </summary>
    public static long LineKey(int? serviceId, string? medicineName) =>
        serviceId is { } id ? id : -1L - (uint)StringComparer.OrdinalIgnoreCase.GetHashCode((medicineName ?? string.Empty).Trim());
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

    // ---------------------------------------------------------------------------------------------
    // How a line reads on the Rx: "Tab: Amdocal 5mg (Amlodipine)" and "শিরায় (IV) — ১ + ০ + ১ — ৩ দিন".
    // ---------------------------------------------------------------------------------------------

    /// <summary>The short form written before a medicine's name, and the words of a type or name that mean it. Order matters: the first match wins.</summary>
    private static readonly (string Short, string[] Words)[] Forms =
    [
        ("Inj", ["injection", "inj", "vial", "ampoule", "amp", "infusion", "iv"]),
        ("Supp", ["suppository", "suppositories", "supp"]),
        ("Susp", ["suspension", "susp"]),
        ("Syp", ["syrup", "syp", "elixir"]),
        ("Drop", ["drops", "drop"]),
        ("Oint", ["ointment", "oint"]),
        ("Cream", ["cream"]),
        ("Gel", ["gel"]),
        ("Inh", ["inhaler", "inh", "rotacap", "rotacaps", "respules", "nebuliser", "nebulizer", "evohaler", "accuhaler"]),
        ("Spray", ["spray"]),
        ("Sachet", ["sachet", "powder"]),
        ("Cap", ["capsule", "capsules", "cap", "caps"]),
        ("Tab", ["tablet", "tablets", "tab", "tabs"])
    ];

    private static readonly System.Text.RegularExpressions.Regex Words = new(@"[A-Za-z]+", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>"Tab", "Cap", "Inj", "Syp"... from the medicine's type, or failing that from its name; null when neither says.</summary>
    public static string? FormShort(string? typeName, string? medicineName = null)
    {
        foreach (var source in new[] { typeName, medicineName })
        {
            if (string.IsNullOrWhiteSpace(source)) continue;
            var tokens = Words.Matches(source).Select(m => m.Value.ToLowerInvariant()).ToHashSet();
            foreach (var (shortName, words) in Forms)
                if (words.Any(tokens.Contains)) return shortName;
        }
        return null;
    }

    private static readonly string FormWordPattern = string.Join("|", Forms.SelectMany(f => f.Words).Where(w => w.Length > 2).OrderByDescending(w => w.Length));
    private static readonly System.Text.RegularExpressions.Regex TrailingForm = new($@"(\s+({FormWordPattern})\.?)+\s*$", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);
    private static readonly System.Text.RegularExpressions.Regex LeadingForm = new(@"^\s*(tab|tabs|cap|caps|inj|syp|susp|supp|oint)\.?\s*[:\-]?\s+", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>The name without the form words around it: "Amdocal 5mg Tablet" and "Tab. Amdocal 5mg" both read "Amdocal 5mg".</summary>
    public static string DisplayName(string? medicineName)
    {
        var name = (medicineName ?? "").Trim();
        var cut = LeadingForm.Replace(TrailingForm.Replace(name, ""), "").Trim();
        return cut.Length > 0 ? cut : name;
    }

    /// <summary>"Tab: Amdocal 5mg": the form, a colon and the name (just the name when the form is not known).</summary>
    public static string RxTitle(string? medicineName, string? typeName) =>
        FormShort(typeName, medicineName) is { } form ? $"{form}: {DisplayName(medicineName)}" : DisplayName(medicineName);

    /// <summary>A way of giving a medicine: its stored code, the label on the choice, and how it prints.</summary>
    public sealed record RouteOption(string Code, string Label, string Print);

    public static readonly RouteOption[] Routes =
    [
        new("IV", "শিরায় (IV)", "শিরায় (IV)"),
        new("IM", "মাংসপেশিতে (IM)", "মাংসপেশিতে (IM)"),
        new("SC", "চামড়ার নিচে (SC)", "চামড়ার নিচে (SC)"),
        new("Rectal", "পায়ুপথে", "পায়ুপথে"),
        new("Eye", "চোখে", "চোখে"),
        new("Ear", "কানে", "কানে"),
        new("Nose", "নাকে", "নাকে"),
        new("Topical", "আক্রান্ত স্থানে লাগাবেন", "আক্রান্ত স্থানে লাগাবেন"),
        new("Inhale", "মুখে টেনে নেবেন", "মুখে টেনে নেবেন"),
        new("Oral", "মুখে", "মুখে")
    ];

    private static RouteOption[] Pick(params string[] codes) => codes.Select(c => Routes.First(r => r.Code == c)).ToArray();

    /// <summary>The ways this form can be given; empty for tablets, capsules and syrups, which go by mouth.</summary>
    public static IReadOnlyList<RouteOption> RoutesFor(string? form) => form switch
    {
        "Inj" => Pick("IV", "IM", "SC"),
        "Supp" => Pick("Rectal"),
        "Drop" => Pick("Eye", "Ear", "Nose"),
        "Oint" or "Cream" or "Gel" => Pick("Topical"),
        "Inh" => Pick("Inhale"),
        "Spray" => Pick("Nose", "Topical"),
        _ => []
    };

    /// <summary>The route chosen without asking when the form has only one (a suppository goes পায়ুপথে).</summary>
    public static string? DefaultRoute(string? form) => RoutesFor(form) is { Count: 1 } only ? only[0].Code : null;

    /// <summary>How a route prints; null for none or by mouth, which is not written.</summary>
    public static string? RoutePrint(string? code) =>
        string.IsNullOrWhiteSpace(code) || code == "Oral" ? null : Routes.FirstOrDefault(r => r.Code == code)?.Print ?? code;

    /// <summary>Dose suggestions that fit the form: spoons for a syrup, drops for a drop, puffs for an inhaler.</summary>
    public static IReadOnlyList<(string Label, string Pattern)> DosePresetsFor(string? form) => form switch
    {
        "Syp" or "Susp" => [("১ চামচ × ৩ বার", "1 চামচ × 3 বার"), ("২ চামচ × ৩ বার", "2 চামচ × 3 বার"), ("½ চামচ × ৩ বার", "½ চামচ × 3 বার"), ("১ চামচ × ২ বার", "1 চামচ × 2 বার"), ("PRN (প্রয়োজনে)", PrnPattern)],
        "Drop" => [("১ ফোঁটা × ৩ বার", "1 ফোঁটা × 3 বার"), ("২ ফোঁটা × ৩ বার", "2 ফোঁটা × 3 বার"), ("২ ফোঁটা × ৪ বার", "2 ফোঁটা × 4 বার"), ("PRN (প্রয়োজনে)", PrnPattern)],
        "Oint" or "Cream" or "Gel" => [("দিনে ২ বার", "দিনে 2 বার"), ("দিনে ৩ বার", "দিনে 3 বার"), ("রাতে ১ বার", "রাতে 1 বার"), ("PRN (প্রয়োজনে)", PrnPattern)],
        "Inh" => [("২ puff × ২ বার", "2 puff × 2 বার"), ("১ puff × ২ বার", "1 puff × 2 বার"), ("PRN (প্রয়োজনে)", PrnPattern)],
        "Inj" => [("1 + 0 + 1", "1 + 0 + 1"), ("1 + 1 + 1", "1 + 1 + 1"), ("1 + 0 + 0", "1 + 0 + 0"), ("এখনই ১টি (Stat)", "1 (Stat)"), ("PRN (প্রয়োজনে)", PrnPattern)],
        _ => [("1 + 0 + 1", "1 + 0 + 1"), ("1 + 1 + 1", "1 + 1 + 1"), ("1 + 0 + 0", "1 + 0 + 0"), ("0 + 0 + 1", "0 + 0 + 1"), ("0 + 1 + 0", "0 + 1 + 0"),
              ("2 + 0 + 2", "2 + 0 + 2"), ("1 + 1 + 1 + 1", "1 + 1 + 1 + 1"), ("½ + 0 + ½", "½ + 0 + ½"), ("PRN (প্রয়োজনে)", PrnPattern)]
    };

    /// <summary>Latin digits written as Bangla: "1 + 0 + 1" reads "১ + ০ + ১".</summary>
    public static string ToBanglaDigits(string text)
    {
        var chars = text.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
            if (chars[i] >= '0' && chars[i] <= '9') chars[i] = (char)('০' + (chars[i] - '0'));
        return new string(chars);
    }

    /// <summary>The dose as it prints: "১ + ০ + ১", or "প্রয়োজনে" for as needed.</summary>
    public static string? DoseBn(string? pattern) =>
        string.IsNullOrWhiteSpace(pattern) ? null : IsPrn(pattern) ? "প্রয়োজনে" : ToBanglaDigits(pattern.Trim());

    /// <summary>The duration as it prints: "৭ দিন", "চলবে" for continue, nothing when not set.</summary>
    public static string? DurationBn(int? days) => days switch
    {
        null => null,
        ContinueDays => "চলবে",
        _ => $"{ToBanglaDigits(days.Value.ToString(System.Globalization.CultureInfo.InvariantCulture))} দিন"
    };

    private static readonly System.Text.RegularExpressions.Regex BanglaInBrackets = new(@"\(([^()]*[\u0980-\u09FF][^()]*)\)", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>The timing as it prints: the Bangla in brackets when there is some ("After meal (ভরা পেটে)" reads "ভরা পেটে"), else as written.</summary>
    public static string? InstructionBn(string? instruction)
    {
        if (string.IsNullOrWhiteSpace(instruction)) return null;
        var m = BanglaInBrackets.Match(instruction);
        return m.Success ? m.Groups[1].Value.Trim() : instruction.Trim();
    }

    /// <summary>The second line of a medicine: "শিরায় (IV) — ১ + ০ + ১ — ভরা পেটে — ৭ দিন".</summary>
    public static string LineBn(string? route, string? pattern, string? instruction, int? days) =>
        string.Join(" — ", new[] { RoutePrint(route), DoseBn(pattern), InstructionBn(instruction), IsPrn(pattern) ? null : DurationBn(days) }
            .Where(x => !string.IsNullOrWhiteSpace(x)));
}
