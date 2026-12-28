using HPM.Web.Data;
using HPM.Web.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace HPM.Web.Services;

public sealed record SampleCollectorCount(int? UserId, string UserName, int Count);
public sealed record SampleCollectorRow(long TubeId, string Barcode, long MemoId, string PatientId, string? PatientName,
    string SpecimenType, string Status, DateTime At, int? UserId, string UserName);

/// <summary>
/// Who collected (or received) which sample tubes in a date range: a count per user, and the tubes themselves,
/// latest first. "Received" reads the lab receiving step instead of the collection step.
/// </summary>
public sealed class SampleCollectorLog(IDbContextFactory<HpmDbContext> factory)
{
    public const string Collected = "Collected";
    public const string Received = "Received";

    public async Task<List<SampleCollectorCount>> CountsAsync(string step, DateTime from, DateTime to, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var rows = InRange(db, step, from, to);
        var counts = step == Received
            ? await rows.GroupBy(x => x.ReceivedBy).Select(g => new { UserId = g.Key, Count = g.Count() }).ToListAsync(ct)
            : await rows.GroupBy(x => x.CollectedBy).Select(g => new { UserId = g.Key, Count = g.Count() }).ToListAsync(ct);
        var names = await UserNamesAsync(db, counts.Select(x => x.UserId), ct);
        return counts.Select(x => new SampleCollectorCount(x.UserId, Name(names, x.UserId), x.Count))
            .OrderByDescending(x => x.Count).ThenBy(x => x.UserName).ToList();
    }

    /// <summary>userId null = every user; noUser = only tubes with no user recorded.</summary>
    public async Task<(List<SampleCollectorRow> Rows, int Total)> PageAsync(string step, DateTime from, DateTime to,
        int? userId, bool noUser, string? search, int page, int pageSize, CancellationToken ct = default)
    {
        pageSize = Math.Clamp(pageSize, 1, 100);
        await using var db = await factory.CreateDbContextAsync(ct);
        var rows = InRange(db, step, from, to);
        if (noUser) rows = step == Received ? rows.Where(x => x.ReceivedBy == null) : rows.Where(x => x.CollectedBy == null);
        else if (userId is int id) rows = step == Received ? rows.Where(x => x.ReceivedBy == id) : rows.Where(x => x.CollectedBy == id);
        var term = (search ?? "").Trim();
        if (term.Length > 0)
        {
            if (term.Length > 50) term = term[..50];
            var billNo = long.TryParse(term.TrimStart('B', 'b'), out var n) ? n : -1;
            rows = rows.Where(x => x.Barcode.Contains(term) || x.PatientID.Contains(term) || x.MemoID == billNo ||
                db.EmergencyMemos.Any(m => m.ID == x.MemoID && m.PatientName.Contains(term)));
        }
        var total = await rows.CountAsync(ct);
        page = Math.Clamp(page, 1, Math.Max(1, (int)Math.Ceiling(total / (double)pageSize)));
        var ordered = step == Received
            ? rows.OrderByDescending(x => x.ReceivedAt).ThenByDescending(x => x.ID)
            : rows.OrderByDescending(x => x.CollectedAt).ThenByDescending(x => x.ID);
        var list = await ordered.Skip((page - 1) * pageSize).Take(pageSize).Select(x => new
        {
            x.ID, x.Barcode, x.MemoID, x.PatientID, x.SpecimenType, x.Status,
            At = step == Received ? x.ReceivedAt : x.CollectedAt,
            UserId = step == Received ? x.ReceivedBy : x.CollectedBy,
            PatientName = db.EmergencyMemos.Where(m => m.ID == x.MemoID).Select(m => m.PatientName).FirstOrDefault()
        }).ToListAsync(ct);
        var names = await UserNamesAsync(db, list.Select(x => x.UserId), ct);
        return (list.Select(x => new SampleCollectorRow(x.ID, x.Barcode, x.MemoID, x.PatientID, x.PatientName, x.SpecimenType,
            x.Status, x.At ?? default, x.UserId, Name(names, x.UserId))).ToList(), total);
    }

    private static IQueryable<LabSpecimen> InRange(HpmDbContext db, string step, DateTime from, DateTime to)
    {
        var start = from.Date;
        var end = to.Date.AddDays(1);
        var rows = db.LabSpecimens.AsNoTracking();
        return step == Received
            ? rows.Where(x => x.ReceivedAt != null && x.ReceivedAt >= start && x.ReceivedAt < end)
            : rows.Where(x => x.CollectedAt != null && x.CollectedAt >= start && x.CollectedAt < end);
    }

    private static async Task<Dictionary<int, string>> UserNamesAsync(HpmDbContext db, IEnumerable<int?> ids, CancellationToken ct)
    {
        var wanted = ids.OfType<int>().Distinct().ToList();
        if (wanted.Count == 0) return [];
        var users = await db.Users.AsNoTracking().Where(x => wanted.Contains(x.Id))
            .Select(x => new { x.Id, x.DisplayName, x.UserName }).ToListAsync(ct);
        return users.ToDictionary(x => x.Id, x => new HPM.Web.Security.AppUser { DisplayName = x.DisplayName, UserName = x.UserName }.GetEffectiveName());
    }

    private static string Name(Dictionary<int, string> names, int? id) =>
        id is int value ? names.GetValueOrDefault(value) ?? $"User #{value}" : "Not recorded";
}
