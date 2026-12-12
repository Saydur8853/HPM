using HPM.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace HPM.Web.Services;

/// <summary>
/// Report figures read from the posted ledger (Accounts_Voucher / Accounts_Voucher_Line), so the dashboard,
/// the report pages and the Accounts books agree. Rules (same as FinancePageBase.PostedLinesAsync and the P&amp;L):
/// every posted line of Approved and Cancelled vouchers is included together with their "Reversal" vouchers
/// (a cancelled voucher and its reversal net to zero); Pending / Rejected vouchers are ignored. A reversal is
/// classified by the reference and type of the voucher it undoes. All sums run as SQL aggregates.
/// Date ranges are [from, toExclusive) on VoucherDate.
/// </summary>
public sealed class LedgerReportingService(IDbContextFactory<HpmDbContext> dbFactory)
{
    // ------------------------------------------------------------------ modules (from the voucher reference)
    public const int ModuleExcluded = -1, ModuleOther = 0, ModuleOpd = 1, ModuleDiagnostic = 2, ModuleEmergency = 3,
        ModuleOt = 4, ModuleIpd = 5, ModulePharmacy = 6, ModuleCanteen = 7, ModuleBloodBank = 8;

    /// <summary>Display order of the modules.</summary>
    public static readonly int[] ModuleOrder = [ModuleOpd, ModuleDiagnostic, ModuleEmergency, ModuleOt, ModuleIpd, ModulePharmacy, ModuleCanteen, ModuleBloodBank, ModuleOther];

    public static string ModuleName(int module, bool bangla = false) => module switch
    {
        ModuleOpd => bangla ? "ওপিডি" : "OPD",
        ModuleDiagnostic => bangla ? "ডায়াগনস্টিক" : "Diagnostic",
        ModuleEmergency => bangla ? "ইমার্জেন্সি" : "Emergency",
        ModuleOt => bangla ? "ওটি" : "OT",
        ModuleIpd => bangla ? "আইপিডি" : "IPD",
        ModulePharmacy => bangla ? "ফার্মেসি" : "Pharmacy",
        ModuleCanteen => bangla ? "ক্যান্টিন" : "Canteen",
        ModuleBloodBank => bangla ? "ব্লাড ব্যাংক" : "Blood Bank",
        _ => bangla ? "অন্যান্য" : "Other"
    };

    /// <summary>Collection kinds: normal receipt, refund (sales return), reversal/cancellation.</summary>
    public const int KindCollection = 0, KindRefund = 1, KindReversal = 2;

    private sealed class LineRow
    {
        public long VoucherID { get; set; }
        public int AccountID { get; set; }
        public decimal Debit { get; set; }
        public decimal Credit { get; set; }
        public int? CostCenterID { get; set; }
        public DateTime VoucherDate { get; set; }
        public int EnteredBy { get; set; }
        public string SourceType { get; set; } = "";
        public int Module { get; set; }
        public int Kind { get; set; }
        public bool IsSettlement { get; set; }
    }

