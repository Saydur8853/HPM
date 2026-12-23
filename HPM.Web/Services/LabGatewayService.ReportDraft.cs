using System.Data;
using HPM.Web.Data;
using HPM.Web.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace HPM.Web.Services;

public sealed partial class LabGatewayService
{
    public sealed record MachineRunOption(long Id, string Device, string Barcode, string AnalyzerTime, DateTime ReceivedAt);
    public sealed record ExtraMachineParameterOption(
        long IncomingId,
        string Device,
        string TestCode,
        string Name,
        string Value,
        string Unit,
        string Group,
        string? ReferenceRange);
    public sealed record MachineDraftOutcome(
        IReadOnlyList<MachineRunOption> Runs,
        string? Notice = null,
        IReadOnlyList<ExtraMachineParameterOption>? ExtraParameters = null);

    /// <summary>A tube whose analyzer results have arrived: the machine(s), how many results and when the last came.</summary>
    public sealed record MachineTubeArrival(long MemoID, string Barcode, string Devices, int Results, DateTime LastReceivedAtUtc);

    /// <summary>The tubes of these bills that the analyzer has sent results for (same rules as BillsWithMachineResultsAsync).</summary>
    public async Task<List<MachineTubeArrival>> TubesWithMachineResultsAsync(long[] billIds, CancellationToken ct = default)
    {
        if (billIds.Length == 0) return [];
        await using var db = await factory.CreateDbContextAsync(ct);
        var results = db.LabGatewayIncomingResults.Where(x => x.Status != "Rejected" && (x.SourceStatus == "F" || x.SourceStatus == ""));
        var rows = await (from tube in db.LabSpecimens
                          join row in results on tube.Barcode equals row.SampleID
                          where EF.Constant(billIds).Contains(tube.MemoID)
                          select new { tube.MemoID, tube.Barcode, row.DeviceID, row.ReceivedAt }).ToListAsync(ct);
        return rows.GroupBy(x => (x.MemoID, x.Barcode))
            .Select(g => new MachineTubeArrival(g.Key.MemoID, g.Key.Barcode, string.Join(", ", g.Select(x => x.DeviceID).Distinct()), g.Count(), g.Max(x => x.ReceivedAt)))
            .ToList();
    }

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

    /// <summary>
    /// Fills the report draft from the analyzer as soon as the report is opened: the run already used for this report,
    /// otherwise the latest run. A run without the analyzer's final status (BC-760 often sends none) is used too: the
    /// values stay an unverified draft until a person checks and publishes the report.
    /// </summary>
    public Task<MachineDraftOutcome> FillReportDraftAsync(long memo, int service, int reviewer, long? selectedRun = null,
        CancellationToken ct = default) =>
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
            var RunKey = MachineRunKeys(rows);

            var orderedQuantity = await db.EmergencyMemoItems.Where(x => x.MemoID == memo && x.TestID == service).SumAsync(x => x.Quantity, ct);
            if (orderedQuantity != 1)
                return new MachineDraftOutcome([], "Machine results are on hold for this test. Check its individual tube and order occurrences.");

