using System.Data;
using System.Text.RegularExpressions;
using HPM.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace HPM.Web.Services;

public sealed partial class LabGatewayService
{
    private const string Bc760 = "BC760";
    private sealed record Bc760Parameter(string Code, string Name, string AnalyzerUnit, string ReportUnit);
    public sealed record KnownExtraMachineParameter(string Code, string Name, string Unit, string Group, string? DefaultReferenceRange);

    // Non-clinical analyzer audit/review status flags (never clinical report parameters).
    private static readonly HashSet<string> Bc760AuditCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        "16358", // TotalAuditResult
        "09999", // AuditResult
    };

    // Known Mindray BC-760 extra clinical parameters that may arrive alongside a CBC run.
    private static readonly KnownExtraMachineParameter[] Bc760ExtraParameters =
    [
        new("51584-1", "IMG#",  "10^9/L", "WBC",       null),
        new("38518-7", "IMG%",  "%",      "WBC",       null),
        new("32207-3", "PDW",   "fL",     "Platelets", "9.0 - 17.0"),
        new("10002",   "PCT",   "%",      "Platelets", "0.108 - 0.282"),
        new("10013",   "P-LCC", "10^9/L", "Platelets", "30 - 90"),
        new("10014",   "P-LCR", "%",      "Platelets", "11.0 - 45.0"),
        new("10041",   "IPF",   "%",      "Platelets", "0.9 - 10.0"),
        new("30392-5", "NRBC#", "10^9/L", "RBC",       null),
        new("26461-4", "NRBC%", "%",      "RBC",       null),
    ];

    public static bool IsAnalyzerAuditCode(string? deviceId, string? testCode) =>
        string.Equals(deviceId?.Trim(), Bc760, StringComparison.OrdinalIgnoreCase) &&
        !string.IsNullOrWhiteSpace(testCode) &&
        Bc760AuditCodes.Contains(testCode.Trim());

    public static KnownExtraMachineParameter? FindKnownExtraParameter(string? deviceId, string? testCode)
    {
        if (!string.Equals(deviceId?.Trim(), Bc760, StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(testCode))
            return null;
        var code = testCode.Trim();
        return Bc760ExtraParameters.FirstOrDefault(x => string.Equals(x.Code, code, StringComparison.OrdinalIgnoreCase));
    }

    public static string? ResolveRelatedGroupForExtra(string? parameterName)
    {
        if (string.IsNullOrWhiteSpace(parameterName)) return null;
        var name = parameterName.Trim();
        var known = Bc760ExtraParameters.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
        if (known != null) return known.Group;
        if (name.Contains("IMG", StringComparison.OrdinalIgnoreCase)) return "WBC";
        if (name.Contains("PDW", StringComparison.OrdinalIgnoreCase) || name.Contains("PCT", StringComparison.OrdinalIgnoreCase)
            || name.Contains("P-LC", StringComparison.OrdinalIgnoreCase) || name.Contains("PLC", StringComparison.OrdinalIgnoreCase)
            || name.Contains("IPF", StringComparison.OrdinalIgnoreCase) || name.Contains("Platelet", StringComparison.OrdinalIgnoreCase))
            return "Platelets";
        if (name.Contains("NRBC", StringComparison.OrdinalIgnoreCase)) return "RBC";
        return null;
    }

    public static string FormatAnalyzerRange(string? rawRange, string? fallbackRange)
    {
        if (!string.IsNullOrWhiteSpace(rawRange))
        {
            var parts = rawRange.Split('^', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length == 2)
            {
                // Ignore mindray sentinel ranges like 0.00^999.99 or 0.0^100.0
                var isSentinel = (parts[1] is "999.99" or "999.9" or "999" or "100.0" or "100") && (parts[0] is "0" or "0.0" or "0.00");
                if (!isSentinel) return $"{parts[0]} - {parts[1]}";
            }
            else if (parts.Length == 1)
            {
                return parts[0];
            }
        }
        return fallbackRange ?? "";
    }

    /// <summary>
    /// Orders report rows in template order while inserting report-only extra parameters (ParameterID == null)
    /// right at the end of their related CBC group (RBC, WBC, or Platelets).
    /// </summary>
    public static List<HPM.Web.Data.Entities.LabTestResult> OrderResultsWithRelatedGroups(
        IReadOnlyList<HPM.Web.Data.Entities.LabTestParameter> templates,
        IReadOnlyList<HPM.Web.Data.Entities.LabTestResult> rows)
    {
        var templateOrder = templates.Select((t, idx) => (Template: t, Index: idx)).ToList();
        var mappedRows = new List<(int Index, HPM.Web.Data.Entities.LabTestResult Row)>();
        var extraRows = new List<HPM.Web.Data.Entities.LabTestResult>();

        foreach (var row in rows)
        {
            var match = templateOrder.FirstOrDefault(x =>
                (row.ParameterID.HasValue && x.Template.ID == row.ParameterID.Value) ||
                string.Equals(x.Template.ParameterName.Trim(), row.ParameterName?.Trim(), StringComparison.OrdinalIgnoreCase));
            if (match.Template != null)
                mappedRows.Add((match.Index, row));
            else
                extraRows.Add(row);
        }

        var ordered = mappedRows.OrderBy(x => x.Index).Select(x => x.Row).ToList();
        if (extraRows.Count == 0) return ordered;

        foreach (var extra in extraRows)
        {
            var group = ResolveRelatedGroupForExtra(extra.ParameterName);
            var insertAt = FindGroupInsertionIndex(ordered, group);
            if (insertAt >= 0 && insertAt <= ordered.Count)
                ordered.Insert(insertAt, extra);
            else
                ordered.Add(extra);
        }
        return ordered;
    }

    private static int FindGroupInsertionIndex(IReadOnlyList<HPM.Web.Data.Entities.LabTestResult> ordered, string? group)
    {
        if (string.IsNullOrWhiteSpace(group)) return ordered.Count;
        var lastMatch = -1;
        for (var i = 0; i < ordered.Count; i++)
        {
            var name = ordered[i].ParameterName?.Trim() ?? "";
            if (BelongsToGroup(name, group)) lastMatch = i;
        }
        return lastMatch >= 0 ? lastMatch + 1 : ordered.Count;
    }

    public static bool BelongsToGroup(string parameterName, string group)
    {
        if (string.IsNullOrWhiteSpace(parameterName)) return false;
        return group switch
        {
            "RBC" => parameterName.Contains("Haemoglobin", StringComparison.OrdinalIgnoreCase)
                || parameterName.Contains("Hemoglobin", StringComparison.OrdinalIgnoreCase)
                || parameterName.Contains("RBC", StringComparison.OrdinalIgnoreCase)
                || parameterName.Contains("HCT", StringComparison.OrdinalIgnoreCase)
                || parameterName.Contains("PCV", StringComparison.OrdinalIgnoreCase)
                || parameterName.Contains("MCV", StringComparison.OrdinalIgnoreCase)
                || parameterName.Contains("MCH", StringComparison.OrdinalIgnoreCase)
                || parameterName.Contains("RDW", StringComparison.OrdinalIgnoreCase)
                || parameterName.Contains("NRBC", StringComparison.OrdinalIgnoreCase),
            "WBC" => parameterName.Contains("WBC", StringComparison.OrdinalIgnoreCase)
                || parameterName.Contains("Leucocyte", StringComparison.OrdinalIgnoreCase)
                || parameterName.Contains("Leukocyte", StringComparison.OrdinalIgnoreCase)
                || parameterName.Contains("Neutrophil", StringComparison.OrdinalIgnoreCase)
                || parameterName.Contains("Lymphocyte", StringComparison.OrdinalIgnoreCase)
                || parameterName.Contains("Monocyte", StringComparison.OrdinalIgnoreCase)
                || parameterName.Contains("Eosinophil", StringComparison.OrdinalIgnoreCase)
                || parameterName.Contains("Basophil", StringComparison.OrdinalIgnoreCase)
                || parameterName.Contains("IMG", StringComparison.OrdinalIgnoreCase),
            "Platelets" => parameterName.Contains("Platelet", StringComparison.OrdinalIgnoreCase)
                || parameterName.Equals("PLT", StringComparison.OrdinalIgnoreCase)
                || parameterName.Equals("MPV", StringComparison.OrdinalIgnoreCase)
                || parameterName.Equals("PDW", StringComparison.OrdinalIgnoreCase)
                || parameterName.Equals("PCT", StringComparison.OrdinalIgnoreCase)
                || parameterName.Contains("P-LC", StringComparison.OrdinalIgnoreCase)
                || parameterName.Equals("IPF", StringComparison.OrdinalIgnoreCase),
            _ => false
        };
    }

    // Match the BC-760 ASTM test identifiers and the shipped CBC report layout.
    // Easy-W ESR has a separate method from Westergren. PDW needs unit review.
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
        // NRBC per 100 WBC; the report shows the same number with its % unit.
        new("26461-4", "NRBC", "/100WBC", "%"),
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

    public sealed record CbcParameterCopyOutcome(int Added, int AlreadyPresent, int SkippedEsr);

    /// <summary>
    /// Any CBC-family report the BC-760 can fill: "CBC", "CBC, ESR", "CBC, ESR with Blood Film", "Complete Blood Count ...".
    /// Several of them may map the same analyzer codes; an import only uses the test actually ordered on the tube.
    /// </summary>
    public static bool IsBc760CbcReport(string? name) =>
        !string.IsNullOrWhiteSpace(name) &&
        (Regex.IsMatch(name, @"\bCBC\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)
         || name.Contains("Complete Blood Count", StringComparison.OrdinalIgnoreCase));

    private static bool MentionsEsr(string? text) =>
        !string.IsNullOrWhiteSpace(text) && Regex.IsMatch(text, @"\bESR\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// Gives a CBC report the report parameters of another CBC report (names, units, ranges, headings, order).
    /// Only adds what is missing; existing parameters and results are never changed. ESR rows are left out when the
    /// target test's name does not include ESR.
    /// </summary>
    public Task<CbcParameterCopyOutcome> CopyCbcParametersAsync(int fromServiceId, int toServiceId, CancellationToken ct = default) =>
        ResilientTransaction.ExecuteAsync(factory, async db =>
        {
            if (fromServiceId == toServiceId) throw new ArgumentException("Choose two different CBC reports.");
            var names = await db.Services.AsNoTracking().Where(x => x.ID == fromServiceId || x.ID == toServiceId)
                .ToDictionaryAsync(x => x.ID, x => x.Name, ct);
            if (!names.TryGetValue(fromServiceId, out var fromName) || !IsBc760CbcReport(fromName)
                || !names.TryGetValue(toServiceId, out var toName) || !IsBc760CbcReport(toName))
                throw new ArgumentException("Select CBC reports for both the source and the target.");
            var source = await db.LabTestParameters.AsNoTracking().Where(x => x.ServiceID == fromServiceId)
                .OrderBy(x => x.SortOrder).ThenBy(x => x.ID).ToListAsync(ct);
            if (source.Count == 0) throw new ArgumentException("The source CBC report has no parameters to copy.");
            var target = await db.LabTestParameters.Where(x => x.ServiceID == toServiceId).ToListAsync(ct);
            var keepEsr = MentionsEsr(toName);
            int added = 0, present = 0, skippedEsr = 0;
            foreach (var p in source)
            {
                if (!keepEsr && MentionsEsr(p.ParameterName)) { skippedEsr++; continue; }
                if (target.Any(x => DiagnosticStarterCatalogService.SameParameter(x.ParameterName, p.ParameterName))) { present++; continue; }
                var copy = new HPM.Web.Data.Entities.LabTestParameter
                {
                    ServiceID = toServiceId, ParameterName = p.ParameterName, Unit = p.Unit, ReferenceRange = p.ReferenceRange,
                    SortOrder = p.SortOrder, IsHeading = p.IsHeading, IsOptional = p.IsOptional
                };
                db.LabTestParameters.Add(copy);
                target.Add(copy);
                added++;
            }
            await db.SaveChangesAsync(ct);
            return new CbcParameterCopyOutcome(added, present, skippedEsr);
        }, IsolationLevel.Serializable, ct);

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