    /// <summary>Posted ledger lines with module / kind computed in SQL from the (original) voucher reference.</summary>
    private static IQueryable<LineRow> Lines(HpmDbContext db, DateTime? fromDate, DateTime toExclusive)
    {
        var q = from l in db.AccountVoucherLines.AsNoTracking()
                join v in db.AccountVouchers.AsNoTracking() on l.VoucherID equals v.ID
                join o in db.AccountVouchers.AsNoTracking() on v.ReversalOfVoucherID equals (long?)o.ID into oj
                from o in oj.DefaultIfEmpty()
                where v.IsPosted && v.Status != "Pending" && v.Status != "Rejected" && v.VoucherDate < toExclusive
                let r = o != null ? o.Reference : v.Reference
                let st = o != null ? o.VoucherType : v.VoucherType
                select new LineRow
                {
                    VoucherID = v.ID,
                    AccountID = l.AccountID,
                    Debit = l.Debit,
                    Credit = l.Credit,
                    CostCenterID = l.CostCenterID,
                    VoucherDate = v.VoucherDate,
                    EnteredBy = v.EnteredBy,
                    SourceType = st,
                    Module = r == null ? ModuleOther
                        : r.StartsWith("OPD-TICKET:") ? ModuleOpd
                        : r.StartsWith("DIAG") ? ModuleDiagnostic
                        : r.StartsWith("EMERGENCY:") || r.StartsWith("EMG-") ? ModuleEmergency
                        : r.StartsWith("OT-") ? ModuleOt
                        : r.StartsWith("IPD-") ? ModuleIpd
                        : r.StartsWith("PHARMACY") ? ModulePharmacy
                        : r.StartsWith("CANTEEN") ? ModuleCanteen
                        : r.StartsWith("BLOOD") ? ModuleBloodBank
                        : r.StartsWith("FIXED-ASSET") || r.StartsWith("DEPRECIATION:") || r.StartsWith("ALLOCATION:")
                          || r.StartsWith("OPENING-MEDICINE-STOCK") || r.StartsWith("DOCTOR-COMMISSION:") || r.StartsWith("SUPPLIER-PAYMENT:")
                          || r.StartsWith("STORE-GRN:") || r.StartsWith("PAYROLL") ? ModuleExcluded
                        : ModuleOther,
                    Kind = st == "Sales Return" || (r != null && (r.StartsWith("DIAGNOSTIC-RETURN:") || r.StartsWith("PHARMACY-SALES-RETURN:"))) ? KindRefund
                        : v.VoucherType == "Reversal" || v.ReversalOfVoucherID != null ? KindReversal
                        : KindCollection,
                    IsSettlement = r != null && (r.Contains("-DUE:") || r.StartsWith("IPD-RECEIPT") || r.StartsWith("IPD-ADVANCE-APPLY"))
                };
        if (fromDate.HasValue)
        {
            var f = fromDate.Value.Date;
            q = q.Where(x => x.VoucherDate >= f);
        }
        return q;
    }

    // ------------------------------------------------------------------ collections
    public sealed record CollectionFact(DateTime Day, int AccountID, string Method, int EnteredBy, int Module, int Kind, decimal Debit, decimal Credit, int Vouchers)
    {
        /// <summary>Money received (receipts; net of any cash credit on the same kind of voucher).</summary>
        public decimal Collected => Kind == KindCollection ? Debit - Credit : 0;
        /// <summary>Money paid back on sales returns (positive = paid out).</summary>
        public decimal Refunds => Kind == KindRefund ? Credit - Debit : 0;
        /// <summary>Money taken back by cancelling / revising a posted bill (positive = taken out).</summary>
        public decimal Reversed => Kind == KindReversal ? Credit - Debit : 0;
        public decimal Net => Debit - Credit;
    }

    public sealed record CollectionGroup(string Key, string Name, decimal Collected, decimal Refunds, decimal Reversed, decimal Net, decimal Cash, decimal Bank, decimal Mfs, int Vouchers);

    public sealed class CollectionReport
    {
        public required List<CollectionFact> Facts { get; init; }
        public required CollectionGroup Total { get; init; }
        public required List<CollectionGroup> ByDay { get; init; }
        public required List<CollectionGroup> ByModule { get; init; }
        public required List<CollectionGroup> ByCashier { get; init; }
        public required Dictionary<int, string> CashierNames { get; init; }
    }

    public const string MethodCash = "Cash", MethodBank = "Bank", MethodMfs = "MFS";

