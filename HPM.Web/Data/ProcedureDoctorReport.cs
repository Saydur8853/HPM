using HPM.Web.Data.Entities;
using HPM.Web.Services;
using Microsoft.EntityFrameworkCore;

namespace HPM.Web.Data;

/// <summary>One imaging / procedure test on a bill with its referring and operating doctor and what each earns.</summary>
public sealed record ProcedureFeeLine(
    long MemoId, DateTime BilledAt, string Patient, int ServiceId, string Test, string Category, decimal Quantity, decimal Amount,
    int? ReferralDoctorId, string? ReferredBy, decimal ReferralCommission,
    int? OperatingDoctorId, decimal OperatingFee, string Status, DateTime? CompletedAt, bool FeePosted)
{
    public bool Completed => Status == "Completed";
    /// <summary>The operating fee is earned once the test is completed.</summary>
    public decimal EarnedOperatingFee => Completed ? OperatingFee : 0;
}

/// <summary>What one doctor earned in the period, as referrer and as operator.</summary>
public sealed record ProcedureDoctorTotal(int DoctorId, int Referred, decimal ReferralCommission, int Performed, int PendingTests, decimal OperatingFee, decimal PendingFee)
{
    public decimal Total => ReferralCommission + OperatingFee;
}

/// <summary>Imaging / procedure tests billed in a period with their doctors' referral commission and operating fee.</summary>
public static class ProcedureDoctorReport
{
    public static async Task<List<ProcedureFeeLine>> LoadAsync(HpmDbContext db, DateTime from, DateTime toExclusive)
    {
        var memoQuery = db.EmergencyMemos.AsNoTracking().Where(m => m.TransDate >= from && m.TransDate < toExclusive);
        var memos = await memoQuery.Include(m => m.Items).OrderBy(m => m.TransDate).ToListAsync();
        if (memos.Count == 0) return [];

        var categories = await db.ServiceCategories.AsNoTracking().ToDictionaryAsync(c => c.ID);
        var serviceIds = memos.SelectMany(m => m.Items).Select(i => i.TestID).Distinct().ToList();
        var services = await db.Services.AsNoTracking().Where(s => serviceIds.Contains(s.ID)).ToDictionaryAsync(s => s.ID);
        bool Performed(int id) => services.TryGetValue(id, out var s)
                                  && !string.Equals(s.DiagnosticType, DiagnosticTestRouting.Material, StringComparison.OrdinalIgnoreCase)
                                  && ProcedureDoctorFees.IsDoctorPerformed(s, s.CategoryID is int c ? categories.GetValueOrDefault(c) : null);

        // Sub-queries, not id lists: a month holds thousands of bills.
        var memoIds = memoQuery.Select(m => m.ID);
        var tracking = (await db.LabSampleCollections.AsNoTracking().Where(t => memoIds.Contains(t.MemoID))
                .Select(t => new { t.MemoID, t.ServiceID, t.Status, t.CompletedAt }).ToListAsync())
            .GroupBy(t => (t.MemoID, t.ServiceID)).ToDictionary(g => g.Key, g => g.First());
        var returned = (await (from ri in db.DiagnosticCashMemoReturnItems.AsNoTracking()
                               join r in db.DiagnosticCashMemoReturns.AsNoTracking() on ri.ReturnID equals r.ID
                               where memoIds.Contains(r.MemoID) && r.Status != "Cancelled"
                               select new { ri.CashMemoItemID, ri.Quantity }).ToListAsync())
            .GroupBy(x => x.CashMemoItemID).ToDictionary(g => g.Key, g => (decimal)g.Sum(x => x.Quantity));
        var posted = (await db.AccountVouchers.AsNoTracking()
                .Where(v => v.Reference != null && v.Reference.StartsWith(ProcedureDoctorFees.OperatingPrefix) && v.IsPosted && v.Status != "Cancelled")
                .Select(v => v.Reference!).ToListAsync())
            .ToHashSet();

        var rules = await ProcedureDoctorFees.RowsAsync(db);
        var percents = new Dictionary<int, Dictionary<int, decimal>>();
        async Task<Dictionary<int, decimal>> PercentsOf(int doctorId)
        {
            if (!percents.TryGetValue(doctorId, out var p)) percents[doctorId] = p = await AccountingSetup.CommissionPercentsAsync(db, doctorId);
            return p;
        }

        var lines = new List<ProcedureFeeLine>();
        foreach (var m in memos)
        {
            foreach (var g in m.Items.Where(i => Performed(i.TestID)).GroupBy(i => i.TestID))
            {
                var service = services[g.Key];
                var categoryId = service.CategoryID ?? 0;
                var quantity = g.Sum(i => Math.Max(0, i.Quantity - returned.GetValueOrDefault(i.ID)));
                if (quantity <= 0) continue;   // fully returned
                var amount = g.Sum(i => i.Rate * Math.Max(0, i.Quantity - returned.GetValueOrDefault(i.ID)));
                var rate = amount / quantity;

                var referrer = m.DoctorID is > 0 ? m.DoctorID : null;
                var referral = referrer is int rd
                    ? Math.Round(AccountingSetup.ReferralCommission(await PercentsOf(rd), rules, rd, categoryId, rate, quantity), 2)
                    : 0m;
                var operatorId = g.Select(i => i.OperatingDoctorID).FirstOrDefault(i => i > 0);
                var fee = operatorId is int od && ProcedureDoctorFees.Find(rules, od, categoryId, ProcedureFeeRoles.Operating) is { } f
                    ? ProcedureDoctorFees.Amount(f, rate, quantity) : 0m;
                tracking.TryGetValue((m.ID, g.Key), out var t);

                lines.Add(new ProcedureFeeLine(m.ID, m.TransDate, m.PatientName ?? "", g.Key, service.Name ?? $"Test #{g.Key}",
                    categories.GetValueOrDefault(categoryId)?.Name?.Trim() ?? "", quantity, amount,
                    referrer, referrer is null ? DiagnosticReferral.OutsideDoctor(m) : null, referral,
                    operatorId, fee, t?.Status ?? "Pending", t?.CompletedAt,
                    operatorId is int o && posted.Contains(ProcedureDoctorFees.OperatingReference(m.ID, g.Key, o))));
            }
        }
        return lines;
    }

    /// <summary>Per doctor: tests referred and their commission, tests performed (completed) and their fee, and fees still pending.</summary>
    public static List<ProcedureDoctorTotal> Totals(IEnumerable<ProcedureFeeLine> lines)
    {
        var list = lines.ToList();
        var ids = list.Select(l => l.ReferralDoctorId).Concat(list.Select(l => l.OperatingDoctorId)).OfType<int>().Distinct();
        return ids.Select(id =>
        {
            var referred = list.Where(l => l.ReferralDoctorId == id).ToList();
            var operated = list.Where(l => l.OperatingDoctorId == id).ToList();
            return new ProcedureDoctorTotal(id,
                referred.Count, referred.Sum(l => l.ReferralCommission),
                operated.Count(l => l.Completed), operated.Count(l => !l.Completed),
                operated.Sum(l => l.EarnedOperatingFee), operated.Where(l => !l.Completed).Sum(l => l.OperatingFee));
        }).OrderByDescending(t => t.Total).ThenByDescending(t => t.PendingFee).ToList();
    }
}
