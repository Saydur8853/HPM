using System.Data;
using System.Globalization;
using HPM.Web.Data;
using HPM.Web.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace HPM.Web.Services;

public static class LabReportRules
{
    public static readonly string[] Departments = ["Hematology", "Biochemistry", "Immunoassay", "Clinical Pathology", "Microbiology", "Serology", "Histopathology"];
    public const string ClinicalCommentName = "Clinical Comment";

    public static bool IsClinicalComment(string name, string? unit, string? range) =>
        string.IsNullOrWhiteSpace(unit) && string.IsNullOrWhiteSpace(range)
        && (string.Equals(name.Trim(), ClinicalCommentName, StringComparison.OrdinalIgnoreCase)
            || string.Equals(name.Trim(), "Comment", StringComparison.OrdinalIgnoreCase)
            || string.Equals(name.Trim(), "Comments", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// "H" above / "L" below the reference value, "N" inside it, null when it cannot be told safely
    /// (text result, no range, or several unlabelled limits such as age bands). For "Male: .. Female: .."
    /// ranges the part for the patient's sex is used.
    /// </summary>
    public static string? HighLowMark(string? value, string? range, string? sex)
    {
        if (string.IsNullOrWhiteSpace(value) || string.IsNullOrWhiteSpace(range)) return null;
        var v = value.Trim().TrimStart('<', '>', '=', ' ');
        if (!double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)) return null;

        var text = range.Replace('–', '-').Replace('—', '-').Replace('≤', '<').Replace('≥', '>');
        var male = System.Text.RegularExpressions.Regex.Match(text, @"(?i)\b(?:male|men)\b\s*:?\s*(?<r>.*?)(?=\b(?:female|women)\b|$)", System.Text.RegularExpressions.RegexOptions.Singleline);
        var female = System.Text.RegularExpressions.Regex.Match(text, @"(?i)\b(?:female|women)\b\s*:?\s*(?<r>.*?)(?=\b(?:male|men)\b|$)", System.Text.RegularExpressions.RegexOptions.Singleline);
        if (male.Success && female.Success)
        {
            var isFemale = (sex ?? "").Trim().StartsWith("F", StringComparison.OrdinalIgnoreCase);
            var isMale = (sex ?? "").Trim().StartsWith("M", StringComparison.OrdinalIgnoreCase);
            if (!isFemale && !isMale) return null;
            text = (isFemale ? female : male).Groups["r"].Value;
        }

        var limits = System.Text.RegularExpressions.Regex.Matches(text,
            @"(?<lo>\d+(?:\.\d+)?)\s*(?:-|to)\s*(?<hi>\d+(?:\.\d+)?)|(?<op><=?|>=?|up\s*to)\s*(?<x>\d+(?:\.\d+)?)",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (limits.Count != 1) return null;
        var m = limits[0];
        static double D(string x) => double.Parse(x, CultureInfo.InvariantCulture);
        if (m.Groups["lo"].Success)
        {
            var lo = D(m.Groups["lo"].Value); var hi = D(m.Groups["hi"].Value);
            if (lo > hi) return null;
            return number < lo ? "L" : number > hi ? "H" : "N";
        }
        var limit = D(m.Groups["x"].Value);
        var op = m.Groups["op"].Value.ToLowerInvariant();
        if (op.StartsWith('<') || op.StartsWith("up")) return number > limit || (op == "<" && number == limit) ? "H" : "N";
        return number < limit || (op == ">" && number == limit) ? "L" : "N";
    }

    public static DateTime? SampleTime(IEnumerable<LabSpecimen> specimens, IEnumerable<LabSampleCollection> samples, bool received) =>
        specimens.Min(x => received ? x.ReceivedAt : x.CollectedAt)
        ?? samples.Min(x => received ? x.ReceivedAt : x.CollectedAt);

    public static DateTime? DeliveryTime(IEnumerable<LabTestResult> results, IEnumerable<LabSampleCollection> samples) =>
        results.Max(x => x.ReportedAt) ?? samples.Max(x => x.CompletedAt);

    /// <param name="checkUnits">False for printing an already verified report: its saved unit is what was verified,
    /// so a later change of the parameter setup must not block reprinting it.</param>
    public static string? CheckComplete(IEnumerable<LabTestParameter> parameters, IEnumerable<LabTestResult> results, bool checkUnits = true)
    {
        var rows = results.Where(x => !string.Equals(x.Flag, "Header", StringComparison.OrdinalIgnoreCase)).ToList();
        var expected = parameters.Where(x => !x.IsHeading).ToList();
        if (expected.Count == 0) return "No report parameters are set up for this test. Add them in Test setup / Edit report layout.";
        foreach (var parameter in expected)
        {
            var matches = rows.Where(x => x.ParameterID == parameter.ID || (x.ParameterID == null && x.ParameterName.Trim() == parameter.ParameterName.Trim())).ToList();
            if (parameter.IsOptional && (matches.Count == 0 || matches.All(x => string.IsNullOrWhiteSpace(x.ResultValue)))) continue;
            if (matches.Count != 1 || string.IsNullOrWhiteSpace(matches[0].ResultValue)) return "Missing or conflicting required parameter: " + parameter.ParameterName;
            if (checkUnits && matches[0].MachineSourceResultId == null && (matches[0].Unit?.Trim() ?? "") != (parameter.Unit?.Trim() ?? "")) return "Review parameter unit: " + parameter.ParameterName;
        }
        var optionalIds = parameters.Where(x => x.IsOptional).Select(x => x.ID).ToHashSet();
        if (rows.Any(x => string.IsNullOrWhiteSpace(x.ResultValue) && !(x.ParameterID is { } id && optionalIds.Contains(id)))) return "A report parameter has no result.";
        return null;
    }

    public sealed record DifferentialCountItem(string Name, string RawValue, decimal? NumericValue, LabTestResult Row);
    public sealed record DifferentialCountCheck(
        bool Applies,
        decimal Total,
        IReadOnlyList<DifferentialCountItem> Items,
        LabTestResult? NeutrophilRow,
        decimal? SuggestedNeutrophil,
        LabTestResult? LymphocyteRow,
        decimal? SuggestedLymphocyte,
        decimal? SplitNeutrophil,
        decimal? SplitLymphocyte)
    {
        public bool IsHundred => Math.Abs(Total - 100m) <= 0.001m;
        public decimal Delta => 100m - Total;
    }

    private static readonly HashSet<string> StandardDifferentialNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Neutrophil", "Neutrophils", "Polymorphs",
        "Lymphocyte", "Lymphocytes",
        "Monocyte", "Monocytes",
        "Eosinophil", "Eosinophils",
        "Basophil", "Basophils"
    };

    private static bool IsNeutrophilName(string name) =>
        name.Equals("Neutrophil", StringComparison.OrdinalIgnoreCase)
        || name.Equals("Neutrophils", StringComparison.OrdinalIgnoreCase)
        || name.Equals("Polymorphs", StringComparison.OrdinalIgnoreCase);

    private static bool IsLymphocyteName(string name) =>
        name.Equals("Lymphocyte", StringComparison.OrdinalIgnoreCase)
        || name.Equals("Lymphocytes", StringComparison.OrdinalIgnoreCase);

    public static DifferentialCountCheck EvaluateDifferentialCount(string? testName, IEnumerable<LabTestResult> results)
    {
        if (string.IsNullOrWhiteSpace(testName)
            || (!testName.Contains("CBC", StringComparison.OrdinalIgnoreCase)
                && !testName.Contains("Complete Blood Count", StringComparison.OrdinalIgnoreCase)))
        {
            return new DifferentialCountCheck(false, 0m, [], null, null, null, null, null, null);
        }

        var inDiffSection = false;
        var items = new List<DifferentialCountItem>();
        var total = 0m;
        var hasNumeric = false;

        foreach (var row in results)
        {
            var name = row.ParameterName?.Trim() ?? "";
            if (name.Length == 0) continue;

            if (string.Equals(row.Flag, "Header", StringComparison.OrdinalIgnoreCase))
            {
                inDiffSection = name.Contains("Differential", StringComparison.OrdinalIgnoreCase);
                continue;
            }

            if (name.Contains("Absolute", StringComparison.OrdinalIgnoreCase)
                || name.Contains("IMG", StringComparison.OrdinalIgnoreCase)
                || name.Contains("NRBC", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var unit = row.Unit?.Trim() ?? "";
            var isPercent = unit == "%" || unit.Length == 0;
            var isMatch = (inDiffSection && unit == "%") || (StandardDifferentialNames.Contains(name) && isPercent);
            if (!isMatch) continue;

            var raw = row.ResultValue?.Trim() ?? "";
            decimal? numeric = decimal.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;
            if (numeric.HasValue)
            {
                total += numeric.Value;
                hasNumeric = true;
            }
            items.Add(new DifferentialCountItem(name, raw, numeric, row));
        }

        if (items.Count < 2 || !hasNumeric)
            return new DifferentialCountCheck(false, 0m, [], null, null, null, null, null, null);

        var neutItem = items.FirstOrDefault(x => IsNeutrophilName(x.Name));
        var lymphItem = items.FirstOrDefault(x => IsLymphocyteName(x.Name));
        var delta = 100m - total;

        decimal? suggestedNeut = null;
        decimal? suggestedLymph = null;
        decimal? splitNeut = null;
        decimal? splitLymph = null;

        if (Math.Abs(delta) > 0.001m)
        {
            if (neutItem?.NumericValue is { } nv && nv + delta >= 0m)
                suggestedNeut = nv + delta;
            if (lymphItem?.NumericValue is { } lv && lv + delta >= 0m)
                suggestedLymph = lv + delta;

            if (neutItem?.NumericValue is { } nVal && lymphItem?.NumericValue is { } lVal && nVal + lVal + delta >= 0m)
            {
                var hasDecimals = items.Any(x => x.NumericValue.HasValue && x.NumericValue.Value != decimal.Truncate(x.NumericValue.Value))
                    || delta != decimal.Truncate(delta);
                var decimals = hasDecimals ? 1 : 0;
                var nAdj = Math.Round(delta / 2m, decimals, MidpointRounding.AwayFromZero);
                var lAdj = delta - nAdj;
                if (nVal + nAdj < 0m) { nAdj = -nVal; lAdj = delta - nAdj; }
                else if (lVal + lAdj < 0m) { lAdj = -lVal; nAdj = delta - lAdj; }
                if (nVal + nAdj >= 0m && lVal + lAdj >= 0m && (nAdj != 0m || lAdj != 0m))
                {
                    splitNeut = nVal + nAdj;
                    splitLymph = lVal + lAdj;
                }
            }
        }

        return new DifferentialCountCheck(true, total, items, neutItem?.Row, suggestedNeut, lymphItem?.Row, suggestedLymph, splitNeut, splitLymph);
    }
}

public sealed class LabReportReleaseService(IDbContextFactory<HpmDbContext> factory)
{
    // The UI authorizes the caller; this service also validates the selected verifier against current records.
    public Task<bool> VerifyAsync(long memo, int[] serviceIds, int doctor, int user, bool administrator, CancellationToken ct = default) =>
        ResilientTransaction.ExecuteAsync(factory, async db =>
        {
            if (serviceIds.Length == 0) throw new InvalidOperationException("Select report tests.");
            if (doctor > 0)
            {
                if (!await db.Doctors.AnyAsync(x => x.ID == doctor, ct)) throw new InvalidOperationException("Select a valid verifying doctor.");
                if (!administrator && !await db.Users.AnyAsync(x => x.Id == user && x.DoctorProfileID == doctor, ct))
                    throw new InvalidOperationException("Only your linked doctor profile can verify this report.");
            }
            else if (!administrator || !await db.LabConsultants.AnyAsync(x => x.ID == -doctor && x.Is_Active, ct))
                throw new InvalidOperationException("Select an authorized verifying doctor or active lab consultant.");
            await ValidateAsync(db, memo, serviceIds, requireVerified: false, ct);
            var now = DateTime.Now;
            var rows = await db.LabTestResults.Where(x => x.MemoID == memo && serviceIds.Contains(x.ServiceID)).ToListAsync(ct);
            if (!administrator && rows.Any(x => x.IsVerified && x.ReportedBy != doctor))
                throw new InvalidOperationException("A report verified by another doctor requires an administrator's amendment.");
            foreach (var row in rows.Where(x => !x.IsVerified)) { row.IsVerified = true; row.ReportedAt = now; row.ReportedBy = doctor; }
            foreach (var sample in await db.LabSampleCollections.Where(x => x.MemoID == memo && serviceIds.Contains(x.ServiceID)).ToListAsync(ct))
            { sample.Status = "Completed"; sample.CompletedAt = now; sample.CompletedBy = doctor; }
            await db.SaveChangesAsync(ct); return true;
        }, IsolationLevel.Serializable, ct);

    public static async Task ValidateAsync(HpmDbContext db, long memo, int[] serviceIds, bool requireVerified, CancellationToken ct = default)
    {
        await LabTrainingGuard.EnsureClinicalReleaseAllowedAsync(db, memo, ct);
        var items = await db.EmergencyMemoItems.Where(x => x.MemoID == memo && serviceIds.Contains(x.TestID)).ToListAsync(ct);
        if (items.Select(x => x.TestID).Distinct().Count() != serviceIds.Distinct().Count()) throw new InvalidOperationException("Report includes an unordered test.");
        if (await db.DiagnosticCashMemoReturnItems.AnyAsync(x => x.CashMemoItem!.MemoID == memo && serviceIds.Contains(x.ServiceID) && x.Return!.Status == "Posted", ct))
            throw new InvalidOperationException("A selected test has a posted return.");
        var rows = await db.LabTestResults.Where(x => x.MemoID == memo && serviceIds.Contains(x.ServiceID)).ToListAsync(ct);
        if (rows.Any(x => x.MemoItemID != null && !items.Any(i => i.ID == x.MemoItemID && i.TestID == x.ServiceID && x.Occurrence >= 1 && x.Occurrence <= i.Quantity)))
            throw new InvalidOperationException("A result's ordered test occurrence was changed or removed. Reconcile the result.");
        foreach (var service in serviceIds.Distinct())
        {
            var testName = (await db.Services.Where(x => x.ID == service).Select(x => x.Name).FirstOrDefaultAsync(ct))?.Trim() is { Length: > 0 } n ? n : $"Test {service}";
            var parameters = await db.LabTestParameters.Where(x => x.ServiceID == service).ToListAsync(ct);
            var ordered = items.Where(x => x.TestID == service).ToList();
            var repeated = ordered.Sum(x => x.Quantity) > 1;
            foreach (var item in ordered)
            for (var occurrence = 1; occurrence <= item.Quantity; occurrence++)
            {
                var result = rows.Where(x => x.ServiceID == service && ((x.MemoItemID == item.ID && x.Occurrence == occurrence)
                    || (!repeated && x.MemoItemID == null))).ToList();
                var missing = LabReportRules.CheckComplete(parameters, result, checkUnits: !requireVerified);
                if (missing != null) throw new InvalidOperationException(repeated ? $"{testName} (sample {occurrence}): {missing}" : $"{testName}: {missing}");
                if (requireVerified && result.Any(x => !x.IsVerified)) throw new InvalidOperationException("Final report requires verification of every result.");
                foreach (var id in result.Where(x => x.SpecimenID != null).Select(x => x.SpecimenID!.Value).Distinct())
                {
                    var tube = await db.LabSpecimens.SingleOrDefaultAsync(x => x.ID == id, ct);
                    if (tube == null || tube.Status != "Received" || !await LabSpecimenService.AncestorsUsableAsync(db, tube, ct)
                        || !await db.EmergencyMemos.AnyAsync(x => x.ID == memo && x.PatientID == tube.PatientID, ct))
                        throw new InvalidOperationException("A result specimen is rejected, replaced, unreceived or has a patient mismatch.");
                }
            }
        }
    }
}