    /// <summary>
    /// Money in through Cash / Bank / MFS: posted lines on those three accounts, excluding pure transfers between
    /// them (contra), outflow vouchers (expense, payment, purchase, purchase return) and non-patient system postings
    /// (fixed assets, payroll, supplier payments, doctor commission...). Refunds on sales returns and reversals of
    /// earlier receipts are reported separately; Net = Collected - Refunds - Reversed = the net movement.
    /// </summary>
    public async Task<CollectionReport> CollectionsAsync(DateTime from, DateTime toExclusive, bool bangla = false, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var cash = await AccountingSetup.IdAsync(db, AccountCodes.Cash);
        var bank = await AccountingSetup.IdAsync(db, AccountCodes.Bank);
        var mfs = await AccountingSetup.IdAsync(db, AccountCodes.Mfs);

        var raw = await Lines(db, from, toExclusive)
            .Where(x => x.AccountID == cash || x.AccountID == bank || x.AccountID == mfs)
            .Where(x => x.Module != ModuleExcluded)
            .Where(x => x.SourceType != "Contra" && x.SourceType != "Expense" && x.SourceType != "Payment"
                        && x.SourceType != "Purchase" && x.SourceType != "Purchase Return")
            // not a pure transfer: the voucher has at least one line outside Cash / Bank / MFS
            .Where(x => db.AccountVoucherLines.Any(z => z.VoucherID == x.VoucherID && z.AccountID != cash && z.AccountID != bank && z.AccountID != mfs))
            .GroupBy(x => new { Day = x.VoucherDate.Date, x.AccountID, x.EnteredBy, x.Module, x.Kind })
            .Select(g => new
            {
                g.Key.Day, g.Key.AccountID, g.Key.EnteredBy, g.Key.Module, g.Key.Kind,
                Debit = g.Sum(x => x.Debit),
                Credit = g.Sum(x => x.Credit),
                Vouchers = g.Select(x => x.VoucherID).Distinct().Count()
            })
            .ToListAsync(ct);

        string MethodOf(int id) => id == cash ? MethodCash : id == bank ? MethodBank : MethodMfs;
        var facts = raw.Select(x => new CollectionFact(x.Day, x.AccountID, MethodOf(x.AccountID), x.EnteredBy, x.Module, x.Kind, x.Debit, x.Credit, x.Vouchers)).ToList();

        var userIds = facts.Select(x => x.EnteredBy).Distinct().ToArray();
        var names = new Dictionary<int, string>();
        if (userIds.Length > 0)
        {
            var users = await db.Users.AsNoTracking().Where(u => EF.Constant(userIds).Contains(u.Id)).ToListAsync(ct);
            foreach (var u in users)
                names[u.Id] = u.GetEffectiveName();
        }

        return new CollectionReport
        {
            Facts = facts,
            Total = Group("total", bangla ? "মোট" : "Total", facts),
            ByDay = facts.GroupBy(x => x.Day).OrderBy(g => g.Key).Select(g => Group(g.Key.ToString("yyyy-MM-dd"), g.Key.ToString("dd MMM yyyy"), g)).ToList(),
            ByModule = facts.GroupBy(x => x.Module).OrderBy(g => Array.IndexOf(ModuleOrder, g.Key))
                .Select(g => Group(g.Key.ToString(), ModuleName(g.Key, bangla), g)).ToList(),
            ByCashier = facts.GroupBy(x => x.EnteredBy)
                .Select(g => Group(g.Key.ToString(), names.TryGetValue(g.Key, out var n) ? n : (bangla ? $"ইউজার #{g.Key}" : $"User #{g.Key}"), g))
                .OrderByDescending(x => x.Net).ToList(),
            CashierNames = names
        };
    }

    private static CollectionGroup Group(string key, string name, IEnumerable<CollectionFact> facts)
    {
        var list = facts as IList<CollectionFact> ?? facts.ToList();
        return new CollectionGroup(key, name,
            list.Sum(x => x.Collected), list.Sum(x => x.Refunds), list.Sum(x => x.Reversed), list.Sum(x => x.Net),
            list.Where(x => x.Method == MethodCash).Sum(x => x.Net),
            list.Where(x => x.Method == MethodBank).Sum(x => x.Net),
            list.Where(x => x.Method == MethodMfs).Sum(x => x.Net),
            list.Sum(x => x.Vouchers));
    }

    /// <summary>Refund and reversal vouchers that moved money out of Cash / Bank / MFS (newest first) for audit lists.</summary>
    public sealed record RefundEntry(long VoucherID, string VoucherNo, DateTime VoucherDate, DateTime EnteredAt, string VoucherType, string? Reference, string? Narration, int Module, int Kind, decimal Amount);

