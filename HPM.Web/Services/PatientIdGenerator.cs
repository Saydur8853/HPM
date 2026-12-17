using System.Globalization;
using HPM.Web.Data;
using HPM.Web.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace HPM.Web.Services;

/// <summary>
/// Patient IDs are one running serial: P0000000001, P0000000002, ... The counter only moves forward, so a number
/// is never handed out twice, even after its patient is deleted, and a missing number always means a deleted patient.
/// Call it inside the caller's transaction after taking the "HPM:PatientID" lock; the counter change is saved by the
/// caller's SaveChanges together with the new patient, so a failed save gives the number back.
/// </summary>
public static class PatientIdGenerator
{
    public const string CounterName = "PatientID";
    public const string LockName = "HPM:PatientID";
    private const long MaxSerial = 9_999_999_999;

    public static string Format(long serial) => "P" + serial.ToString("D10", CultureInfo.InvariantCulture);

    public static async Task<string> NextAsync(HpmDbContext db, CancellationToken ct = default)
    {
        var counter = db.NumberCounters.Local.FirstOrDefault(x => x.Name == CounterName)
            ?? await db.NumberCounters.FirstOrDefaultAsync(x => x.Name == CounterName, ct);
        if (counter is null)
        {
            counter = new NumberCounter { Name = CounterName };
            db.NumberCounters.Add(counter);
        }
        while (true)
        {
            if (counter.LastValue >= MaxSerial) throw new InvalidOperationException("Patient ID numbers are used up.");
            var id = Format(++counter.LastValue);
            // Skip a number an older or imported record already holds, deleted ones included.
            var taken = db.Registrations.Local.Any(x => x.PatientID == id) ||
                await db.Registrations.IgnoreQueryFilters().AnyAsync(x => x.PatientID == id, ct);
            if (!taken) return id;
        }
    }

    /// <summary>"25" or "P25" finds P0000000025: staff can type the serial without the leading zeros.</summary>
    public static string? FromShortSerial(string? text)
    {
        var term = text?.Trim() ?? "";
        if (term.StartsWith('P') || term.StartsWith('p')) term = term[1..];
        return term.Length is > 0 and <= 10 && term.All(char.IsAsciiDigit) && long.TryParse(term, out var serial) && serial > 0
            ? Format(serial) : null;
    }
}
