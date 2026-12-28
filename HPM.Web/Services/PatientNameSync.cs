using HPM.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace HPM.Web.Services;

// Bills, OT memos, encounters, diagnostic orders and blood requisitions keep a copy of the patient's name.
// When the name on the patient's profile is corrected, the copies follow, so a bill reopened or a report
// printed again shows the corrected name. Changes are tracked, so the audit log records each one.
public static class PatientNameSync
{
    public static async Task<int> ApplyAsync(HpmDbContext db, string patientId, string name, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(patientId) || string.IsNullOrWhiteSpace(name)) return 0;
        name = name.Trim();
        var shortName = name.Length > 100 ? name[..100] : name;
        var changed = 0;

        foreach (var x in await db.EmergencyMemos.Where(x => x.PatientID == patientId && x.PatientName != shortName).ToListAsync(ct))
        { x.PatientName = shortName; changed++; }
        foreach (var x in await db.OTCashMemos.Where(x => x.PatientID == patientId && x.PatientName != shortName).ToListAsync(ct))
        { x.PatientName = shortName; changed++; }
        foreach (var x in await db.PatientEncounters.Where(x => x.PatientID == patientId && x.PatientName != shortName).ToListAsync(ct))
        { x.PatientName = shortName; changed++; }
        foreach (var x in await db.DiagnosticOrders.Where(x => x.PatientID == patientId && x.PatientName != shortName).ToListAsync(ct))
        { x.PatientName = shortName; changed++; }
        var bloodName = name.Length > 120 ? name[..120] : name;
        foreach (var x in await db.BloodRequisitions.Where(x => x.PatientID == patientId && x.PatientName != bloodName).ToListAsync(ct))
        { x.PatientName = bloodName; changed++; }
        return changed;
    }
}
