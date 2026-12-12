using HPM.Web.Data.Entities;

namespace HPM.Web.Data;

public static class DiagnosticRoomRouting
{
    public static readonly IReadOnlyList<(string Prefix, string Label)> Defaults =
        [("PAT", "Pathology"), ("IMG", "Imaging"), ("SPL", "Special Investigations")];

    public const string AssignmentCheck =
        "([ServiceId] IS NOT NULL AND [CodePrefix] IS NULL) OR " +
        "([ServiceId] IS NULL AND [CodePrefix] IS NOT NULL AND [CodePrefix] IN (N'PAT', N'IMG', N'SPL'))";

    public static IReadOnlyList<DiagnosticRoom> Resolve(
        IEnumerable<Service> tests,
        IReadOnlyDictionary<int, ServiceCategory> categories,
        IEnumerable<DiagnosticRoomAssignment> assignments)
    {
        var byTest = assignments.Where(x => x.ServiceId.HasValue).ToDictionary(x => x.ServiceId!.Value, x => x.Room);
        var byPrefix = assignments.Where(x => x.CodePrefix != null).ToDictionary(x => x.CodePrefix!, x => x.Room, StringComparer.OrdinalIgnoreCase);

        return tests.DistinctBy(test => test.ID)
            .Select(test =>
            {
                var prefix = DiagnosticTestRouting.CodePrefix(test, categories.GetValueOrDefault(test.CategoryID ?? 0));
                return prefix == "MAT" ? null : byTest.GetValueOrDefault(test.ID) ?? byPrefix.GetValueOrDefault(prefix);
            })
            .OfType<DiagnosticRoom>()
            .DistinctBy(room => room.Id)
            .ToArray();
    }
}
