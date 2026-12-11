using System.Data;
using HPM.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace HPM.Web.Services;

public sealed partial class LabGatewayService
{
    private const string Bc760 = "BC760";
    private sealed record Bc760Parameter(string Code, string Name, string AnalyzerUnit, string ReportUnit);

    // Match the BC-760 ASTM test identifiers and the shipped CBC report layout.
    // Easy-W ESR has a separate method from Westergren. NRBC and PDW need unit review.
    private static readonly Bc760Parameter[] Bc760CbcProfile =
    [
        new("718-7", "Haemoglobin", "g/dL", "g/dL"),
        new("4544-3", "Haematocrit/PCV", "%", "%"),
        new("789-8", "RBC Count", "10^6/uL", "10^12/L"),
        new("787-2", "MCV", "fL", "fL"),
        new("785-6", "MCH", "pg", "pg"),
        new("786-4", "MCHC", "g/dL", "g/dL"),
        new("21000-5", "RDW-SD", "fL", "fL"),
        new("788-0", "RDW-CV", "%", "%"),
        new("6690-2", "Total Leucocyte Count", "10^3/uL", "10^9/L"),
        new("770-8", "Neutrophil", "%", "%"),
        new("736-9", "Lymphocyte", "%", "%"),
        new("5905-5", "Monocyte", "%", "%"),
        new("713-8", "Eosinophil", "%", "%"),
        new("706-2", "Basophil", "%", "%"),
        new("751-8", "Absolute Neutrophil", "10^3/uL", "10^9/L"),
        new("731-0", "Absolute Lymphocyte", "10^3/uL", "10^9/L"),
        new("742-7", "Absolute Monocyte", "10^3/uL", "10^9/L"),
        new("711-2", "Absolute Eosinophil", "10^3/uL", "10^9/L"),
        new("704-7", "Absolute Basophil", "10^3/uL", "10^9/L"),
        new("777-3", "Platelet Count", "10^3/uL", "10^9/L"),
        new("32623-1", "MPV", "fL", "fL"),
    ];

    public sealed record Bc760MappingOutcome(int Added, int AlreadyMapped, IReadOnlyList<string> NeedsReview);

    public static bool IsBc760CbcReport(string? name) =>
        string.Equals(name?.Trim(), "CBC, ESR", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(name?.Trim(), "Complete Blood Count (CBC) with ESR", StringComparison.OrdinalIgnoreCase);

    public Task<Bc760MappingOutcome> AddBc760CbcMappingsAsync(Guid gatewayId, int serviceId, CancellationToken ct = default) =>
        ResilientTransaction.ExecuteAsync(factory, async db =>
        {
            if (!await db.LabGatewayClients.AnyAsync(x => x.ID == gatewayId && x.Enabled, ct))
                throw new ArgumentException("Select an enabled lab PC gateway.");
            var service = await db.Services.AsNoTracking().SingleOrDefaultAsync(x => x.ID == serviceId, ct);
            if (service is null || !IsBc760CbcReport(service.Name))
                throw new ArgumentException("Select the CBC, ESR report.");

            var parameters = await db.LabTestParameters.AsNoTracking()
                .Where(x => x.ServiceID == serviceId && !x.IsHeading).ToListAsync(ct);
            var mappings = await db.LabGatewayMappings.AsNoTracking()
                .Where(x => x.GatewayID == gatewayId && x.DeviceID == Bc760).ToListAsync(ct);
            var added = 0;
            var alreadyMapped = 0;
            var needsReview = new List<string>();

            foreach (var entry in Bc760CbcProfile)
            {
                var matches = parameters.Where(x => string.Equals(x.ParameterName.Trim(), entry.Name, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(x.Unit?.Trim(), entry.ReportUnit, StringComparison.Ordinal)).Take(2).ToArray();
                if (matches.Length != 1)
                {
                    needsReview.Add(entry.Name);
                    continue;
                }

                var parameter = matches[0];
                if (mappings.Any(x => x.ServiceID == serviceId &&
                    (x.ParameterID == parameter.ID || string.Equals(x.TestCode, entry.Code, StringComparison.OrdinalIgnoreCase))))
                {
                    alreadyMapped++;
                    continue;
                }
                if (mappings.Any(x => string.Equals(x.TestCode, entry.Code, StringComparison.OrdinalIgnoreCase)))
                {
                    needsReview.Add(entry.Name);
                    continue;
                }

                db.LabGatewayMappings.Add(new()
                {
                    GatewayID = gatewayId,
                    DeviceID = Bc760,
                    ServiceID = serviceId,
                    TestCode = entry.Code,
                    ParameterID = parameter.ID,
                    ExpectedUnit = entry.AnalyzerUnit,
                    ReportUnit = entry.AnalyzerUnit == entry.ReportUnit ? null : entry.ReportUnit
                });
                added++;
            }

            await db.SaveChangesAsync(ct);
            return new Bc760MappingOutcome(added, alreadyMapped, needsReview);
        }, IsolationLevel.Serializable, ct);
}
