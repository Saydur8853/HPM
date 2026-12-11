using System.Data;
using HPM.Web.Data;
using HPM.Web.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace HPM.Web.Services;

public sealed partial class LabGatewayService
{
    public sealed record MachineRunOption(long Id, string Device, string Barcode, string AnalyzerTime, DateTime ReceivedAt, bool NeedsFinalStatusConfirmation);
    public sealed record MachineDraftOutcome(IReadOnlyList<MachineRunOption> Runs, string? Notice = null);

    public async Task<HashSet<long>> BillsWithMachineResultsAsync(long[] billIds, CancellationToken ct = default)
    {
        if (billIds.Length == 0) return [];
        await using var db = await factory.CreateDbContextAsync(ct);
        var results = db.LabGatewayIncomingResults.Where(x => x.Status != "Rejected" && (x.SourceStatus == "F" || x.SourceStatus == ""));
        var tubeBills = from tube in db.LabSpecimens
                       join row in results on tube.Barcode equals row.SampleID
                       where EF.Constant(billIds).Contains(tube.MemoID)
                       select tube.MemoID;
        var legacyBills = db.EmergencyMemos.Where(bill => EF.Constant(billIds).Contains(bill.ID)
            && results.Any(row => row.SampleID.StartsWith("SMP-" + bill.ID + "-"))).Select(bill => bill.ID);
        return (await tubeBills.Union(legacyBills).ToListAsync(ct)).ToHashSet();
    }

    public Task<MachineDraftOutcome> FillReportDraftAsync(long memo, int service, int reviewer, long? selectedRun = null,
        bool confirmMissingStatus = false, CancellationToken ct = default) =>
        ResilientTransaction.ExecuteAsync(factory, async db =>
        {
            var barcodes = await db.LabSpecimenTests.Where(x => x.ServiceID == service && x.Specimen!.MemoID == memo)
                .Select(x => x.Specimen!.Barcode).Distinct().ToArrayAsync(ct);
            var legacy = $"SMP-{memo}-{service}";
            var inbox = db.LabGatewayIncomingResults.Where(x => x.Status != "Rejected" && x.Status != "Duplicate");
            var rows = await (barcodes.Length == 0 ? inbox.Where(x => x.SampleID == legacy)
                : inbox.Where(x => x.SampleID == legacy || EF.Constant(barcodes).Contains(x.SampleID))).ToListAsync(ct);
            var pending = rows.Where(x => x.Status is "Received" or "Needs attention").ToList();
            if (pending.Count == 0) return new MachineDraftOutcome([]);

            var orderedQuantity = await db.EmergencyMemoItems.Where(x => x.MemoID == memo && x.TestID == service).SumAsync(x => x.Quantity, ct);
            if (orderedQuantity != 1)
                return new MachineDraftOutcome([], "Machine results are on hold for this test. Check its individual tube and order occurrences.");

            var mappings = await db.LabGatewayMappings.Where(x => x.ServiceID == service)
                .Select(x => new { x.GatewayID, x.DeviceID, x.TestCode }).ToListAsync(ct);
            var mapped = mappings.Select(x => (x.GatewayID, x.DeviceID.ToUpperInvariant(), x.TestCode.ToUpperInvariant())).ToHashSet();
            var finalOrUnspecified = pending.Where(x => x.SourceStatus is "F" or "").ToList();
            var eligible = finalOrUnspecified.Where(x => mapped.Contains((x.GatewayID, x.DeviceID.ToUpperInvariant(), x.TestCode.ToUpperInvariant()))).ToList();
            if (eligible.Count == 0)
            {
                if (finalOrUnspecified.Count == 0) return new MachineDraftOutcome([], "Waiting for final machine results.");
                var codes = finalOrUnspecified.Select(x => $"{x.DeviceID} / {x.TestCode} ({x.Unit})").Distinct().Take(8);
                return new MachineDraftOutcome([], "Configure test mapping for the incoming machine codes: " + string.Join(", ", codes));
            }

            var usedRuns = rows.Where(x => x.Status == "Imported" && x.MemoID == memo && x.ServiceID == service).Select(RunKey).Distinct().ToList();
            var runs = eligible.GroupBy(RunKey).OrderByDescending(x => x.Max(r => r.ReceivedAt)).ToList();
            if (usedRuns.Count > 0)
            {
                runs = runs.Where(x => usedRuns.Count == 1 && x.Key == usedRuns[0]).ToList();
                if (runs.Count == 0) return new MachineDraftOutcome([], "A machine run is already saved for this report. Later runs are held for review.");
            }
            var options = runs.Select(run => new MachineRunOption(run.Min(x => x.ID), run.Key.DeviceID, run.Key.SampleID,
                run.Key.CompletedAtRaw, run.Max(x => x.ReceivedAt), run.Any(x => x.SourceStatus == ""))).ToList();
            var option = selectedRun.HasValue ? options.SingleOrDefault(x => x.Id == selectedRun) : options.Count == 1 ? options[0] : null;
            if (option == null || (option.NeedsFinalStatusConfirmation && !confirmMissingStatus))
                return new MachineDraftOutcome(options);

            var chosenRun = runs.Single(run => run.Min(x => x.ID) == option.Id);
            var matches = new List<(LabGatewayIncomingResult Row, MachineMatch Match)>();
            var issues = new HashSet<string>(StringComparer.Ordinal);
            foreach (var row in chosenRun)
            {
                var (match, error) = await ResolveImportAsync(db, row, ct, confirmMissingStatus);
                if (match?.Memo == memo && match.Service == service) matches.Add((row, match));
                else issues.Add(error ?? "A machine result could not be matched to this ordered test.");
            }

            var now = DateTime.UtcNow;
            foreach (var group in matches.GroupBy(x => x.Match.Parameter.ID))
            {
                var candidates = group.OrderBy(x => x.Row.ID).ToList();
                var (row, match) = candidates[0];
                if (candidates.Any(x => (x.Row.Value, x.Row.Unit, x.Row.Flag, x.Row.SourceStatus) != (row.Value, row.Unit, row.Flag, row.SourceStatus)))
                {
                    issues.Add($"Conflicting machine values for {match.Parameter.ParameterName} in the selected run.");
                    continue;
                }
                var error = await StoreImportAsync(db, row, match, ct, preserveDraft: true);
                if (error != null) { issues.Add(error); continue; }
                row.Status = "Imported";
                row.ReviewedAt = now;
                row.ReviewedBy = reviewer;
                foreach (var (duplicate, _) in candidates.Skip(1))
                {
                    duplicate.Status = "Duplicate";
                    duplicate.Detail = "Same value in the selected machine run.";
                    duplicate.ReviewedAt = now;
                    duplicate.ReviewedBy = reviewer;
                }
            }
            await db.SaveChangesAsync(ct);
            return new MachineDraftOutcome([], issues.Count == 0 ? null : string.Join(" ", issues.Take(3)));
        }, IsolationLevel.Serializable, ct);

    private static (Guid GatewayID, string DeviceID, string SampleID, string CompletedAtRaw) RunKey(LabGatewayIncomingResult row) =>
        (row.GatewayID, row.DeviceID, row.SampleID, row.CompletedAtRaw);
}