            var mappings = await db.LabGatewayMappings.Where(x => x.ServiceID == service)
                .Select(x => new { x.GatewayID, x.DeviceID, x.TestCode }).ToListAsync(ct);
            var mapped = mappings.Select(x => (x.GatewayID, x.DeviceID.ToUpperInvariant(), x.TestCode.ToUpperInvariant())).ToHashSet();
            var finalOrUnspecified = pending.Where(x => x.SourceStatus is "F" or "").ToList();
            var eligible = finalOrUnspecified.Where(x => mapped.Contains((x.GatewayID, x.DeviceID.ToUpperInvariant(), x.TestCode.ToUpperInvariant()))).ToList();
            var usedRuns = rows.Where(x => x.Status == "Imported" && x.MemoID == memo && x.ServiceID == service).Select(RunKey).Distinct().ToList();
            var existingResultNames = (await db.LabTestResults.AsNoTracking()
                .Where(x => x.MemoID == memo && x.ServiceID == service)
                .Select(x => x.ParameterName)
                .ToListAsync(ct))
                .Select(x => x.Trim())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            List<ExtraMachineParameterOption> BuildExtraOptions(
                IEnumerable<LabGatewayIncomingResult> sourceRows,
                (Guid GatewayID, string DeviceID, string SampleID, string CompletedAtRaw)? preferRun)
            {
                var unmappedCandidates = sourceRows
                    .Where(x => !mapped.Contains((x.GatewayID, x.DeviceID.ToUpperInvariant(), x.TestCode.ToUpperInvariant()))
                        && !IsAnalyzerAuditCode(x.DeviceID, x.TestCode)
                        && !string.IsNullOrWhiteSpace(x.Value))
                    .ToList();
                if (preferRun.HasValue)
                {
                    var fromRun = unmappedCandidates.Where(x => RunKey(x) == preferRun.Value).ToList();
                    if (fromRun.Count > 0) unmappedCandidates = fromRun;
                }
                else if (unmappedCandidates.Count > 0)
                {
                    var latestRun = unmappedCandidates.GroupBy(RunKey).OrderByDescending(g => g.Max(r => r.ReceivedAt)).First().Key;
                    unmappedCandidates = unmappedCandidates.Where(x => RunKey(x) == latestRun).ToList();
                }

                var extras = new List<ExtraMachineParameterOption>();
                var seenNames = new HashSet<string>(existingResultNames, StringComparer.OrdinalIgnoreCase);
                foreach (var r in unmappedCandidates.OrderBy(x => x.ID))
                {
                    var known = FindKnownExtraParameter(r.DeviceID, r.TestCode);
                    if (known == null || !seenNames.Add(known.Name)) continue;
                    var unit = !string.IsNullOrWhiteSpace(r.Unit) ? r.Unit.Trim() : known.Unit;
                    var refRange = FormatAnalyzerRange(r.ReferenceRange, known.DefaultReferenceRange);
                    extras.Add(new ExtraMachineParameterOption(
                        r.ID, r.DeviceID, r.TestCode, known.Name, r.Value.Trim(), unit, known.Group,
                        string.IsNullOrWhiteSpace(refRange) ? null : refRange));
                }
                return extras;
            }

            if (eligible.Count == 0)
            {
                if (finalOrUnspecified.Count == 0) return new MachineDraftOutcome([], "Waiting for final machine results.");
                var preferredRun = usedRuns.Count == 1 ? usedRuns[0] : ((Guid, string, string, string)?)null;
                var extraOptions = BuildExtraOptions(finalOrUnspecified, preferredRun);
                var unknownCodes = finalOrUnspecified
                    .Where(x => !IsAnalyzerAuditCode(x.DeviceID, x.TestCode) && FindKnownExtraParameter(x.DeviceID, x.TestCode) == null)
                    .Select(x => $"{x.DeviceID} / {x.TestCode} ({x.Unit})")
                    .Distinct()
                    .Take(8)
                    .ToList();

                // Once a test has mappings, the leftover codes are extra analyzer values that are not on the report.
                var notice = unknownCodes.Count > 0 && mappings.Count == 0
                    ? "Configure test mapping for the incoming machine codes: " + string.Join(", ", unknownCodes)
                    : null;
                return new MachineDraftOutcome([], notice, extraOptions);
            }

            var runs = eligible.GroupBy(RunKey).OrderByDescending(x => x.Max(r => r.ReceivedAt)).ToList();
            if (usedRuns.Count > 0)
            {
                runs = runs.Where(x => usedRuns.Count == 1 && x.Key == usedRuns[0]).ToList();
                if (runs.Count == 0) return new MachineDraftOutcome([], "A machine run is already saved for this report. Later runs are held for review.");
            }
            var options = runs.Select(run => new MachineRunOption(run.Min(x => x.ID), run.Key.DeviceID, run.Key.SampleID,
                run.Key.CompletedAtRaw, run.Max(x => x.ReceivedAt))).ToList();
            // Runs are newest first.
            var option = selectedRun.HasValue ? options.SingleOrDefault(x => x.Id == selectedRun) : options.FirstOrDefault();
            if (option == null) return new MachineDraftOutcome(options);

