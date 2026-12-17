using System.Data;
using HPM.Web.Data;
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
}
