using HPM.Web.Data;
using HPM.Web.Data.Entities;

namespace HPM.Web.Services;

public sealed record SampleCollectionQueueTest(long ItemID, int ServiceID, int Occurrence, string Name, int SampleNo = 1);

public sealed class SampleCollectionQueueItem
{
    public long MemoID { get; init; }
    public long? TubeID { get; init; }
    public int ServiceID => Tests.FirstOrDefault()?.ServiceID ?? 0;
    public string? PatientID { get; init; }
    public string PatientName { get; init; } = "";
    public string Age { get; init; } = "";
    public string Sex { get; init; } = "";
    public string? Contact { get; init; }
    public DateTime TransDate { get; init; }
    public List<SampleCollectionQueueTest> Tests { get; init; } = [];
    public string TestName => string.Join(", ", Tests.Select(x => x.Name).Distinct());
    public string SpecimenType { get; init; } = "";
    public string Status { get; init; } = "Pending";
    public DateTime? CollectedAt { get; init; }
    public DateTime? ReceivedAt { get; init; }
    public DateTime? CompletedAt { get; init; }
    public decimal DueAmount { get; init; }
    public bool IsIpdBill { get; init; }
    public bool IsPaid => !IsIpdBill && DueAmount <= 0;
    public string TubeCodes { get; init; } = "";
    public string DetailsUrl => $"/diagnostic/specimens?bill={MemoID}" + (TubeID is { } id ? $"&tube={id}" : "");
    public string LabelUrl => DetailsUrl + "&view=label";

    public bool Matches(string status, string search, DateTime? from, DateTime? to)
    {
        if (!(status == "Completed" ? Status == "Completed" || CompletedAt != null
            : SampleCollectionHistoryQuery.MatchesStatus(status, Status, CollectedAt))) return false;
        var date = (CollectedAt ?? TransDate).Date;
        if (from.HasValue && date < from.Value.Date || to.HasValue && date > to.Value.Date) return false;
        var term = search.Trim();
        return term.Length == 0 || MemoID.ToString().Contains(term, StringComparison.OrdinalIgnoreCase)
            || $"D{MemoID}".Equals(term, StringComparison.OrdinalIgnoreCase)
            || (PatientID?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false)
            || (Contact?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false)
            || PatientName.Contains(term, StringComparison.OrdinalIgnoreCase)
            || TestName.Contains(term, StringComparison.OrdinalIgnoreCase)
            || TubeCodes.Contains(term, StringComparison.OrdinalIgnoreCase)
            || Tests.Any(x => $"SMP-{MemoID}-{x.ServiceID}".Equals(term, StringComparison.OrdinalIgnoreCase));
    }
}

