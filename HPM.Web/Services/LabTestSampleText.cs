using HPM.Web.Data.Entities;

namespace HPM.Web.Services;

/// <summary>
/// Names the samples of a test taken more than once (OGTT: Fasting, 1 hr, 2 hrs). A test without samples has one
/// sample, number 1, and keeps its plain name.
/// </summary>
public static class LabTestSampleText
{
    /// <summary>How many tubes one unit of the test needs.</summary>
    public static int Count(IReadOnlyList<LabTestSample>? samples) => samples is { Count: > 0 } ? samples.Count : 1;

    /// <summary>The sample's label ("Fasting"), or null for a test without samples.</summary>
    public static string? Label(IReadOnlyList<LabTestSample>? samples, int sampleNo) =>
        samples is { Count: > 0 } && sampleNo >= 1 && sampleNo <= samples.Count ? samples[sampleNo - 1].Label : null;

    /// <summary>"OGTT (3 sample) · Fasting"; the plain name for a test without samples.</summary>
    public static string With(string name, IReadOnlyList<LabTestSample>? samples, int sampleNo) =>
        Label(samples, sampleNo) is { Length: > 0 } label ? $"{name} · {label}" : name;

    /// <summary>The samples of each test, in order.</summary>
    public static Dictionary<int, IReadOnlyList<LabTestSample>> ByService(IEnumerable<LabTestSample> rows) =>
        rows.OrderBy(x => x.ServiceID).ThenBy(x => x.SortOrder).ThenBy(x => x.ID)
            .GroupBy(x => x.ServiceID).ToDictionary(g => g.Key, g => (IReadOnlyList<LabTestSample>)g.ToList());
}
