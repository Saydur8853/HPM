using System.Data;
using System.Text.Json;
using Hpm.LabIntegration;
using HPM.Web.Data;
using HPM.Web.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace HPM.Web.Services;

public sealed partial class LabGatewayService
{
    public sealed record GatewayDeleteOutcome(string Name, int MappingsRemoved);

    // A lab PC that never sent a result can be removed with its mappings.
    // One that did must stay (disabled if unwanted), so its received results keep their source.
    public static bool CanDeleteGateway(DateTime? lastSeenAt, bool hasReceivedResults) => lastSeenAt is null && !hasReceivedResults;

    public Task<GatewayDeleteOutcome> DeleteUnusedGatewayAsync(Guid gatewayId, CancellationToken ct = default) =>
        ResilientTransaction.ExecuteAsync(factory, async db =>
        {
            var client = await db.LabGatewayClients.SingleOrDefaultAsync(x => x.ID == gatewayId, ct)
                ?? throw new InvalidOperationException("This lab PC was already deleted.");
            var hasResults = await db.LabGatewayIncomingResults.AnyAsync(x => x.GatewayID == gatewayId, ct);
            if (!CanDeleteGateway(client.LastSeenAt, hasResults))
                throw new InvalidOperationException("This lab PC has sent results, so it cannot be deleted. Disable it instead; its results stay on record.");

            var mappings = await db.LabGatewayMappings.Where(x => x.GatewayID == gatewayId).ToListAsync(ct);
            db.LabGatewayMappings.RemoveRange(mappings);
            db.LabGatewayClients.Remove(client);
            await db.SaveChangesAsync(ct);
            return new GatewayDeleteOutcome(client.Name, mappings.Count);
        }, IsolationLevel.Serializable, ct);

    private static readonly JsonSerializerOptions HealthJson = new(JsonSerializerDefaults.Web);

    /// <summary>Keeps the lab PC's latest self-check; an older report (sent late) never replaces a newer one.</summary>
    public async Task SaveHealthAsync(Guid gatewayId, GatewayHealthReport report, string? remoteAddress, CancellationToken ct = default)
    {
        if (!report.IsValid()) throw new ArgumentException("Invalid health report.");
        await using var db = await factory.CreateDbContextAsync(ct);
        var row = await db.LabGatewayHealth.SingleOrDefaultAsync(x => x.GatewayID == gatewayId, ct);
        if (row is not null && ReadHealth(row.ReportJson)?.GeneratedAt > report.GeneratedAt) return;
        if (row is null) db.LabGatewayHealth.Add(row = new LabGatewayHealth { GatewayID = gatewayId });
        row.ReportedAt = DateTime.UtcNow;
        row.Version = report.Version;
        row.MachineName = string.IsNullOrWhiteSpace(report.MachineName) ? null : report.MachineName;
        row.Overall = report.Overall;
        row.ReportJson = JsonSerializer.Serialize(report, HealthJson);
        row.RemoteAddress = remoteAddress?[..Math.Min(remoteAddress.Length, 45)];
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException) { } // A first report raced another from the same PC: that one is kept, the next minute brings a new one.
    }

    public static GatewayHealthReport? ReadHealth(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<GatewayHealthReport>(json, HealthJson); }
        catch (JsonException) { return null; }
    }

    public sealed record GatewayStatus(LabGatewayClient Client, LabGatewayHealth? Health, GatewayHealthReport? Report,
        IReadOnlyDictionary<string, DateTime> LastResultByDevice);

    /// <summary>Every lab PC with its latest self-check and, per analyzer, when HPM last received a result from it.</summary>
    public async Task<List<GatewayStatus>> ListStatusAsync(CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var clients = await db.LabGatewayClients.AsNoTracking().OrderByDescending(x => x.Enabled).ThenBy(x => x.Name).ToListAsync(ct);
        var health = await db.LabGatewayHealth.AsNoTracking().ToDictionaryAsync(x => x.GatewayID, ct);
        var last = (await db.LabGatewayIncomingResults.AsNoTracking()
                .GroupBy(x => new { x.GatewayID, x.DeviceID })
                .Select(g => new { g.Key.GatewayID, g.Key.DeviceID, At = g.Max(x => x.ReceivedAt) })
                .ToListAsync(ct))
            .GroupBy(x => x.GatewayID)
            .ToDictionary(g => g.Key, g => (IReadOnlyDictionary<string, DateTime>)g.ToDictionary(x => x.DeviceID, x => x.At));
        return clients.Select(c =>
        {
            var row = health.GetValueOrDefault(c.ID);
            return new GatewayStatus(c, row, ReadHealth(row?.ReportJson), last.GetValueOrDefault(c.ID) ?? new Dictionary<string, DateTime>());
        }).ToList();
    }
}
