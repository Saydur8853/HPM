using HPM.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace HPM.Web.Services;

/// <summary>Which prescription box a suggestion is for.</summary>
public enum RxSuggestField { Complaints, Diagnosis, Investigations, Advice }

/// <summary>One line offered while writing; Source 0 = the doctor's own, 1 = other doctors here, 2 = the common list or the test list.</summary>
public sealed record RxSuggestion(string Text, int Count, int Source);

/// <summary>
/// Lines a doctor can pick instead of typing in C/C, Dx, Ix and Advice: their own earlier lines first (most used on top),
/// then what other doctors here wrote, then a common list (Ix: the hospital's own test names).
/// </summary>
public sealed class RxSuggestionSet
{
    public Dictionary<RxSuggestField, List<RxSuggestion>> Items { get; } = new()
    {
        [RxSuggestField.Complaints] = [],
        [RxSuggestField.Diagnosis] = [],
        [RxSuggestField.Investigations] = [],
        [RxSuggestField.Advice] = []
    };

    public IReadOnlyList<RxSuggestion> For(RxSuggestField field) => Items[field];

    /// <summary>The doctor's most written lines, for one-click buttons under the box.</summary>
    public IReadOnlyList<string> Favourites(RxSuggestField field, int take = 8) =>
        Items[field].Where(x => x.Source == 0).OrderByDescending(x => x.Count).Take(take).Select(x => x.Text).ToList();
}

public static class ClinicalSuggestions
{
    public static readonly IReadOnlyList<string> CommonComplaints =
    [
        "Fever", "Fever for 3 days", "Fever with chills", "Cough", "Dry cough", "Productive cough", "Cold and running nose",
        "Sore throat", "Headache", "Body ache", "Weakness", "Dizziness", "Shortness of breath", "Chest pain", "Palpitation",
        "Abdominal pain", "Upper abdominal pain", "Burning sensation in chest", "Nausea", "Vomiting", "Loose motion", "Constipation",
        "Loss of appetite", "Weight loss", "Joint pain", "Back pain", "Neck pain", "Knee pain", "Itching", "Skin rash",
        "Burning micturition", "Frequent urination", "Swelling of legs", "Sleeplessness", "Anxiety", "Numbness of hands and feet",
        "Blurred vision", "Ear pain", "Toothache", "Irregular menstruation", "Lower abdominal pain", "High blood pressure", "High blood sugar"
    ];

    public static readonly IReadOnlyList<string> CommonDiagnoses =
    [
        "Viral fever", "Enteric fever (Typhoid)", "Dengue fever", "URTI", "LRTI", "Pneumonia", "Bronchial asthma", "COPD",
        "Allergic rhinitis", "Acute pharyngitis", "Tonsillitis", "Sinusitis", "Acid peptic disease", "Gastritis", "GERD", "IBS",
        "Acute gastroenteritis", "Amoebic dysentery", "Type 2 DM", "Type 1 DM", "HTN (Hypertension)", "IHD", "Dyslipidemia",
        "Hypothyroidism", "Hyperthyroidism", "Iron deficiency anaemia", "UTI", "Renal stone", "CKD", "Fatty liver",
        "Chronic hepatitis B", "Migraine", "Tension type headache", "Vertigo", "Osteoarthritis", "Rheumatoid arthritis",
        "Low back pain", "Cervical spondylosis", "Frozen shoulder", "Vitamin D deficiency", "Scabies", "Fungal infection",
        "Urticaria", "Eczema", "Anxiety disorder", "Depression", "Insomnia"
    ];

    public static readonly IReadOnlyList<string> CommonAdvice =
    [
        "Drink plenty of water", "Take rest", "Take light and easily digestible food", "Avoid oily and spicy food",
        "Avoid cold drinks and ice", "Take medicines regularly", "Do not take any medicine without advice",
        "Walk 30 minutes daily", "Reduce salt intake", "Avoid sugar and sweets", "Stop smoking", "Maintain healthy body weight",
        "Check blood pressure regularly", "Check blood sugar regularly", "Sponge the body with normal water if fever is high",
        "Gargle with warm salt water", "Steam inhalation twice daily", "Keep the wound clean and dry",
        "Review after 3 days", "Review after 7 days", "Review after 7 days with reports", "Review after 1 month",
        "Come immediately if the condition worsens"
    ];

    /// <summary>How many recent prescriptions to learn from.</summary>
    private const int HistoryTake = 3000;

