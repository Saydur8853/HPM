using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace HPM.Web.Data;

/// <summary>One part of a test's price, e.g. CBC 400 of "CBC, ESR" 600.</summary>
public sealed record PricePart(string Name, decimal Amount);

/// <summary>
/// How a combined test's price is made up, shown on the bill and receipt under the test: "CBC, ESR 600 (CBC 400 + ESR 200)".
/// The test stays one test for the lab; this only explains its price. Stored on the test as JSON <c>[{"n":"CBC","a":400}]</c>.
/// </summary>
public static class TestPriceBreakdown
{
    public const int MaxLength = 400;
    public const int MaxParts = 10;
    public const int MaxNameLength = 40;

    private sealed record Row([property: JsonPropertyName("n")] string? Name, [property: JsonPropertyName("a")] decimal Amount);

    public static List<PricePart> Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            return (JsonSerializer.Deserialize<List<Row>>(json) ?? [])
                .Where(r => !string.IsNullOrWhiteSpace(r.Name) && r.Amount >= 0)
                .Select(r => new PricePart(r.Name!.Trim(), r.Amount))
                .ToList();
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>The parts to store, or null when fewer than two (one part explains nothing).</summary>
    public static string? Format(IEnumerable<PricePart> parts)
    {
        var rows = parts.Where(p => !string.IsNullOrWhiteSpace(p.Name) && p.Amount >= 0)
            .Select(p => new Row(p.Name.Trim()[..Math.Min(p.Name.Trim().Length, MaxNameLength)], Math.Round(p.Amount, 2)))
            .Take(MaxParts).ToList();
        if (rows.Count < 2) return null;
        var json = JsonSerializer.Serialize(rows);
        return json.Length <= MaxLength ? json : throw new InvalidOperationException("The price breakdown is too long.");
    }

    public static string Amount(decimal amount) =>
        amount == decimal.Truncate(amount) ? amount.ToString("#,0", CultureInfo.InvariantCulture) : amount.ToString("#,0.00", CultureInfo.InvariantCulture);

    /// <summary>"CBC 400 + ESR 200".</summary>
    public static string Text(IEnumerable<PricePart> parts) => string.Join(" + ", parts.Select(p => $"{p.Name} {Amount(p.Amount)}"));

    /// <summary>
    /// The breakdown to print under a bill line, or null. Shown only when the parts add up to the line's rate, so a
    /// rate changed at the counter (or since the bill) never prints parts that do not match it.
    /// </summary>
    public static string? ForLine(string? json, decimal rate) => PartsForLine(json, rate) is { } parts ? Text(parts) : null;

    /// <summary>The bill's Rate cell for a line: "(400 + 200)" for "CBC, ESR" 600, or null; same rule as <see cref="ForLine"/>.</summary>
    public static string? RateText(string? json, decimal rate) =>
        PartsForLine(json, rate) is { } parts ? "(" + string.Join(" + ", parts.Select(p => Amount(p.Amount))) + ")" : null;

    /// <summary>The parts to list under a bill line (one line each, like a package), or null; same rule as <see cref="ForLine"/>.</summary>
    public static List<PricePart>? PartsForLine(string? json, decimal rate)
    {
        var parts = Parse(json);
        return parts.Count >= 2 && parts.Sum(p => p.Amount) == rate ? parts : null;
    }
}
