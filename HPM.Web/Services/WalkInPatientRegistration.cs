using HPM.Web.Data;
using HPM.Web.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace HPM.Web.Services;

public static class WalkInPatientRegistration
{
    public static Task LockBillAsync(HpmDbContext db, long billId, CancellationToken ct = default) =>
        billId > 0 && db.Database.IsSqlServer()
            ? SqlServerConcurrency.AcquireTransactionLockAsync(db, $"HPM:DiagnosticPatient:{billId}", ct)
            : Task.CompletedTask;

    // The caller saves the registration and bill together in its existing transaction.
    public static async Task EnsureAsync(HpmDbContext db, CashMemoDInvestigation bill, int userId, CancellationToken ct = default)
    {
        if (db.Database.IsRelational() && db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Patient registration must be part of the bill transaction.");
        await LockBillAsync(db, bill.ID, ct);
        if (bill.ID > 0 && string.IsNullOrWhiteSpace(bill.PatientID))
        {
            var saved = await db.EmergencyMemos.AsNoTracking().Where(x => x.ID == bill.ID)
                .Select(x => new { x.PatientID }).SingleOrDefaultAsync(ct)
                ?? throw new InvalidOperationException("Diagnostic bill not found.");
            bill.PatientID = saved.PatientID;
        }
        if (!string.IsNullOrWhiteSpace(bill.PatientID))
        {
            if (!db.Registrations.Local.Any(x => x.PatientID == bill.PatientID) &&
                !await db.Registrations.AnyAsync(x => x.PatientID == bill.PatientID, ct))
                throw new InvalidOperationException("The selected Patient ID has no registration record. Select the correct registered patient.");
            return;
        }
        if (bill.PatientType == "2") throw new InvalidOperationException("Link the IPD bill to its admission patient before creating a sample tube.");
        var name = bill.PatientName.Trim();
        var contact = bill.Contact?.Trim();
        var sex = string.IsNullOrWhiteSpace(bill.Sex) ? "Unknown" : bill.Sex.Trim();
        if (name.Length is < 1 or > 100 || contact?.Length > 50 || sex.Length > 10 || userId <= 0)
            throw new ArgumentException("Check patient name, contact (up to 50 characters), and sex before saving the bill.");

        // Shares the same lock and numbering format as Patient Registration.
        if (db.Database.IsSqlServer()) await SqlServerConcurrency.AcquireTransactionLockAsync(db, "HPM:PatientID", ct);
        var prefix = $"P{DateTime.Today:yyMMdd}";
        var last = await db.Registrations.Where(x => x.PatientID.StartsWith(prefix))
            .OrderByDescending(x => x.PatientID).Select(x => x.PatientID).FirstOrDefaultAsync(ct);
        var localLast = db.Registrations.Local.Where(x => x.PatientID.StartsWith(prefix))
            .OrderByDescending(x => x.PatientID).Select(x => x.PatientID).FirstOrDefault();
        if (string.CompareOrdinal(localLast, last) > 0) last = localLast;
        var sequence = 1;
        if (last is { Length: 11 } && int.TryParse(last[7..], out var previous)) sequence = previous + 1;
        if (sequence > 9999) throw new InvalidOperationException("Patient number capacity has been reached for today.");
        var patientId = $"{prefix}{sequence:0000}";
        db.Registrations.Add(new Registration
        {
            PatientID = patientId, Name = name, Contact = contact, Sex = sex,
            DateOfBirth = null, EnteredBy = userId, TransDate = DateTime.Now
        });
        // A shared family phone/name is not sufficient evidence to merge patient identities.
        bill.PatientID = patientId;
    }
}