public static class SampleCollectionQueue
{
    // Physical tubes own collection status. Legacy per-test tracking is used only for orders without tubes.
    public static List<SampleCollectionQueueItem> Build(IEnumerable<CashMemoDInvestigation> bills,
        IReadOnlyDictionary<int, Service> pathologyServices, IEnumerable<LabSpecimen> specimens,
        IEnumerable<LabSampleCollection> legacyTracking, IReadOnlyDictionary<int, IReadOnlyList<LabTestSample>>? samples = null,
        Func<int, string?>? materialSpecimen = null)
    {
        // A sample still without a tube: the specimen of its tube (Gray → Plasma), else the test's own sample type.
        string? ExpectedType(SampleCollectionQueueTest test)
        {
            var list = samples?.GetValueOrDefault(test.ServiceID);
            var sample = list is { Count: > 0 } && test.SampleNo >= 1 && test.SampleNo <= list.Count ? list[test.SampleNo - 1] : null;
            var type = sample?.MaterialID is int material ? materialSpecimen?.Invoke(material) : null;
            if (string.IsNullOrWhiteSpace(type)) type = pathologyServices.GetValueOrDefault(test.ServiceID)?.SpecimenType;
            return string.IsNullOrWhiteSpace(type) ? null : type.Trim();
        }
        string? CommonType(List<SampleCollectionQueueTest> tests)
        {
            var types = tests.Select(ExpectedType).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            return types is [{ } only] ? only : null;
        }
        var tubesByBill = specimens.ToLookup(x => x.MemoID);
        var tracking = legacyTracking.ToDictionary(x => (x.MemoID, x.ServiceID));
        var rows = new List<SampleCollectionQueueItem>();
        foreach (var bill in bills)
        {
            var tubes = tubesByBill[bill.ID].OrderByDescending(x => x.ID).ToList();
            // A test that takes no sample (Mantoux) never waits for a tube.
            var orders = bill.Items.Where(x => pathologyServices.TryGetValue(x.TestID, out var s) && !DiagnosticTestRouting.TakesNoSample(s)).ToList();
            var grossTotal = bill.Items.Count > 0 ? bill.Items.Sum(x => x.Rate * x.Quantity) : bill.Total;
            var netPayable = Math.Max(0, grossTotal - bill.Discount);
            var dueAmount = Math.Max(0, netPayable - bill.Paid);
            SampleCollectionQueueTest Test(long item, int service, int occurrence, int sampleNo) =>
                new(item, service, occurrence, LabTestSampleText.With(pathologyServices[service].Name ?? $"Test #{service}",
                    samples?.GetValueOrDefault(service), sampleNo), sampleNo);
            SampleCollectionQueueItem Row(List<SampleCollectionQueueTest> tests, LabSpecimen? tube, LabSampleCollection? old = null)
            {
                // A previous collection's completion must not make a new/rejected tube look completed.
                var completion = tube?.Status == "Received" && tube.ReceivedAt != null
                    && tests.All(x => tracking.TryGetValue((bill.ID, x.ServiceID), out var t)
                        && t.Status == "Completed" && t.CompletedAt >= tube.ReceivedAt)
                    ? tests.Select(x => tracking[(bill.ID, x.ServiceID)].CompletedAt).Max() : (DateTime?)null;
                return new()
                {
                    MemoID = bill.ID, TubeID = tube?.ID, TubeCodes = tube?.Barcode ?? "", PatientID = bill.PatientID, PatientName = bill.PatientName,
                    Age = bill.Age ?? "—", Sex = bill.Sex ?? "—", Contact = bill.Contact, TransDate = bill.TransDate,
                    Tests = tests, SpecimenType = tube?.SpecimenType ?? old?.SpecimenType ?? CommonType(tests) ?? "Not assigned",
                    Status = tube?.Status ?? old?.Status ?? "Pending", CollectedAt = tube?.CollectedAt ?? old?.CollectedAt,
                    ReceivedAt = tube?.ReceivedAt ?? old?.ReceivedAt, CompletedAt = tube == null ? old?.CompletedAt : completion,
                    DueAmount = dueAmount, IsIpdBill = bill.PatientType == "2"
                };
            }
            foreach (var tube in tubes)
            {
                var tests = tube.Tests.Where(x => pathologyServices.ContainsKey(x.ServiceID))
                    .Select(x => Test(x.MemoItemID, x.ServiceID, x.Occurrence, x.SampleNo)).ToList();
                if (tests.Count > 0) rows.Add(Row(tests, tube));
            }
            foreach (var order in orders)
            {
                // A test taken in several samples (OGTT) waits for each sample's tube.
                var sampleCount = LabTestSampleText.Count(samples?.GetValueOrDefault(order.TestID));
                var missing = Enumerable.Range(1, Math.Max(0, (int)order.Quantity))
                    .SelectMany(n => Enumerable.Range(1, sampleCount).Select(s => (n, s)))
                    .Where(k => !tubes.Any(t => t.Tests.Any(x => x.MemoItemID == order.ID && x.Occurrence == k.n && x.SampleNo == k.s)))
                    .Select(k => Test(order.ID, order.TestID, k.n, k.s)).ToList();
                if (missing.Count == 0) continue;
                // Tracking has no occurrence identity; do not apply it to unallocated repeats once a tube exists.
                var old = tubes.Any(t => t.Tests.Any(x => x.ServiceID == order.TestID))
                    ? null : tracking.GetValueOrDefault((bill.ID, order.TestID));
                rows.Add(Row(missing, null, old));
            }
        }
        return rows;
    }
}
