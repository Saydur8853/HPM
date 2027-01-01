using HPM.Web.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace HPM.Web.Data;

/// <summary>
/// Doctor fees on imaging and procedure tests (ECG, Echo, USG, MRI, X-ray, endoscopy, colonoscopy, laser…).
/// Two doctors can earn on one test: the referring doctor (commission, accrued when the bill is saved) and the
/// operating doctor who performs it (fee, accrued when the test is marked Completed in the worklist).
/// Each earns by the rate set for the test's category: the doctor's own row, else the "every doctor" row (DoctorID 0).
/// A rate is a percent of the line amount (rate × quantity, as the referral commission) or a fixed amount per test.
/// </summary>
public static class ProcedureDoctorFees
{
    /// <summary>Journal reference of an operating fee: DOCTOR-FEE:OPERATING:{memo}:{service}:{doctor}.</summary>
    public const string OperatingPrefix = "DOCTOR-FEE:OPERATING:";

    public static string OperatingReference(long memoId, int serviceId, int doctorId) => $"{OperatingPrefix}{memoId}:{serviceId}:{doctorId}";

    /// <summary>(memo, service, doctor) of an operating fee reference, or null.</summary>
    public static (long MemoId, int ServiceId, int DoctorId)? ParseOperatingReference(string? reference)
    {
        if (reference is null || !reference.StartsWith(OperatingPrefix, StringComparison.Ordinal)) return null;
        var parts = reference[OperatingPrefix.Length..].Split(':');
        return parts.Length == 3 && long.TryParse(parts[0], out var m) && int.TryParse(parts[1], out var s) && int.TryParse(parts[2], out var d)
            ? (m, s, d) : null;
    }

    /// <summary>Tests a doctor performs: imaging and procedures (not pathology, not materials).</summary>
    public static bool IsDoctorPerformed(Service? service, ServiceCategory? category) =>
        service is not null && (DiagnosticTestRouting.IsImaging(service, category) || DiagnosticTestRouting.IsProcedure(service, category));

    /// <summary>The doctor's own rate for the category and role, else the rate for every doctor, else none.</summary>
    public static ProcedureDoctorFee? Find(IEnumerable<ProcedureDoctorFee> rows, int doctorId, int categoryId, string role)
    {
        ProcedureDoctorFee? common = null;
        foreach (var r in rows)
        {
            if (r.CategoryID != categoryId || !string.Equals(r.Role, role, StringComparison.OrdinalIgnoreCase)) continue;
            if (doctorId > 0 && r.DoctorID == doctorId) return r;
            if (r.DoctorID == 0) common = r;
        }
        return common;
    }

    /// <summary>Fixed amount × quantity when set, else percent of rate × quantity. Rounded to paisa.</summary>
    public static decimal Amount(ProcedureDoctorFee fee, decimal rate, decimal quantity) =>
        Math.Round(fee.FeeAmount > 0 ? fee.FeeAmount * quantity : rate * quantity * fee.FeePercent / 100m, 2);

    public static string Describe(ProcedureDoctorFee? fee) =>
        fee is null ? "—" : fee.FeeAmount > 0 ? $"৳{fee.FeeAmount:N0} / test" : $"{fee.FeePercent:0.##}%";

    public static Task<List<ProcedureDoctorFee>> RowsAsync(HpmDbContext db) =>
        db.ProcedureDoctorFees.AsNoTracking().ToListAsync();

    /// <summary>Doctors with an operating fee of their own: the ones offered as "Operated by".</summary>
    public static Task<List<int>> OperatingDoctorIdsAsync(HpmDbContext db) =>
        db.ProcedureDoctorFees.AsNoTracking()
            .Where(x => x.Role == ProcedureFeeRoles.Operating && x.DoctorID > 0)
            .Select(x => x.DoctorID).Distinct().ToListAsync();

