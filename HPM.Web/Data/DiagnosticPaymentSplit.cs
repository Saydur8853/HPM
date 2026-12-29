using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using HPM.Web.Data.Entities;

namespace HPM.Web.Data;

/// <summary>One part of the money taken with a diagnostic bill: e.g. Card 5,000 (Ref 1234).</summary>
public sealed record PaymentPart(string Method, string? Ref, decimal Amount);

/// <summary>
/// A diagnostic bill paid with more than one method at the counter (e.g. Card 5,000 + Cash 2,080 on 7,080).
/// The parts are kept as JSON in Cash_Memo_DInvestigation.Payment_Split; PaymentMethod / PaymentRef keep the
/// first part so older readers still see a method. Null split: the whole bill-time payment is PaymentMethod.
/// Money collected later (due receipts) is never part of the split.
/// </summary>
public static class DiagnosticPaymentSplit
{
    public const int MaxLength = 400;

    private sealed record Row(
        [property: JsonPropertyName("m")] string? Method,
        [property: JsonPropertyName("r")] string? Ref,
        [property: JsonPropertyName("a")] decimal Amount);

    private static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    /// <summary>Two or more parts as stored text; fewer than two parts: null (an ordinary one-method bill).</summary>
    public static string? Format(IReadOnlyList<PaymentPart> parts)
    {
        var clean = Normalize(parts);
        if (clean.Count < 2) return null;
        var text = JsonSerializer.Serialize(clean.Select(p => new Row(p.Method, p.Ref, p.Amount)), Json);
        if (text.Length > MaxLength) throw new InvalidOperationException("Too many payment methods on one bill.");
        return text;
    }

    /// <summary>The stored parts; empty when there is no split or the text cannot be read.</summary>
    public static List<PaymentPart> Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        try
        {
            var rows = JsonSerializer.Deserialize<List<Row>>(text, Json) ?? [];
            return Normalize(rows.Select(r => new PaymentPart(r.Method ?? "", r.Ref, r.Amount)).ToList());
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>
    /// Trimmed parts with an amount above zero; a blank method is Cash, cash has no reference, and the same
    /// method twice becomes one part (its references joined).
    /// </summary>
    public static List<PaymentPart> Normalize(IEnumerable<PaymentPart> parts)
    {
        var result = new List<PaymentPart>();
        foreach (var p in parts)
        {
            if (p.Amount <= 0) continue;
            var method = string.IsNullOrWhiteSpace(p.Method) ? PharmacyPaymentMethod.Cash : p.Method.Trim();
            var reference = AccountingSetup.IsCashMethod(method) || string.IsNullOrWhiteSpace(p.Ref) ? null : p.Ref.Trim();
            var at = result.FindIndex(x => string.Equals(x.Method, method, StringComparison.OrdinalIgnoreCase));
            if (at < 0) { result.Add(new PaymentPart(method, reference, p.Amount)); continue; }
            var old = result[at];
            var joined = string.Join(", ", new[] { old.Ref, reference }.Where(x => !string.IsNullOrEmpty(x)).Distinct());
            result[at] = old with { Ref = joined.Length == 0 ? null : joined, Amount = old.Amount + p.Amount };
        }
        return result;
    }

    /// <summary>
    /// How the money taken with the bill (<paramref name="billPaid"/>) was paid: the split when it is set and adds
    /// up to it, otherwise all of it by the memo's one method.
    /// </summary>
    public static List<PaymentPart> BillParts(string? method, string? reference, string? split, decimal billPaid)
    {
        if (billPaid <= 0) return [];
        var parts = Parse(split);
        if (parts.Count >= 2 && parts.Sum(p => p.Amount) == billPaid) return parts;
        var one = string.IsNullOrWhiteSpace(method) ? PharmacyPaymentMethod.Cash : method.Trim();
        return [new PaymentPart(one, AccountingSetup.IsCashMethod(one) || string.IsNullOrWhiteSpace(reference) ? null : reference.Trim(), billPaid)];
    }

    public static List<PaymentPart> BillParts(CashMemoDInvestigation memo, decimal billPaid) =>
        BillParts(memo.PaymentMethod, memo.PaymentRef, memo.PaymentSplit, billPaid);

    /// <summary>The cash part of the bill-time payment.</summary>
    public static decimal CashPart(IEnumerable<PaymentPart> parts) =>
        parts.Where(p => AccountingSetup.IsCashMethod(p.Method)).Sum(p => p.Amount);

    /// <summary>"Card + Cash".</summary>
    public static string MethodLabel(IReadOnlyList<PaymentPart> parts, string fallback = PharmacyPaymentMethod.Cash) =>
        parts.Count == 0 ? fallback : string.Join(" + ", parts.Select(p => p.Method));

    /// <summary>Voucher narration tail: " via Card 5,000.00 (Ref: 12) + Cash 2,080.00"; one cash part: "".</summary>
    public static string Narration(IReadOnlyList<PaymentPart> parts)
    {
        if (parts.Count == 0) return "";
        if (parts.Count == 1)
        {
            var p = parts[0];
            return AccountingSetup.IsCashMethod(p.Method) ? "" : $" via {p.Method}{(p.Ref == null ? "" : $" (Ref: {p.Ref})")}";
        }
        return " via " + string.Join(" + ", parts.Select(p =>
            $"{p.Method} {p.Amount.ToString("N2", CultureInfo.InvariantCulture)}{(p.Ref == null ? "" : $" (Ref: {p.Ref})")}"));
    }
}
