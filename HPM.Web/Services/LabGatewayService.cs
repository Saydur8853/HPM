using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Hpm.LabIntegration;
using HPM.Web.Data;
using HPM.Web.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace HPM.Web.Services;

public sealed class LabGatewayService(IDbContextFactory<HpmDbContext> factory)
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

    public Task<string> ImportAsync(long id, int reviewer, CancellationToken ct = default) =>
        ResilientTransaction.ExecuteAsync(factory, async db =>
        {
            var row = await db.LabGatewayIncomingResults.SingleAsync(x => x.ID == id, ct);
            if (row.Status is "Imported" or "Rejected") return $"Result already {row.Status.ToLowerInvariant()}.";
            var error = await CheckAndImportAsync(db, row, ct);
            row.Detail = error ?? row.Detail;
            row.Status = error == null ? "Imported" : "Needs attention";
            row.ReviewedAt = DateTime.UtcNow; row.ReviewedBy = reviewer;
            await db.SaveChangesAsync(ct);
            return row.Detail;
        }, IsolationLevel.Serializable, ct);

    private static async Task<string?> CheckAndImportAsync(HpmDbContext db, LabGatewayIncomingResult row, CancellationToken ct)
    {
        if (!await db.LabGatewayClients.AnyAsync(x => x.ID == row.GatewayID && x.Enabled, ct)) return "Gateway is disabled.";
        if (!LabSampleCode.TryParse(row.SampleID, out var memo, out var service)) return "Unknown sample format. Use the HPM tube barcode SMP-{bill}-{test}.";
        if (!await db.EmergencyMemos.AnyAsync(x => x.ID == memo, ct)
            || !await db.EmergencyMemoItems.AnyAsync(x => x.MemoID == memo && x.TestID == service, ct)) return "Sample does not belong to an existing billed test.";
        if (await db.DiagnosticCashMemoReturnItems.AnyAsync(x => x.CashMemoItem!.MemoID == memo && x.ServiceID == service && x.Return!.Status == "Posted", ct))
            return "This test has a posted return. Review the bill before proceeding.";
        var sample = await db.LabSampleCollections.SingleOrDefaultAsync(x => x.MemoID == memo && x.ServiceID == service, ct);
        if (sample?.CollectedAt == null) return "Sample collection has not been recorded in HPM.";
        if (sample.Status == "Completed" || await db.LabTestResults.AnyAsync(x => x.MemoID == memo && x.ServiceID == service && x.IsVerified, ct))
            return "Report is completed or verified. Use the existing amendment workflow; automatic replacement is blocked.";
        var mapping = await db.LabGatewayMappings.SingleOrDefaultAsync(x => x.GatewayID == row.GatewayID && x.DeviceID == row.DeviceID && x.TestCode == row.TestCode && x.ServiceID == service, ct);
        if (mapping == null) return "No machine test mapping exists for this ordered test.";
        var parameter = await db.LabTestParameters.SingleOrDefaultAsync(x => x.ID == mapping.ParameterID && x.ServiceID == service, ct);
        if (parameter == null) return "Mapped report parameter no longer exists for this test.";
        if (!string.Equals(row.Unit.Trim(), mapping.ExpectedUnit.Trim(), StringComparison.Ordinal)) return "Analyzer unit differs from the configured mapping. No conversion was performed.";
        if (!string.Equals(parameter.Unit?.Trim() ?? "", mapping.ExpectedUnit.Trim(), StringComparison.Ordinal)) return "Report parameter unit changed. Update the mapping before importing.";
        if (!string.IsNullOrEmpty(row.SourceStatus) && row.SourceStatus != "F") return "Analyzer result is not final (F). Review or wait for a final result.";
        var existing = await db.LabTestResults.Where(x => x.MemoID == memo && x.ServiceID == service && x.ParameterName == parameter.ParameterName).ToListAsync(ct);
        if (existing.Count > 1 || existing.Any(x => !string.IsNullOrWhiteSpace(x.ResultValue))) return "A result already exists for this parameter. Review the rerun manually; existing values were preserved.";
        var result = existing.SingleOrDefault() ?? new LabTestResult { MemoID = memo, ServiceID = service, ParameterName = parameter.ParameterName };
        if (result.ID == 0) db.LabTestResults.Add(result);
        result.ResultValue = row.Value;
        result.Unit = parameter.Unit; result.ReferenceRange = parameter.ReferenceRange;
        result.Flag = row.Flag.Split('^')[0].Trim().ToUpperInvariant() switch
        {
            "" or "N" or "NORMAL" => "Normal",
            "H" or "HH" or "HIGH" => "High",
            "L" or "LL" or "LOW" => "Low",
            _ => "Abnormal"
        };
        result.IsVerified = false; result.ReportedAt = null; result.ReportedBy = null;
        row.MemoID = memo; row.ServiceID = service;
        row.Detail = $"Imported as unverified: {parameter.ParameterName}. Review in Pathology Results before verification.";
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
