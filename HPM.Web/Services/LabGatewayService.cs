using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Hpm.LabIntegration;
using HPM.Web.Data;
using HPM.Web.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace HPM.Web.Services;

public sealed partial class LabGatewayService(IDbContextFactory<HpmDbContext> factory)
{
    public static string HashToken(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    public static bool TokenMatches(string token, string hash) => token.Length is >= 32 and <= 256
        && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(HashToken(token)), Encoding.ASCII.GetBytes(hash));

    public Task<GatewayReceipt> ReceiveAsync(Guid gatewayId, GatewayResultRequest request, CancellationToken ct = default)
    {
        if (!request.IsValid()) throw new ArgumentException("Invalid result payload.");
        return ResilientTransaction.ExecuteAsync(factory, async db =>
        {
            var client = await db.LabGatewayClients.SingleAsync(x => x.ID == gatewayId && x.Enabled, ct);
            var hash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(request)));
            var previous = await db.LabGatewayIncomingResults.SingleOrDefaultAsync(x => x.GatewayID == gatewayId && x.EventID == request.EventId, ct);
            if (previous != null)
            {
                if (previous.PayloadHash != hash) throw new InvalidOperationException("Event ID already used with a different payload.");
                return new GatewayReceipt(request.EventId, "Stored");
            }
            if (!await HasRegisteredSampleAsync(db, request.SampleId, ct))
                throw new ArgumentException("No registered HPM tube or billed legacy sample matches this identifier. The result was not stored in HPM.", nameof(GatewayResultRequest.SampleId));

            db.LabGatewayIncomingResults.Add(new()
            {
                GatewayID = gatewayId, EventID = request.EventId, PayloadHash = hash,
                DeviceID = request.DeviceId, SampleID = request.SampleId, TestCode = request.TestCode,
                Value = request.Value, Unit = request.Unit ?? "", ReferenceRange = request.ReferenceRange ?? "",
                Flag = request.Flag ?? "", CompletedAtRaw = request.CompletedAtRaw ?? "", SourceStatus = request.SourceStatus ?? ""
            });
            client.LastSeenAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            return new GatewayReceipt(request.EventId, "Stored");
        }, IsolationLevel.Serializable, ct);
    }

    private static async Task<bool> HasRegisteredSampleAsync(HpmDbContext db, string sampleId, CancellationToken ct)
    {
        if (LabTubeCode.IsTubeCode(sampleId))
            return await db.LabSpecimens.AnyAsync(x => x.Barcode == sampleId, ct);

        return LabSampleCode.TryParse(sampleId, out var memoId, out var serviceId)
            && await db.EmergencyMemoItems.AnyAsync(x => x.MemoID == memoId && x.TestID == serviceId, ct);
    }

    public Task<string> ImportAsync(long id, int reviewer, CancellationToken ct = default, bool confirmMissingStatus = false) =>
        ResilientTransaction.ExecuteAsync(factory, async db =>
        {
            var row = await db.LabGatewayIncomingResults.SingleAsync(x => x.ID == id, ct);
            if (row.Status is "Imported" or "Rejected") return $"Result already {row.Status.ToLowerInvariant()}.";
            var error = await CheckAndImportAsync(db, row, ct, confirmMissingStatus);
            row.Detail = error ?? row.Detail;
            row.Status = error == null ? "Imported" : "Needs attention";
            row.ReviewedAt = DateTime.UtcNow; row.ReviewedBy = reviewer;
            await db.SaveChangesAsync(ct);
            return row.Detail;
        }, IsolationLevel.Serializable, ct);

    private sealed record MachineMatch(long Memo, int Service, LabSpecimen? Tube, LabSpecimenTest? Order,
        LabTestParameter Parameter, string ReportValue, string? EffectiveUnit, LabSampleCollection Sample);

    // A test taken in several samples (OGTT) gets the same analyzer code (GLU) from each tube, mapped once per sample:
    // the tube's sample number picks the mapping whose parameter is in that place (1 Fasting, 2 after 1 hr …).
    public static async Task<List<(LabSpecimenTest link, LabGatewayMapping map)>> PickSampleMappingAsync(HpmDbContext db,
        List<(LabSpecimenTest link, LabGatewayMapping map)> candidates, CancellationToken ct)
    {
        if (candidates.Count < 2 || candidates.Select(x => x.link).Distinct().Count() != 1) return candidates;
        var link = candidates[0].link;
        var sampleCount = await db.LabTestSamples.CountAsync(x => x.ServiceID == link.ServiceID, ct);
        if (sampleCount < 2 || candidates.Count != sampleCount || link.SampleNo < 1 || link.SampleNo > sampleCount) return candidates;
        var parameterIds = candidates.Select(x => x.map.ParameterID).Distinct().ToArray();
        var inOrder = await db.LabTestParameters.Where(p => parameterIds.Contains(p.ID) && p.ServiceID == link.ServiceID)
            .OrderBy(p => p.SortOrder).ThenBy(p => p.ID).Select(p => p.ID).ToListAsync(ct);
        if (inOrder.Count != sampleCount) return candidates;
        return candidates.Where(x => x.map.ParameterID == inOrder[link.SampleNo - 1]).ToList();
    }

    private static async Task<(MachineMatch? Match, string? Error)> ResolveImportAsync(HpmDbContext db,
        LabGatewayIncomingResult row, CancellationToken ct, bool confirmMissingStatus)
    {
        if (!await db.LabGatewayClients.AnyAsync(x => x.ID == row.GatewayID && x.Enabled, ct)) return (null, "Gateway is disabled.");
        long memo; int service; LabSpecimen? tube = null; LabSpecimenTest? order = null;
        LabGatewayMapping? mapping;
        if (LabTubeCode.IsTubeCode(row.SampleID))
        {
            tube = await db.LabSpecimens.Include(x => x.Tests).SingleOrDefaultAsync(x => x.Barcode == row.SampleID, ct);
            if (tube == null) return (null, "Unknown tube ID. Scan the complete HPM tube barcode.");
            if (tube.Status != "Received" || !await LabSpecimenService.AncestorsUsableAsync(db, tube, ct))
                return (null, "Specimen is not received, or it/its parent was rejected or replaced. Review specimen history.");
            memo = tube.MemoID;
            if (!await db.EmergencyMemos.AnyAsync(x => x.ID == memo && x.PatientID == tube.PatientID, ct))
                return (null, "Patient identity on the bill changed after tube allocation. Review the specimen.");
            var specimenId = tube.ID;
            var maps = await db.LabGatewayMappings.Where(x => x.GatewayID == row.GatewayID && x.DeviceID == row.DeviceID
                && x.TestCode == row.TestCode && db.LabSpecimenTests.Any(ordered => ordered.SpecimenID == specimenId && ordered.ServiceID == x.ServiceID)).ToListAsync(ct);
            var candidates = (from link in tube.Tests join map in maps on link.ServiceID equals map.ServiceID select (link, map)).ToList();
            if (candidates.Count == 0) return (null, "No machine test mapping exists for this tube's ordered tests.");
            candidates = await PickSampleMappingAsync(db, candidates, ct);
            if (candidates.Count != 1) return (null, "Ambiguous result: more than one ordered test/occurrence matches. Review mapping and specimen assignments; no result was copied.");
            (order, mapping) = candidates[0]; service = order.ServiceID;
            if (!await db.EmergencyMemoItems.AnyAsync(x => x.ID == order.MemoItemID && x.MemoID == memo && x.TestID == service && x.Quantity >= order.Occurrence, ct))
                return (null, "The tube's ordered test occurrence was changed or removed from the bill.");
        }
        else
        {
            if (!LabSampleCode.TryParse(row.SampleID, out memo, out service)) return (null, "Unknown sample format. Use the HPM numeric tube barcode or a legacy SMP-{bill}-{test} barcode.");
            if (await db.LabSpecimenTests.AnyAsync(x => x.Specimen!.MemoID == memo && x.ServiceID == service, ct))
                return (null, "This order now uses unique tube IDs. Legacy barcode is blocked; review the original sample before proceeding.");
            var legacyItems = await db.EmergencyMemoItems.Where(x => x.MemoID == memo && x.TestID == service).ToListAsync(ct);
            if (legacyItems.Sum(x => x.Quantity) > 1) return (null, "Legacy barcode is ambiguous for repeated ordered tests. Use a unique tube per occurrence.");
            mapping = await db.LabGatewayMappings.SingleOrDefaultAsync(x => x.GatewayID == row.GatewayID && x.DeviceID == row.DeviceID && x.TestCode == row.TestCode && x.ServiceID == service, ct);
        }
        if (!await db.EmergencyMemos.AnyAsync(x => x.ID == memo, ct)
            || !await db.EmergencyMemoItems.AnyAsync(x => x.MemoID == memo && x.TestID == service, ct)) return (null, "Sample does not belong to an existing billed test.");
        if (await db.DiagnosticCashMemoReturnItems.AnyAsync(x => x.CashMemoItem!.MemoID == memo && x.ServiceID == service && x.Return!.Status == "Posted", ct))
            return (null, "This test has a posted return. Review the bill before proceeding.");
        var sample = await db.LabSampleCollections.SingleOrDefaultAsync(x => x.MemoID == memo && x.ServiceID == service, ct);
        if (sample?.CollectedAt == null) return (null, "Sample collection has not been recorded in HPM.");
        if (sample.Status == "Completed" || await db.LabTestResults.AnyAsync(x => x.MemoID == memo && x.ServiceID == service && x.IsVerified, ct))
            return (null, "Report is completed or verified. Use the existing amendment workflow; automatic replacement is blocked.");
        if (mapping == null) return (null, "No machine test mapping exists for this ordered test.");
        var parameter = await db.LabTestParameters.SingleOrDefaultAsync(x => x.ID == mapping.ParameterID && x.ServiceID == service, ct);
        if (parameter == null) return (null, "Mapped report parameter no longer exists for this test.");
        if (!string.Equals(row.Unit.Trim(), mapping.ExpectedUnit.Trim(), StringComparison.Ordinal)) return (null, "Analyzer unit differs from the configured mapping. No conversion was performed.");
        var reportUnit = string.IsNullOrWhiteSpace(mapping.ReportUnit) ? mapping.ExpectedUnit : mapping.ReportUnit;
        if (!string.Equals(parameter.Unit?.Trim() ?? "", reportUnit.Trim(), StringComparison.Ordinal)) return (null, "Report parameter unit changed. Update the mapping before importing.");
        if (parameter.IsHeading) return (null, "Mapped report parameter is a section heading. Map the analyzer code to a result parameter.");
        if (!LabValueConversion.TryConvert(row.Value, mapping.ValueFactor, mapping.ValueFormat, out var reportValue))
            return (null, "Analyzer value is not a number, so the configured unit conversion could not be applied.");
        if (!string.IsNullOrEmpty(row.SourceStatus) && row.SourceStatus != "F") return (null, "Analyzer result is not final (F). Review or wait for a final result.");
        if (tube != null && string.IsNullOrEmpty(row.SourceStatus) && !confirmMissingStatus)
            return (null, "Analyzer did not supply final status. Confirm result suitability on the analyzer and explicitly acknowledge review before importing.");
        var isConverted = mapping.ValueFactor is { } factor && factor != 1m;
        var effectiveUnit = isConverted
            ? parameter.Unit
            : (!string.IsNullOrWhiteSpace(row.Unit) ? row.Unit.Trim() : parameter.Unit);
        return (new MachineMatch(memo, service, tube, order, parameter, reportValue, effectiveUnit, sample), null);
    }

    private static async Task<string?> CheckAndImportAsync(HpmDbContext db, LabGatewayIncomingResult row, CancellationToken ct, bool confirmMissingStatus)
    {
        var (match, error) = await ResolveImportAsync(db, row, ct, confirmMissingStatus);
        return match == null ? error : await StoreImportAsync(db, row, match, ct);
    }

    private static async Task<string?> StoreImportAsync(HpmDbContext db, LabGatewayIncomingResult row,
        MachineMatch match, CancellationToken ct, bool preserveDraft = false)
    {
        var (memo, service, tube, order, parameter, reportValue, effectiveUnit, sample) = match;
        var existing = await db.LabTestResults.Where(x => x.MemoID == memo && x.ServiceID == service
            && (x.ParameterID == parameter.ID || (x.ParameterID == null && x.ParameterName == parameter.ParameterName))).ToListAsync(ct);
        if (order != null)
        {
            if (!preserveDraft && existing.Any(x => x.MemoItemID == null && !string.IsNullOrWhiteSpace(x.ResultValue)))
                return "An existing legacy result has no order occurrence. Reconcile it before importing tube results.";
            existing = existing.Where(x => x.MemoItemID == null || (x.MemoItemID == order.MemoItemID && x.Occurrence == order.Occurrence)).ToList();
        }
        if (existing.Count > 1 || existing.Any(x => x.MachineValue != null || x.IsVerified
                || (x.SpecimenID.HasValue && x.SpecimenID != tube?.ID)
                || (!preserveDraft && !string.IsNullOrWhiteSpace(x.ResultValue))))
            return "A result already exists for this parameter. Review the rerun manually; existing values were preserved.";
        var result = existing.SingleOrDefault() ?? new LabTestResult { MemoID = memo, ServiceID = service, ParameterName = parameter.ParameterName };
        if (result.ID == 0) db.LabTestResults.Add(result);
        var keepDraft = preserveDraft && !string.IsNullOrWhiteSpace(result.ResultValue);
        result.ParameterID = parameter.ID; result.ParameterName = parameter.ParameterName;
        result.SpecimenID = tube?.ID; result.MemoItemID = order?.MemoItemID; result.Occurrence = order?.Occurrence;
        var machineFlag = row.Flag.Split('^')[0].Trim().ToUpperInvariant() switch
        {
            "" or "N" or "NORMAL" => "Normal",
            "H" or "HH" or "HIGH" => "High",
            "L" or "LL" or "LOW" => "Low",
            _ => "Abnormal"
        };
        if (!keepDraft)
        {
            result.ResultValue = reportValue;
            result.Unit = effectiveUnit;
            result.ReferenceRange = parameter.ReferenceRange;
            result.Flag = machineFlag;
            result.EditedBy = null;
            result.EditedAt = null;
            result.ReportedAt = null;
            result.ReportedBy = null;
        }
        result.MachineValue = reportValue;
        result.MachineFlag = machineFlag;
        result.MachineSourceResultId = row.ID;
        row.MemoID = memo; row.ServiceID = service;
        row.SpecimenID = tube?.ID;
        row.Detail = $"Imported as unverified: {parameter.ParameterName}. Review in Pathology Results before verification.";
        if (tube != null && string.IsNullOrEmpty(row.SourceStatus)) row.Detail += " Missing analyzer final status explicitly reviewed.";
        sample.Status = "InProcess";
        return null;
    }

    public Task RejectAsync(long id, int reviewer, string reason, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(reason) || reason.Length > 250) throw new ArgumentException("Enter a rejection reason (up to 250 characters).");
        return ResilientTransaction.ExecuteAsync(factory, async db =>
        {
            var row = await db.LabGatewayIncomingResults.SingleAsync(x => x.ID == id, ct);
            if (row.Status is "Imported" or "Rejected") throw new InvalidOperationException("This result has already been reviewed.");
            row.Status = "Rejected"; row.Detail = reason.Trim(); row.ReviewedAt = DateTime.UtcNow; row.ReviewedBy = reviewer;
            await db.SaveChangesAsync(ct); return true;
        }, IsolationLevel.Serializable, ct);
    }
}