    /// <summary>Quantity of each bill line still billed: its quantity minus posted (not cancelled) returns.</summary>
    public static async Task<Dictionary<long, decimal>> RemainingQuantitiesAsync(HpmDbContext db, long memoId, IEnumerable<CashMemoSubDInvestigation> items)
    {
        var returned = await (from ri in db.DiagnosticCashMemoReturnItems.AsNoTracking()
                              join r in db.DiagnosticCashMemoReturns.AsNoTracking() on ri.ReturnID equals r.ID
                              where r.MemoID == memoId && r.Status != "Cancelled"
                              select new { ri.CashMemoItemID, ri.Quantity })
            .ToListAsync();
        var byItem = returned.GroupBy(x => x.CashMemoItemID).ToDictionary(g => g.Key, g => (decimal)g.Sum(x => x.Quantity));
        return items.ToDictionary(x => x.ID, x => Math.Max(0, x.Quantity - byItem.GetValueOrDefault(x.ID)));
    }

    /// <summary>
    /// Posts (or corrects) the operating fees of a bill: for each test with an operating doctor that is Completed,
    /// Dr Doctor Operating Fee, Cr Doctor payable, dated when it was completed. A test not completed, returned,
    /// without a doctor, or moved to another doctor has its earlier posting reversed. The caller saves.
    /// </summary>
    public static async Task SyncOperatingFeesAsync(HpmDbContext db, long memoId, int userId)
    {
        var memo = await db.EmergencyMemos.AsNoTracking().Include(x => x.Items).FirstOrDefaultAsync(x => x.ID == memoId);
        var wanted = new Dictionary<string, (DateTime Date, decimal Amount, string Narration)>();
        if (memo is not null && memo.Items.Any(x => x.OperatingDoctorID > 0))
        {
            var remaining = await RemainingQuantitiesAsync(db, memoId, memo.Items);
            var serviceIds = memo.Items.Select(x => x.TestID).Distinct().ToList();
            var categories = await db.Services.AsNoTracking().Where(x => serviceIds.Contains(x.ID))
                .ToDictionaryAsync(x => x.ID, x => x.CategoryID ?? 0);
            var names = await db.Services.AsNoTracking().Where(x => serviceIds.Contains(x.ID))
                .ToDictionaryAsync(x => x.ID, x => x.Name ?? "");
            var completed = await db.LabSampleCollections.AsNoTracking()
                .Where(x => x.MemoID == memoId && x.Status == "Completed")
                .ToDictionaryAsync(x => x.ServiceID, x => x.CompletedAt);
            var rows = await RowsAsync(db);

            foreach (var line in memo.Items.Where(x => x.OperatingDoctorID > 0 && completed.ContainsKey(x.TestID)))
            {
                var doctorId = line.OperatingDoctorID!.Value;
                var fee = Find(rows, doctorId, categories.GetValueOrDefault(line.TestID), ProcedureFeeRoles.Operating);
                if (fee is null) continue;
                var amount = Amount(fee, line.Rate, remaining.GetValueOrDefault(line.ID));
                if (amount <= 0) continue;
                var reference = OperatingReference(memoId, line.TestID, doctorId);
                var date = completed[line.TestID] ?? DateTime.Now;
                var narration = $"Operating fee to doctor #{doctorId} for {names.GetValueOrDefault(line.TestID, $"test #{line.TestID}")} on diagnostic memo #{memoId} ({memo.PatientName})";
                wanted[reference] = wanted.TryGetValue(reference, out var w) ? (w.Date, w.Amount + amount, w.Narration) : (date, amount, narration);
            }
        }

        var prefix = $"{OperatingPrefix}{memoId}:";
        var posted = await db.AccountVouchers.AsNoTracking()
            .Where(x => x.Reference != null && x.Reference.StartsWith(prefix) && x.IsPosted && x.Status != "Cancelled")
            .Select(x => x.Reference!).Distinct().ToListAsync();
        var expense = wanted.Count > 0 ? await AccountingSetup.IdAsync(db, AccountCodes.DoctorOperatingFee) : 0;
        var payable = wanted.Count > 0 ? await AccountingSetup.IdAsync(db, AccountCodes.DoctorPayable) : 0;

        foreach (var reference in posted.Where(x => !wanted.ContainsKey(x)))
            await OperationalAccounting.SyncJournalAsync(db, reference, DateTime.Now, userId, "Operating fee withdrawn", Array.Empty<AccountingPosting.PostingLine>());
        foreach (var (reference, w) in wanted)
            await OperationalAccounting.SyncJournalAsync(db, reference, w.Date, userId, w.Narration,
                [new AccountingPosting.PostingLine(expense, w.Amount, 0m), new AccountingPosting.PostingLine(payable, 0m, w.Amount)]);
    }
}
