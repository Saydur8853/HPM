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

    [Fact]
    public void Future_birth_date_is_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => PatientBirthDate.CalculateAge(new(2026, 12, 7), new(2026, 12, 6)));
    }
}
