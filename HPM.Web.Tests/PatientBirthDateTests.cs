using HPM.Web.Services;

namespace HPM.Web.Tests;

public class PatientBirthDateTests
{
    [Theory]
    [InlineData("2025-01-31", "2025-03-01", 0, 1, 1)]
    [InlineData("2024-02-29", "2025-02-28", 1, 0, 0)]
    [InlineData("2024-02-29", "2025-03-01", 1, 0, 1)]
    [InlineData("2025-12-31", "2026-01-01", 0, 0, 1)]
    [InlineData("2000-12-06", "2026-12-06", 26, 0, 0)]
    [InlineData("2026-12-06", "2026-12-06", 0, 0, 0)]
    public void Calendar_age_handles_month_ends_leap_birthdays_and_newborns(string birth, string today, int years, int months, int days)
    {
        Assert.Equal((years, months, days), PatientBirthDate.CalculateAge(DateTime.Parse(birth), DateTime.Parse(today)));
    }

    [Theory]
    [InlineData("2000-12-06", "2026-12-08", "26Y")]
    [InlineData("2026-06-01", "2026-12-08", "6M")]
    [InlineData("2026-11-26", "2026-12-08", "12D")]
    [InlineData("2026-12-09", "2026-12-08", "0D")]
    public void Compact_age_uses_the_largest_non_zero_unit(string birth, string today, string expected)
    {
        Assert.Equal(expected, PatientBirthDate.FormatCompactAge(DateTime.Parse(birth), DateTime.Parse(today)));
    }

    [Theory]
    [InlineData("35", 35, 'Y')]
    [InlineData("35Y", 35, 'Y')]
    [InlineData(" 30 Y ", 30, 'Y')]
    [InlineData("6 months", 6, 'M')]
    [InlineData("12d", 12, 'D')]
    public void Typed_age_is_parsed_with_years_as_default_unit(string text, int value, char unit)
    {
        Assert.True(PatientBirthDate.TryParseAge(text, out var v, out var u));
        Assert.Equal((value, unit), (v, u));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("2Y 3M")]
    [InlineData("1234")]
    public void Unreadable_age_is_rejected(string? text)
    {
        Assert.False(PatientBirthDate.TryParseAge(text, out _, out _));
    }

    [Theory]
    [InlineData(0, 'Y', false)]
    [InlineData(131, 'Y', false)]
    [InlineData(35, 'Y', true)]
    [InlineData(0, 'D', true)]
    [InlineData(366, 'D', false)]
    [InlineData(5, 'X', false)]
    public void Age_range_is_checked_per_unit(int value, char unit, bool valid)
    {
        Assert.Equal(valid, PatientBirthDate.ValidateAge(value, unit) is null);
    }

    [Fact]
    public void Future_birth_date_is_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => PatientBirthDate.CalculateAge(new(2026, 12, 7), new(2026, 12, 6)));
    }
}