    public async Task<List<RefundEntry>> RefundEntriesAsync(DateTime from, DateTime toExclusive, int take = 200, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var cash = await AccountingSetup.IdAsync(db, AccountCodes.Cash);
        var bank = await AccountingSetup.IdAsync(db, AccountCodes.Bank);
        var mfs = await AccountingSetup.IdAsync(db, AccountCodes.Mfs);

        var sums = await Lines(db, from, toExclusive)
            .Where(x => x.AccountID == cash || x.AccountID == bank || x.AccountID == mfs)
            .Where(x => x.Module != ModuleExcluded && x.Kind != KindCollection)
            .Where(x => x.SourceType != "Contra" && x.SourceType != "Expense" && x.SourceType != "Payment"
                        && x.SourceType != "Purchase" && x.SourceType != "Purchase Return")
            .Where(x => db.AccountVoucherLines.Any(z => z.VoucherID == x.VoucherID && z.AccountID != cash && z.AccountID != bank && z.AccountID != mfs))
            .GroupBy(x => new { x.VoucherID, x.Module, x.Kind })
            .Select(g => new { g.Key.VoucherID, g.Key.Module, g.Key.Kind, Amount = g.Sum(x => x.Credit - x.Debit) })
            .Where(x => x.Amount != 0)
            .OrderByDescending(x => x.VoucherID)
            .Take(take)
            .ToListAsync(ct);

        var result = new List<RefundEntry>();
        foreach (var chunk in sums.Chunk(100))
        {
            var ids = chunk.Select(x => x.VoucherID).ToList();
            var vouchers = await db.AccountVouchers.AsNoTracking()
                .Where(v => ids.Contains(v.ID))
                .Select(v => new { v.ID, v.VoucherNo, v.VoucherDate, v.TransDate, v.VoucherType, v.Reference, v.Narration })
                .ToListAsync(ct);
            var map = vouchers.ToDictionary(v => v.ID);
            foreach (var s in chunk)
                if (map.TryGetValue(s.VoucherID, out var v))
                    result.Add(new RefundEntry(v.ID, v.VoucherNo, v.VoucherDate, v.TransDate, v.VoucherType, v.Reference, v.Narration, s.Module, s.Kind, s.Amount));
        }
        return result.OrderByDescending(x => x.EnteredAt).ToList();
    }

    // ------------------------------------------------------------------ revenue
    public sealed record RevenueFact(DateTime Day, int AccountID, int? CostCenterID, int Module, decimal Amount, int Vouchers);
    public sealed record RevenueGroup(string Key, string Name, decimal Amount, int Vouchers);

    public sealed class RevenueReport
    {
        public required List<RevenueFact> Facts { get; init; }
        public decimal Total { get; init; }
        public required List<RevenueGroup> ByCostCenter { get; init; }
        public required List<RevenueGroup> ByModule { get; init; }
        public required List<RevenueGroup> ByHead { get; init; }
        public required List<RevenueGroup> ByDay { get; init; }
    }

