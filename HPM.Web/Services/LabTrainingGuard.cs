using HPM.Web.Data;
using HPM.Web.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace HPM.Web.Services;

public static class LabTrainingGuard
{
    public const string Marker = "[LAB_FLOW_TEST]";
    public const string Warning = "TEST ONLY — UNKNOWN SOURCE RESULTS — NOT THIS PATIENT'S MEDICAL REPORT";
    public static bool IsTraining(CashMemoDInvestigation? bill) =>
        bill?.Remarks?.Contains(Marker, StringComparison.Ordinal) == true ||
        bill?.PatientName.StartsWith("TEST ONLY", StringComparison.Ordinal) == true;

    public static async Task<bool> IsTrainingAsync(HpmDbContext db, long memo, CancellationToken ct = default)
    {
        var bill = await db.EmergencyMemos.AsNoTracking().SingleOrDefaultAsync(x => x.ID == memo, ct);
        return IsTraining(bill) || await db.LabSpecimens.AnyAsync(x => x.MemoID == memo && x.SpecimenType.StartsWith("TEST ONLY"), ct);
    }

    public static async Task EnsureClinicalReleaseAllowedAsync(HpmDbContext db, long memo, CancellationToken ct = default)
    {
        if (await IsTrainingAsync(db, memo, ct))
            throw new InvalidOperationException("TEST ONLY source replay cannot be clinically verified or published. Use Print draft preview.");
    }
}
