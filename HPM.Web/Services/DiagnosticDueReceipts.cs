using System.Globalization;
using HPM.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace HPM.Web.Services;

/// <summary>A due paid on a diagnostic bill after it was saved, and who took it.</summary>
public sealed record DiagnosticDueReceipt(DateTime CollectedAt, int CollectedBy, string Mode, decimal Amount);

/// <summary>
/// Due receipts of a diagnostic bill. Each due collection posts its own receipt voucher with the reference
/// "DIAG-DUE:{memoId}:yyyyMMddHHmmss", entered by the user who took the money.
/// </summary>
public static class DiagnosticDueReceipts
{
    /// <summary>The trailing ':' keeps memo 12 apart from memo 123.</summary>
    public static string ReferencePrefix(long memoId) => $"DIAG-DUE:{memoId}:";

    /// <summary>Active (not cancelled) due receipts of a memo, oldest first.</summary>
    public static async Task<List<DiagnosticDueReceipt>> LoadAsync(HpmDbContext db, long memoId, CancellationToken cancellationToken = default)
    {
        var prefix = ReferencePrefix(memoId);
        var vouchers = await db.AccountVouchers.AsNoTracking()
            .Where(v => v.Reference!.StartsWith(prefix) && v.IsPosted && v.Status != "Cancelled")
            .Select(v => new
            {
                v.Reference,
                v.VoucherDate,
                v.EnteredBy,
                v.Narration,
                Amount = v.Lines.Where(l => l.AccountID == AccountingPosting.PatientReceivable).Sum(l => l.Credit - l.Debit)
            })
            .ToListAsync(cancellationToken);
        return vouchers
            .Where(v => v.Amount > 0)
            .Select(v => new DiagnosticDueReceipt(
                CollectedAt(v.Reference!, prefix) ?? v.VoucherDate, v.EnteredBy, Mode(v.Narration), v.Amount))
            .OrderBy(x => x.CollectedAt)
            .ToList();
    }

    private static DateTime? CollectedAt(string reference, string prefix) =>
        DateTime.TryParseExact(reference[prefix.Length..], "yyyyMMddHHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)
            ? at : null;

    /// <summary>
    /// Payment method from the narration "Due collected on diagnostic memo #12 (Name) via Cash (Ref: 123)":
    /// "Cash (123)". The text after the last " via " is used, so a patient name with "via" in it does no harm.
    /// </summary>
    public static string Mode(string? narration)
    {
        const string via = " via ";
        var at = narration?.LastIndexOf(via, StringComparison.Ordinal) ?? -1;
        if (at < 0) return "—";
        var mode = narration![(at + via.Length)..].Trim();
        return mode.Replace("(Ref: ", "(", StringComparison.Ordinal);
    }
}
