namespace HPM.Web.Services;

public static class PatientBirthDate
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
}
