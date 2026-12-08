using System.Text.RegularExpressions;

namespace HPM.Web.Services;

public static partial class PatientBirthDate
{
    public static (int Years, int Months, int Days) CalculateAge(DateTime birthDate, DateTime asOf)
    {
        birthDate = birthDate.Date;
        asOf = asOf.Date;
        if (birthDate > asOf) throw new ArgumentOutOfRangeException(nameof(birthDate), "Date of birth cannot be in the future.");
        var years = asOf.Year - birthDate.Year;
        if (birthDate.AddYears(years) > asOf) years--;
        var anniversary = birthDate.AddYears(years);
        var months = (asOf.Year - anniversary.Year) * 12 + asOf.Month - anniversary.Month;
        if (anniversary.AddMonths(months) > asOf) months--;
        return (years, months, (asOf - anniversary.AddMonths(months)).Days);
    }

    /// <summary>Short age as stored on bills: "35Y", "6M" or "12D" (largest non-zero unit).</summary>
    public static string FormatCompactAge(DateTime birthDate, DateTime asOf)
    {
        if (birthDate.Date > asOf.Date) return "0D";
        var (years, months, days) = CalculateAge(birthDate, asOf);
        if (years > 0) return $"{years}Y";
        if (months > 0) return $"{months}M";
        return $"{days}D";
    }

    /// <summary>Reads a typed age such as "35", "35Y", "6 M", "12 days". Unit defaults to years.</summary>
    public static bool TryParseAge(string? text, out int value, out char unit)
    {
        value = 0;
        unit = 'Y';
        if (string.IsNullOrWhiteSpace(text)) return false;
        var match = AgePattern().Match(text);
        if (!match.Success || !int.TryParse(match.Groups[1].Value, out value)) return false;
        if (match.Groups[2].Success) unit = char.ToUpperInvariant(match.Groups[2].Value[0]);
        return true;
    }

    /// <summary>Checks a typed age is a usable patient age; returns an error message or null.</summary>
    public static string? ValidateAge(int value, char unit) => unit switch
    {
        'Y' when value is < 1 or > 130 => "Age in years must be 1-130. For a baby use months (M) or days (D).",
        'M' when value is < 1 or > 120 => "Age in months must be 1-120.",
        'D' when value is < 0 or > 365 => "Age in days must be 0-365.",
        'Y' or 'M' or 'D' => null,
        _ => "Age unit must be Y, M or D."
    };

    [GeneratedRegex(@"^\s*(\d{1,3})\s*(y|yr|yrs|year|years|m|mo|month|months|d|day|days)?\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AgePattern();
}
