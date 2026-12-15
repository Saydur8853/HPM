using HPM.Web.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace HPM.Web.Data;

/// <summary>
/// Pathology department of a test, as the results page groups it: the report setting's department,
/// else the test's category name, else "Unassigned". Also stores a lab user's allowed departments.
/// </summary>
public static class LabDepartments
{
    public const string Unassigned = "Unassigned";

    public static string Of(Service? service, IReadOnlyDictionary<int, ServiceCategory> categories, IReadOnlyDictionary<int, string> reportDepartments)
    {
        if (service is null) return Unassigned;
        if (reportDepartments.TryGetValue(service.ID, out var department) && !string.IsNullOrWhiteSpace(department)) return department.Trim();
        return service.CategoryID is int categoryId && categories.TryGetValue(categoryId, out var category) && !string.IsNullOrWhiteSpace(category.Name)
            ? category.Name.Trim()
            : Unassigned;
    }

    /// <summary>Every department that has at least one pathology test, sorted.</summary>
    public static async Task<List<string>> ListPathologyAsync(HpmDbContext db, CancellationToken ct = default)
    {
        var services = await db.Services.AsNoTracking().ToListAsync(ct);
        var categories = await db.ServiceCategories.AsNoTracking().ToDictionaryAsync(x => x.ID, ct);
        var reportDepartments = await db.LabReportSettings.AsNoTracking().Where(x => x.Department != "")
            .ToDictionaryAsync(x => x.ServiceID, x => x.Department, ct);
        return services
            .Where(s => DiagnosticTestRouting.IsPathology(s, s.CategoryID is int c ? categories.GetValueOrDefault(c) : null))
            .Select(s => Of(s, categories, reportDepartments))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Stored as "Hematology|Biochemistry"; empty or null means every department.</summary>
    public static HashSet<string>? Parse(string? stored)
    {
        var set = (stored ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return set.Count == 0 ? null : set;
    }

    public static string? Format(IEnumerable<string>? departments)
    {
        var list = (departments ?? []).Select(x => x.Trim()).Where(x => x.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
        if (list.Count == 0) return null;
        var text = string.Join('|', list);
        return text.Length <= 500 ? text : throw new InvalidOperationException("Too many departments selected.");
    }
}
