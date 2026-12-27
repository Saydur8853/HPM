using HPM.Web.Data;
using HPM.Web.Data.Entities;
using Hpm.LabIntegration;
using Microsoft.EntityFrameworkCore;

namespace HPM.Web.Services;

// Order download (host query): the analyzer reads a tube barcode and asks which tests to run.
// The answer uses the same rules as a result import, so the machine is only told to run what HPM would accept back.
public sealed partial class LabGatewayService
{
    /// <summary>MAGLUMI keeps at most 10 characters of a test code (Universal Test ID); a longer code cannot be ordered.</summary>
    public const int MaxOrderCodeLength = 10;
    /// <summary>The BS-240 names a test by its full assay name, such as "Creatinine (Sarcosine Oxidase Method)", and takes it back so.</summary>
    public const int MaxBs240OrderCodeLength = 60;

    public static int OrderCodeLimit(string deviceId) => deviceId == "BS240" ? MaxBs240OrderCodeLength : MaxOrderCodeLength;
    public static readonly TimeSpan WorklistWindow = TimeSpan.FromDays(2);
    public const int WorklistLimit = 300;

    public async Task<GatewayOrderAnswer> ResolveOrdersAsync(Guid gatewayId, GatewayOrderQuery query, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var sampleId = query.SampleId.Trim();
        if (!await db.LabGatewayClients.AnyAsync(x => x.ID == gatewayId && x.Enabled, ct))
            return Answer(sampleId, GatewayOrderStatus.NoOrders, "Gateway is disabled.");
        if (!LabTubeCode.IsTubeCode(sampleId)) return Answer(sampleId, GatewayOrderStatus.Unknown, "Not an HPM tube barcode.");
        var tube = await db.LabSpecimens.AsNoTracking().Include(x => x.Tests).SingleOrDefaultAsync(x => x.Barcode == sampleId, ct);
        if (tube == null) return Answer(sampleId, GatewayOrderStatus.Unknown, "No HPM tube has this barcode.");
        return await OrdersForTubeAsync(db, gatewayId, query.DeviceId.Trim(), tube, ct);
    }

    /// <summary>The tubes received lately that have work for this analyzer: the gateway keeps them to answer while HPM is unreachable.</summary>
    public async Task<GatewayWorklist> WorklistAsync(Guid gatewayId, GatewayWorklistQuery query, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var deviceId = query.DeviceId.Trim();
        var list = new GatewayWorklist { GeneratedAt = DateTimeOffset.UtcNow };
        if (!await db.LabGatewayClients.AnyAsync(x => x.ID == gatewayId && x.Enabled, ct)) return list;
        var since = DateTime.Now - WorklistWindow;
        var tubes = await db.LabSpecimens.AsNoTracking().Include(x => x.Tests)
            .Where(t => t.Status == "Received" && t.ReceivedAt >= since
                && t.Tests.Any(link => db.LabGatewayMappings.Any(m => m.GatewayID == gatewayId && m.DeviceID == deviceId && m.ServiceID == link.ServiceID)))
            .OrderByDescending(t => t.ReceivedAt).Take(WorklistLimit).ToListAsync(ct);
        foreach (var tube in tubes)
        {
            var answer = await OrdersForTubeAsync(db, gatewayId, deviceId, tube, ct);
            if (answer.Status == GatewayOrderStatus.Orders) list.Items.Add(answer);
        }
        return list;
    }

    private static async Task<GatewayOrderAnswer> OrdersForTubeAsync(HpmDbContext db, Guid gatewayId, string deviceId, LabSpecimen tube, CancellationToken ct)
    {
        var sampleId = tube.Barcode;
        if (tube.Status != "Received" || !await LabSpecimenService.AncestorsUsableAsync(db, tube, ct))
            return Answer(sampleId, GatewayOrderStatus.NoOrders, tube.Status == "Received"
                ? "The tube or its parent was rejected or replaced."
                : $"Tube is {tube.Status.ToLowerInvariant()}, not received in the lab. Receive it in HPM, then scan again.");
        var memo = tube.MemoID;
        if (!await db.EmergencyMemos.AnyAsync(x => x.ID == memo && x.PatientID == tube.PatientID, ct))
            return Answer(sampleId, GatewayOrderStatus.NoOrders, "Patient identity on the bill changed after tube allocation.");

        var services = tube.Tests.Select(x => x.ServiceID).Distinct().ToArray();
        var maps = await db.LabGatewayMappings.AsNoTracking()
            .Where(x => x.GatewayID == gatewayId && x.DeviceID == deviceId && services.Contains(x.ServiceID)).ToListAsync(ct);
        if (maps.Count == 0) return Answer(sampleId, GatewayOrderStatus.NoOrders, "No test on this tube is mapped to this analyzer.");

        var codes = new List<string>(); var skipped = new List<string>();
        foreach (var link in tube.Tests.OrderBy(x => x.ID))
        {
            var candidates = maps.Where(m => m.ServiceID == link.ServiceID).Select(m => (link, m)).ToList();
            if (candidates.Count == 0) continue;
            var service = link.ServiceID;
            if (!await db.EmergencyMemoItems.AnyAsync(x => x.ID == link.MemoItemID && x.MemoID == memo && x.TestID == service && x.Quantity >= link.Occurrence, ct))
            { skipped.Add("a test was removed from the bill"); continue; }
            if (await db.DiagnosticCashMemoReturnItems.AnyAsync(x => x.CashMemoItem!.MemoID == memo && x.ServiceID == service && x.Return!.Status == "Posted", ct))
            { skipped.Add("a test was returned"); continue; }
            var sample = await db.LabSampleCollections.AsNoTracking().SingleOrDefaultAsync(x => x.MemoID == memo && x.ServiceID == service, ct);
            if (sample?.Status == "Completed" || await db.LabTestResults.AnyAsync(x => x.MemoID == memo && x.ServiceID == service && x.IsVerified, ct))
            { skipped.Add("a report is already completed or verified"); continue; }
            var limit = OrderCodeLimit(deviceId);
            foreach (var (_, map) in await PickSampleMappingAsync(db, candidates, ct))
            {
                var code = map.TestCode.Trim();
                if (code.Length == 0 || code.Length > limit) { skipped.Add($"code '{code}' is longer than {limit} characters"); continue; }
                if (!codes.Contains(code, StringComparer.Ordinal)) codes.Add(code);
            }
        }
        if (codes.Count == 0)
            return Answer(sampleId, GatewayOrderStatus.NoOrders, skipped.Count > 0 ? "Nothing to run: " + string.Join("; ", skipped.Distinct()) + "." : "Nothing to run on this analyzer.");
        return new GatewayOrderAnswer { SampleId = sampleId, Status = GatewayOrderStatus.Orders, Assays = codes,
            Detail = skipped.Count > 0 ? "Some tests left out: " + string.Join("; ", skipped.Distinct()) + "." : "" };
    }

    private static GatewayOrderAnswer Answer(string sampleId, string status, string detail) =>
        new() { SampleId = sampleId, Status = status, Detail = detail };
}