            var chosenRun = runs.Single(run => run.Min(x => x.ID) == option.Id);
            var matches = new List<(LabGatewayIncomingResult Row, MachineMatch Match)>();
            var issues = new HashSet<string>(StringComparer.Ordinal);
            foreach (var row in chosenRun)
            {
                var (match, error) = await ResolveImportAsync(db, row, ct, confirmMissingStatus: true);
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
                existingResultNames.Add(match.Parameter.ParameterName.Trim());
                foreach (var (duplicate, _) in candidates.Skip(1))
                {
                    duplicate.Status = "Duplicate";
                    duplicate.Detail = "Same value in the selected machine run.";
                    duplicate.ReviewedAt = now;
                    duplicate.ReviewedBy = reviewer;
                }
            }
            await db.SaveChangesAsync(ct);
            var remainingExtras = BuildExtraOptions(finalOrUnspecified, chosenRun.Key);
            return new MachineDraftOutcome([], issues.Count == 0 ? null : string.Join(" ", issues.Take(3)), remainingExtras);
        }, IsolationLevel.Serializable, ct);

    /// <summary>
    /// Adds selected extra analyzer parameters ONLY to this specific report (ParameterID = null),
    /// leaving the master Lab_Test_Parameter layout untouched for other patients.
    /// </summary>
    public Task<int> IncludeExtraMachineParametersAsync(long memo, int service, long[] incomingIds, int reviewer, CancellationToken ct = default) =>
        ResilientTransaction.ExecuteAsync(factory, async db =>
        {
            var ids = incomingIds.Distinct().ToArray();
            if (ids.Length == 0) return 0;

            var existingResults = await db.LabTestResults.Where(x => x.MemoID == memo && x.ServiceID == service).ToListAsync(ct);
            if (existingResults.Count > 0 && existingResults.All(x => x.IsVerified))
                throw new InvalidOperationException("This report is already verified. Unverify it before adding extra machine parameters.");

            var barcodes = await db.LabSpecimenTests.Where(x => x.ServiceID == service && x.Specimen!.MemoID == memo)
                .Select(x => x.Specimen!.Barcode).Distinct().ToArrayAsync(ct);
            var legacy = $"SMP-{memo}-{service}";
            var incomingRows = await db.LabGatewayIncomingResults
                .Where(x => EF.Constant(ids).Contains(x.ID) && (x.Status == "Received" || x.Status == "Needs attention"))
                .ToListAsync(ct);
            var validRows = incomingRows
                .Where(x => x.SampleID == legacy || barcodes.Contains(x.SampleID))
                .OrderBy(x => x.ID)
                .ToList();
            if (validRows.Count == 0) return 0;

            var specimenLink = await db.LabSpecimenTests.Include(x => x.Specimen)
                .Where(x => x.ServiceID == service && x.Specimen!.MemoID == memo)
                .OrderBy(x => x.ID)
                .FirstOrDefaultAsync(ct);
            var tubeRow = existingResults.FirstOrDefault(x => x.SpecimenID != null);
            var specimenId = tubeRow?.SpecimenID ?? specimenLink?.SpecimenID;
            var memoItemId = tubeRow?.MemoItemID ?? specimenLink?.MemoItemID;
            var occurrence = tubeRow?.Occurrence ?? specimenLink?.Occurrence;

            var sample = await db.LabSampleCollections.FirstOrDefaultAsync(x => x.MemoID == memo && x.ServiceID == service, ct);
            var nowUtc = DateTime.UtcNow;
            var added = 0;

            foreach (var row in validRows)
            {
                var known = FindKnownExtraParameter(row.DeviceID, row.TestCode);
                if (known == null) continue;
                if (existingResults.Any(x => string.Equals(x.ParameterName?.Trim(), known.Name, StringComparison.OrdinalIgnoreCase)))
                {
                    row.Status = "Duplicate";
                    row.Detail = $"Already present on this report: {known.Name}.";
                    row.ReviewedAt = nowUtc;
                    row.ReviewedBy = reviewer;
                    continue;
                }

                var unit = !string.IsNullOrWhiteSpace(row.Unit) ? row.Unit.Trim() : known.Unit;
                var refRange = FormatAnalyzerRange(row.ReferenceRange, known.DefaultReferenceRange);
                var machineFlag = row.Flag.Split('^')[0].Trim().ToUpperInvariant() switch
                {
                    "" or "N" or "NORMAL" => "Normal",
                    "H" or "HH" or "HIGH" => "High",
                    "L" or "LL" or "LOW" => "Low",
                    _ => "Abnormal"
                };

                var value = row.Value.Trim();
                var result = new LabTestResult
                {
                    MemoID = memo,
                    ServiceID = service,
                    ParameterID = null,
                    ParameterName = known.Name,
                    ResultValue = value,
                    Unit = string.IsNullOrWhiteSpace(unit) ? null : unit,
                    ReferenceRange = string.IsNullOrWhiteSpace(refRange) ? null : refRange,
                    Flag = machineFlag,
                    SpecimenID = specimenId,
                    MemoItemID = memoItemId,
                    Occurrence = occurrence,
                    MachineValue = value,
                    MachineFlag = machineFlag,
                    MachineSourceResultId = row.ID,
                    Status = "Active"
                };
                db.LabTestResults.Add(result);
                existingResults.Add(result);

                row.Status = "Imported";
                row.MemoID = memo;
                row.ServiceID = service;
                row.SpecimenID = specimenId;
                row.ReviewedAt = nowUtc;
                row.ReviewedBy = reviewer;
                row.Detail = $"Included for this report only: {known.Name}.";
                added++;
            }

            if (sample != null && added > 0 && sample.Status != "Completed")
                sample.Status = "InProcess";

            await db.SaveChangesAsync(ct);
            return added;
        }, IsolationLevel.Serializable, ct);

    /// <summary>
    /// Removes an unverified report-only extra machine parameter (ParameterID == null) and returns its incoming row to Received.
    /// </summary>
    public Task<bool> RemoveExtraMachineParameterAsync(long resultId, int reviewer, CancellationToken ct = default) =>
        ResilientTransaction.ExecuteAsync(factory, async db =>
        {
            var result = await db.LabTestResults.SingleOrDefaultAsync(x => x.ID == resultId, ct);
            if (result == null || result.ParameterID != null || result.MachineSourceResultId == null) return false;
            if (result.IsVerified)
                throw new InvalidOperationException("Cannot remove a verified parameter.");

            var incoming = await db.LabGatewayIncomingResults.SingleOrDefaultAsync(x => x.ID == result.MachineSourceResultId.Value, ct);
            if (incoming != null)
            {
                incoming.Status = "Received";
                incoming.MemoID = null;
                incoming.ServiceID = null;
                incoming.ReviewedAt = DateTime.UtcNow;
                incoming.ReviewedBy = reviewer;
                incoming.Detail = "Removed from report draft; available to include again.";
            }
            db.LabTestResults.Remove(result);
            await db.SaveChangesAsync(ct);
            return true;
        }, IsolationLevel.Serializable, ct);

    /// <summary>The longest gap between two results of one tube on one analyzer that still counts as the same run.</summary>
    public static readonly TimeSpan MachineRunGap = TimeSpan.FromMinutes(60);

    /// <summary>
    /// Groups a tube's analyzer results into runs. A haematology analyzer (BC-760) stamps the whole run with one time,
    /// but chemistry and immunoassay analyzers (BS-240, MAGLUMI) stamp each test with its own completion time, so a
    /// lipid profile arrives as TC 16:00, TG 16:04, HDL 16:05, LDL 16:05. Results of one tube on one analyzer that finish
    /// within <see cref="MachineRunGap"/> of the previous one belong to the same run; a test code that comes again
    /// (a rerun) or a longer gap starts a new run. The key's last part is the time of the run's first result.
    /// </summary>
    public static Func<LabGatewayIncomingResult, (Guid GatewayID, string DeviceID, string SampleID, string CompletedAtRaw)> MachineRunKeys(
        IEnumerable<LabGatewayIncomingResult> rows)
    {
        var runOf = new Dictionary<LabGatewayIncomingResult, string>(ReferenceEqualityComparer.Instance);
        foreach (var tube in rows.GroupBy(x => (x.GatewayID, Device: x.DeviceID.ToUpperInvariant(), x.SampleID)))
        {
            string? start = null; DateTime last = default; var codes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in tube.Select(x => (Row: x, At: CompletedAt(x))).OrderBy(x => x.At).ThenBy(x => x.Row.ID))
            {
                if (start == null || row.At - last > MachineRunGap || !codes.Add(row.Row.TestCode.Trim()))
                {
                    start = row.Row.CompletedAtRaw;
                    codes = new(StringComparer.OrdinalIgnoreCase) { row.Row.TestCode.Trim() };
                }
                last = row.At;
                runOf[row.Row] = start;
            }
        }
        return row => (row.GatewayID, row.DeviceID, row.SampleID, runOf.TryGetValue(row, out var start) ? start : row.CompletedAtRaw);
    }

    // The analyzer's completion time (yyyyMMddHHmmss), or when HPM received the result if the analyzer sent none.
    private static DateTime CompletedAt(LabGatewayIncomingResult row) =>
        DateTime.TryParseExact(row.CompletedAtRaw.Trim(), ["yyyyMMddHHmmss", "yyyyMMddHHmm"], System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var at) ? at : row.ReceivedAt;
}