    /// <summary>Posted revenue: credits minus debits on every Income head, by department (cost center), module (reference prefix), head and day.</summary>
    public async Task<RevenueReport> RevenueAsync(DateTime from, DateTime toExclusive, bool bangla = false, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var raw = await (from x in Lines(db, @from, toExclusive)
                         join h in db.AccountHeads.AsNoTracking() on x.AccountID equals h.ID
                         where h.AccountType == "Income"
                         group x by new { Day = x.VoucherDate.Date, x.AccountID, x.CostCenterID, x.Module } into g
                         select new
                         {
                             g.Key.Day, g.Key.AccountID, g.Key.CostCenterID, g.Key.Module,
                             Amount = g.Sum(x => x.Credit - x.Debit),
                             Vouchers = g.Select(x => x.VoucherID).Distinct().Count()
                         }).ToListAsync(ct);
        var facts = raw.Select(x => new RevenueFact(x.Day, x.AccountID, x.CostCenterID, x.Module == ModuleExcluded ? ModuleOther : x.Module, x.Amount, x.Vouchers)).ToList();

        var centers = await db.CostCenters.AsNoTracking().Select(c => new { c.ID, c.Code, c.Name }).ToDictionaryAsync(c => c.ID, ct);
        var heads = await db.AccountHeads.AsNoTracking().Where(h => h.AccountType == "Income").Select(h => new { h.ID, h.Code, h.Name }).ToDictionaryAsync(h => h.ID, ct);

        static RevenueGroup G(string key, string name, IEnumerable<RevenueFact> f) => new(key, name, f.Sum(x => x.Amount), f.Sum(x => x.Vouchers));

        return new RevenueReport
        {
            Facts = facts,
            Total = facts.Sum(x => x.Amount),
            ByCostCenter = facts.GroupBy(x => x.CostCenterID)
                .Select(g => G(g.Key?.ToString() ?? "", g.Key is int id && centers.TryGetValue(id, out var c) ? c.Name : (bangla ? "বিভাগ নির্ধারিত নয়" : "Unassigned"), g))
                .Where(x => x.Amount != 0).OrderByDescending(x => x.Amount).ToList(),
            ByModule = facts.GroupBy(x => x.Module).OrderBy(g => Array.IndexOf(ModuleOrder, g.Key))
                .Select(g => G(g.Key.ToString(), ModuleName(g.Key, bangla), g)).Where(x => x.Amount != 0).ToList(),
            ByHead = facts.GroupBy(x => x.AccountID)
                .Select(g => G(g.Key.ToString(), heads.TryGetValue(g.Key, out var h) ? $"{h.Code} {h.Name}" : $"#{g.Key}", g))
                .Where(x => x.Amount != 0).OrderByDescending(x => x.Amount).ToList(),
            ByDay = facts.GroupBy(x => x.Day).OrderBy(g => g.Key).Select(g => G(g.Key.ToString("yyyy-MM-dd"), g.Key.ToString("dd MMM yyyy"), g)).ToList()
        };
    }

    // ------------------------------------------------------------------ patient receivable
    public sealed record DueGroup(int Module, string Name, decimal NewDues, decimal Settled);

    public sealed class DueReport
    {
        /// <summary>Dues raised by bills in the period (receivable debits minus credits, excluding due settlements).</summary>
        public decimal NewDues { get; init; }
        /// <summary>Dues settled in the period by due receipts / IPD receipts / advance applied.</summary>
        public decimal Settled { get; init; }
        /// <summary>Net change of Patient Receivable in the period.</summary>
        public decimal NetChange => NewDues - Settled;
        public required List<DueGroup> ByModule { get; init; }
    }

    public async Task<DueReport> NewDuesAsync(DateTime from, DateTime toExclusive, bool bangla = false, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var receivable = await AccountingSetup.IdAsync(db, AccountCodes.PatientReceivable);
        var raw = await Lines(db, from, toExclusive)
            .Where(x => x.AccountID == receivable)
            .GroupBy(x => new { x.Module, x.IsSettlement })
            .Select(g => new { g.Key.Module, g.Key.IsSettlement, Net = g.Sum(x => x.Debit - x.Credit) })
            .ToListAsync(ct);
        var byModule = raw.GroupBy(x => x.Module == ModuleExcluded ? ModuleOther : x.Module)
            .OrderBy(g => Array.IndexOf(ModuleOrder, g.Key))
            .Select(g => new DueGroup(g.Key, ModuleName(g.Key, bangla), g.Where(x => !x.IsSettlement).Sum(x => x.Net), -g.Where(x => x.IsSettlement).Sum(x => x.Net)))
            .ToList();
        return new DueReport
        {
            NewDues = byModule.Sum(x => x.NewDues),
            Settled = byModule.Sum(x => x.Settled),
            ByModule = byModule
        };
    }

    /// <summary>Patient Receivable balance (debits minus credits) of every posted line dated before <paramref name="asOfExclusive"/>.</summary>
    public async Task<decimal> OutstandingReceivableAsync(DateTime asOfExclusive, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var receivable = await AccountingSetup.IdAsync(db, AccountCodes.PatientReceivable);
        return await Lines(db, null, asOfExclusive)
            .Where(x => x.AccountID == receivable)
            .SumAsync(x => (decimal?)(x.Debit - x.Credit), ct) ?? 0;
    }
}
