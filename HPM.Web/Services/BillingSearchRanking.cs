namespace HPM.Web.Services;

// Orders test / package search results the way staff type them:
// exact code or name first, then names that start with the text, then names with a word that starts with it,
// then anything that only contains it. Several words match in any order ("esr cbc" finds "CBC, ESR").
public static class BillingSearchRanking
{
    public const int NoMatch = -1;

    public static int Rank(string? name, string? code, string? id, string query)
    {
        var text = query.Trim();
        if (text.Length == 0) return NoMatch;
        name = name?.Trim() ?? "";
        code = code?.Trim() ?? "";
        var codeNumber = CodeNumber(code);

        if (Equal(code, text) || Equal(id, text) || (codeNumber.Length > 0 && codeNumber == text)) return 0;
        if (Equal(name, text)) return 1;
        if (StartsWith(code, text) || (codeNumber.Length > 0 && codeNumber.StartsWith(text, StringComparison.Ordinal))) return 2;
        if (StartsWith(name, text)) return 3;

        var tokens = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var words = Words(name);
        if (tokens.All(token => words.Any(word => StartsWith(word, token)))) return 4;
        if (name.Contains(text, StringComparison.OrdinalIgnoreCase)) return 5;
        if (tokens.All(token => name.Contains(token, StringComparison.OrdinalIgnoreCase))) return 6;
        if (code.Contains(text, StringComparison.OrdinalIgnoreCase) || (id?.Contains(text, StringComparison.Ordinal) ?? false)) return 7;
        return NoMatch;
    }

    private static bool Equal(string? a, string b) => string.Equals(a?.Trim(), b, StringComparison.OrdinalIgnoreCase);
    private static bool StartsWith(string a, string b) => a.StartsWith(b, StringComparison.OrdinalIgnoreCase);

    // "PAT-1612" -> "1612", so typing the number alone finds the test.
    private static string CodeNumber(string code)
    {
        var dash = code.LastIndexOf('-');
        var tail = dash >= 0 ? code[(dash + 1)..] : "";
        return tail.Length > 0 && tail.All(char.IsDigit) ? tail : "";
    }

    private static string[] Words(string name) =>
        name.Split(name.Where(ch => !char.IsLetterOrDigit(ch)).Distinct().ToArray(), StringSplitOptions.RemoveEmptyEntries);
}