    public static async Task<RxSuggestionSet> LoadAsync(HpmDbContext db, int doctorId, IEnumerable<string> testNames)
    {
        var recent = await db.Prescriptions.AsNoTracking()
            .OrderByDescending(x => x.ID)
            .Take(HistoryTake)
            .Select(x => new HistoryRow(x.ReferredBy, x.Complain, x.Diagnosis, x.Investigation, x.Remark))
            .ToListAsync();

        var set = new RxSuggestionSet();
        void Fill(RxSuggestField field, Func<string?, IEnumerable<string>> split, Func<HistoryRow, string?> pick, IEnumerable<string> common)
        {
            var own = new Dictionary<string, (string Text, int Count)>(StringComparer.OrdinalIgnoreCase);
            var others = new Dictionary<string, (string Text, int Count)>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in recent)
            {
                var target = doctorId > 0 && row.ReferredBy == doctorId ? own : others;
                foreach (var line in split(pick(row)))
                    // Keep the neater spelling when the same line was written in different cases ("Fever" over "fever").
                    target[line] = target.TryGetValue(line, out var c) ? (Neater(c.Text, line), c.Count + 1) : (line, 1);
            }
            var list = set.Items[field];
            list.AddRange(own.Values.Select(x => new RxSuggestion(x.Text, x.Count, 0)));
            list.AddRange(others.Values.Where(x => !own.ContainsKey(x.Text)).Select(x => new RxSuggestion(x.Text, x.Count, 1)));
            var seen = new HashSet<string>(list.Select(x => x.Text), StringComparer.OrdinalIgnoreCase);
            list.AddRange(common.Where(seen.Add).Select(x => new RxSuggestion(x, 0, 2)));
        }

        Fill(RxSuggestField.Complaints, SplitShortLines, r => r.Complain, CommonComplaints);
        Fill(RxSuggestField.Diagnosis, SplitShortLines, r => r.Diagnosis, CommonDiagnoses);
        Fill(RxSuggestField.Investigations, SplitShortLines, r => r.Investigation,
            testNames.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct(StringComparer.OrdinalIgnoreCase));
        Fill(RxSuggestField.Advice, SplitAdviceLines, r => r.Remark, CommonAdvice);
        return set;
    }

    private static string Neater(string a, string b) => char.IsLower(a[0]) && char.IsUpper(b[0]) ? b : a;

    private sealed record HistoryRow(int? ReferredBy, string? Complain, string? Diagnosis, string? Investigation, string? Remark);

    /// <summary>C/C, Dx and Ix: one item per line or comma.</summary>
    public static IEnumerable<string> SplitShortLines(string? text) => Clean(text, ['\n', '\r', ',', ';']);

    /// <summary>Advice: one item per line (an advice may itself contain commas).</summary>
    public static IEnumerable<string> SplitAdviceLines(string? text) => Clean(text, ['\n', '\r']);

    private static IEnumerable<string> Clean(string? text, char[] separators)
    {
        if (string.IsNullOrWhiteSpace(text)) yield break;
        foreach (var part in text.Replace("\\n", "\n").Split(separators, StringSplitOptions.RemoveEmptyEntries))
        {
            var line = string.Join(' ', part.Trim().TrimStart('•', '-', '*', '·', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries));
            // Drop a leading "1." / "2)" numbering.
            var i = 0;
            while (i < line.Length && char.IsDigit(line[i])) i++;
            if (i > 0 && i < line.Length && (line[i] == '.' || line[i] == ')')) line = line[(i + 1)..].Trim();
            if (line.Length is >= 2 and <= 120) yield return line;
        }
    }

    /// <summary>
    /// The lines that match what is being typed: those starting with it first, then those with a word starting with it,
    /// then any containing it; within each, the doctor's own before others', most used first. Lines already written are left out.
    /// </summary>
    public static List<string> Match(IReadOnlyList<RxSuggestion> items, string typed, IEnumerable<string> alreadyWritten, int take = 8)
    {
        var q = typed.Trim();
        if (q.Length < 1) return [];
        var written = new HashSet<string>(alreadyWritten.Select(x => x.Trim()), StringComparer.OrdinalIgnoreCase);
        return items
            .Where(x => !written.Contains(x.Text) && !string.Equals(x.Text, q, StringComparison.OrdinalIgnoreCase))
            .Select(x => (Item: x, Tier: Tier(x.Text, q)))
            .Where(x => x.Tier < 3)
            .OrderBy(x => x.Tier).ThenBy(x => x.Item.Source).ThenByDescending(x => x.Item.Count).ThenBy(x => x.Item.Text.Length)
            .Take(take)
            .Select(x => x.Item.Text)
            .ToList();
    }

    private static int Tier(string text, string q)
    {
        if (text.StartsWith(q, StringComparison.OrdinalIgnoreCase)) return 0;
        var at = text.IndexOf(q, StringComparison.OrdinalIgnoreCase);
        if (at < 0) return 3;
        return char.IsLetterOrDigit(text[at - 1]) ? 2 : 1;
    }
}
