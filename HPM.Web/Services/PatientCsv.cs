using System.Globalization;
using HPM.Web.Data;
using HPM.Web.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace HPM.Web.Services;

/// <summary>
/// Patient information as a CSV file: the columns, the export rows, and the value clean-up the import uses.
/// The import itself (preview, validation, save) runs in BulkUploadWidget with the "patient" type.
/// </summary>
public static class PatientCsv
{
    public sealed record Column(string Name, bool Required, string Hint, string Example);

    public static readonly Column[] Columns =
    [
        new("PatientID", false, "Blank = new patient (gets the next running ID). An existing ID updates that patient.", ""),
        new("Name", true, "Patient name (max 100)", "Rahim Uddin"),
        new("Sex", true, "Male, Female or Other (M / F / O also work)", "Male"),
        new("DateOfBirth", false, "yyyy-mm-dd", "1990-05-21"),
        new("Age", false, "Used only when DateOfBirth is blank: 35, 35Y, 6M or 12D", ""),
        new("Contact", false, "Mobile number (max 50)", "01712345678"),
        new("BloodGroup", false, "A+, A-, B+, B-, AB+, AB-, O+ or O-", "B+"),
        new("Weight", false, "Max 20 characters", "65 kg"),
        new("Email", false, "Max 50 characters", ""),
        new("Occupation", false, "Max 50 characters", "Business"),
        new("FatherName", false, "Max 100 characters", ""),
        new("MotherName", false, "Max 100 characters", ""),
        new("CareOf", false, "Max 50 characters", ""),
        new("PresentVillage", false, "Present address: village / road (max 200)", "House 12, Road 5"),
        new("PresentPO", false, "Present address: post office (max 100)", ""),
        new("PresentPS", false, "Present address: police station / upazila (max 100)", ""),
        new("PresentDistrict", false, "Present address: district (max 50)", "Dhaka"),
        new("PermanentVillage", false, "Permanent address: village / road (max 200)", ""),
        new("PermanentPO", false, "Permanent address: post office (max 100)", ""),
        new("PermanentPS", false, "Permanent address: police station / upazila (max 100)", ""),
        new("PermanentDistrict", false, "Permanent address: district (max 50)", ""),
        new("RegisteredOn", false, "yyyy-mm-dd. Used only for a new patient; blank = today", ""),
    ];

    public static readonly string[] BloodGroups = ["A+", "A-", "B+", "B-", "AB+", "AB-", "O+", "O-"];

    public static byte[] BuildTemplate() =>
        TabularFileReader.BuildCsv([Columns.Select(c => c.Name), Columns.Select(c => SafeCell(c.Example))]);

    /// <summary>Patients matching the list filter, newest registration first, without photos.</summary>
    public static async Task<byte[]> BuildExportAsync(HpmDbContext db, PatientListFilter? filter, CancellationToken ct = default)
    {
        var patients = await PatientDocumentService.Filter(db.Registrations.AsNoTracking(), filter)
            .OrderByDescending(x => x.TransDate).ThenByDescending(x => x.ID)
            .SelectWithoutPhoto().ToListAsync(ct);
        var today = DateTime.Today;
        var rows = new List<IEnumerable<string>>(patients.Count + 1) { Columns.Select(c => c.Name) };
        rows.AddRange(patients.Select(p => ExportRow(p, today)));
        return TabularFileReader.BuildCsv(rows);
    }

    public static IEnumerable<string> ExportRow(Registration p, DateTime today) => new[]
    {
        p.PatientID, p.Name, p.Sex,
        p.DateOfBirth?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "",
        p.DateOfBirth is { } dob ? PatientBirthDate.FormatCompactAge(dob, today) : "",
        p.Contact ?? "", p.BloodGroup ?? "", p.Weight ?? "", p.Email ?? "", p.Occupation ?? "",
        p.FatherName ?? "", p.MotherName ?? "", p.CareOf ?? "",
        p.PresentVillage ?? "", p.PresentPO ?? "", p.PresentPS ?? "", p.PresentDistrict ?? "",
        p.PermanentVillage ?? "", p.PermanentPO ?? "", p.PermanentPS ?? "", p.PermanentDistrict ?? "",
        p.TransDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
    }.Select(SafeCell);

    /// <summary>
    /// Stops a spreadsheet from running a cell as a formula: a value starting with = @ + or - gets a leading
    /// apostrophe, except a phone number such as +8801712345678. <see cref="ReadCell"/> removes it again.
    /// </summary>
    public static string SafeCell(string value)
    {
        if (value.Length == 0) return value;
        var first = value[0];
        if (first is '=' or '@' or '\t' or '\r') return "'" + value;
        if (first is '+' or '-' && !(value.Length > 1 && value.Skip(1).All(c => char.IsAsciiDigit(c) || c is ' ' or '-'))) return "'" + value;
        return value;
    }

    public static string ReadCell(string value) =>
        value.Length > 1 && value[0] == '\'' && value[1] is '=' or '@' or '+' or '-' or '\t' ? value[1..] : value;

    public static string? NormalizeSex(string? value) => (value ?? "").Trim().ToLowerInvariant() switch
    {
        "male" or "m" or "পুরুষ" => "Male",
        "female" or "f" or "মহিলা" or "নারী" => "Female",
        "other" or "o" or "অন্যান্য" => "Other",
        _ => null
    };

    /// <summary>A spreadsheet drops the leading zero of 01712345678; put it back for an 11-digit Bangladesh mobile.</summary>
    public static string NormalizeContact(string value)
    {
        var v = value.Trim();
        return v.Length == 10 && v[0] == '1' && v.All(char.IsAsciiDigit) ? "0" + v : v;
    }

    public static string? NormalizeBloodGroup(string? value)
    {
        var v = (value ?? "").Replace(" ", "").ToUpperInvariant().Replace("POSITIVE", "+").Replace("NEGATIVE", "-").Replace("VE", "");
        return BloodGroups.FirstOrDefault(x => x == v);
    }

    /// <summary>Date of birth from a typed age (35, 35Y, 6M, 12D); null with an error message when it is not usable.</summary>
    public static DateTime? BirthDateFromAge(string text, DateTime today, out string? error)
    {
        error = null;
        if (!PatientBirthDate.TryParseAge(text, out var value, out var unit))
        {
            error = "Age must look like 35, 35Y, 6M or 12D";
            return null;
        }
        error = PatientBirthDate.ValidateAge(value, unit);
        if (error is not null) return null;
        return unit switch { 'M' => today.AddMonths(-value), 'D' => today.AddDays(-value), _ => today.AddYears(-value) };
    }
}
