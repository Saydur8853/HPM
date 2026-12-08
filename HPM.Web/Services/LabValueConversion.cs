using System.Globalization;
using System.Text;

namespace HPM.Web.Services;

/// <summary>Turns an analyzer value into the report's unit and number style (e.g. 4.12 10^3/uL → 4,120 /Cmm).</summary>
public static class LabValueConversion
{
    public static readonly string[] Formats = ["", "0", "0.0", "0.00", "0.000", "00", "#,##0", "#,##,##0"];

    public static bool IsConfigured(decimal factor, string? format, string? reportUnit) =>
        factor != 1m || !string.IsNullOrWhiteSpace(format) || !string.IsNullOrWhiteSpace(reportUnit);

    /// <summary>Returns false when a conversion is configured but the analyzer value is not a plain number.</summary>
    public static bool TryConvert(string raw, decimal factor, string? format, out string value)
    {
        value = raw;
        if (factor == 1m && string.IsNullOrWhiteSpace(format)) return true;
        if (!decimal.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number)) return false;
        number *= factor;
        value = (format ?? "").Trim() switch
        {
            "0" or "00" or "#,##0" or "#,##,##0" when Math.Round(number, 0, MidpointRounding.AwayFromZero) is var whole => format!.Trim() switch
            {
                "00" => whole.ToString("00", CultureInfo.InvariantCulture),
                "#,##0" => whole.ToString("#,##0", CultureInfo.InvariantCulture),
                "#,##,##0" => IndianGrouping(whole),
                _ => whole.ToString("0", CultureInfo.InvariantCulture)
            },
            "0.0" => Math.Round(number, 1, MidpointRounding.AwayFromZero).ToString("0.0", CultureInfo.InvariantCulture),
            "0.00" => Math.Round(number, 2, MidpointRounding.AwayFromZero).ToString("0.00", CultureInfo.InvariantCulture),
            "0.000" => Math.Round(number, 3, MidpointRounding.AwayFromZero).ToString("0.000", CultureInfo.InvariantCulture),
            "" => number.ToString("0.############", CultureInfo.InvariantCulture),
            var other => throw new InvalidOperationException($"Unknown report number format '{other}'.")
        };
        return true;
    }

    // 352000 → 3,52,000 (lakh grouping used on Bangladeshi reports).
    private static string IndianGrouping(decimal whole)
    {
        var digits = Math.Abs(whole).ToString("0", CultureInfo.InvariantCulture);
        if (digits.Length <= 3) return (whole < 0 ? "-" : "") + digits;
        var sb = new StringBuilder(digits[^3..]);
        var rest = digits[..^3];
        while (rest.Length > 2) { sb.Insert(0, rest[^2..] + ","); rest = rest[..^2]; }
        sb.Insert(0, rest + ",");
        return (whole < 0 ? "-" : "") + sb;
    }
}
