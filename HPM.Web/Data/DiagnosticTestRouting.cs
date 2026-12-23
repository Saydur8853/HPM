using HPM.Web.Data.Entities;

namespace HPM.Web.Data;

public static class DiagnosticTestRouting
{
    public const string Pathology = "Pathology";
    public const string Imaging = "Imaging";
    public const string Procedure = "Procedure";
    public const string Material = "Material";

    private static readonly HashSet<int> PathologyCategoryIds = [8, 41, 56, 66, 91, 101];

    private static readonly string[] ProcedureKeywords =
    [
        "ECG", "Echo", "ETT", "Holter", "EEG", "Endoscopy", "Colonoscopy", "Spirometry", "Special Procedures"
    ];

    public static string Resolve(Service service, ServiceCategory? category = null)
    {
        if (string.Equals(service.DiagnosticType, Material, StringComparison.OrdinalIgnoreCase)) return Material;
        if (string.Equals(service.DiagnosticType, Procedure, StringComparison.OrdinalIgnoreCase)) return Procedure;
        if (string.Equals(service.DiagnosticType, Imaging, StringComparison.OrdinalIgnoreCase)) return Imaging;
        if (string.Equals(service.DiagnosticType, Pathology, StringComparison.OrdinalIgnoreCase)) return Pathology;
        return ResolveCategoryType(category);
    }

    public static string ResolveCategoryType(ServiceCategory? category)
    {
        if (category is null) return Imaging;
        if (string.Equals(category.DiagnosticType, Procedure, StringComparison.OrdinalIgnoreCase)) return Procedure;
        if (string.Equals(category.DiagnosticType, Imaging, StringComparison.OrdinalIgnoreCase)) return Imaging;
        if (string.Equals(category.DiagnosticType, Pathology, StringComparison.OrdinalIgnoreCase)) return Pathology;
        if (IsPathologyCategory(category)) return Pathology;
        if (IsProcedureCategory(category)) return Procedure;
        return Imaging;
    }

    public static bool IsPathology(Service service, ServiceCategory? category = null) => Resolve(service, category) == Pathology;
    public static bool IsImaging(Service service, ServiceCategory? category = null) => Resolve(service, category) == Imaging;
    public static bool IsProcedure(Service service, ServiceCategory? category = null) => Resolve(service, category) == Procedure;
    public static bool RequiresSampleCollection(Service service, ServiceCategory? category = null) => IsPathology(service, category) && !TakesNoSample(service);

    /// <summary>Specimen_Type of a lab test that takes no sample (the Mantoux skin test): no tube, no collection, results are entered directly.</summary>
    public const string NoSample = "No sample";

    public static bool TakesNoSample(Service? service) =>
        string.Equals(service?.SpecimenType?.Trim(), NoSample, StringComparison.OrdinalIgnoreCase);

    public static bool IsDiagnosticCategory(ServiceCategory category) =>
        !string.IsNullOrWhiteSpace(category.DiagnosticType) ||
        category.SubID == 8 || category.ID is 66 or 91;

    public static bool IsPathologyCategory(ServiceCategory? category) => category is not null &&
        (string.Equals(category.DiagnosticType, Pathology, StringComparison.OrdinalIgnoreCase) ||
         (string.IsNullOrWhiteSpace(category.DiagnosticType) &&
          (PathologyCategoryIds.Contains(category.ID) ||
           category.Name.Contains("Pathology", StringComparison.OrdinalIgnoreCase) ||
           category.Name.Contains("Laboratory", StringComparison.OrdinalIgnoreCase))));

    public static bool IsProcedureCategory(ServiceCategory? category) => category is not null &&
        (string.Equals(category.DiagnosticType, Procedure, StringComparison.OrdinalIgnoreCase) ||
         (string.IsNullOrWhiteSpace(category.DiagnosticType) &&
          ProcedureKeywords.Any(k => category.Name.Contains(k, StringComparison.OrdinalIgnoreCase))));

    /// <summary>Discount_Type value that excludes a test from every bill-level discount.</summary>
    public const string DiscountNotApplicable = "NotApplicable";

    /// <summary>No discount on this item: a test set to "Not Applicable", or a material (needle, tube, pot), which is billed at cost.</summary>
    /// <summary>A bill made at or after this time counts from the next day for tests with a delivery time.</summary>
    public static readonly TimeSpan DeliveryCutOff = new(14, 0, 0);

    /// <summary>
    /// When a test's report is due for a bill made at <paramref name="billedAt"/>: the bill's date plus the test's
    /// delivery days, at its delivery time (4 days, 17:00, billed 20 Dec 10:30 → 24 Dec 17:00). A bill made at or after
    /// the 2:00 PM cut-off counts from the next day (time only, billed 16:30 → next day 17:00), so the lab always has
    /// the afternoon to run the test. With days but no time, the same clock time as the bill. A test with neither
    /// falls back to its old hours. Null: the test sets no delivery time.
    /// </summary>
    public static DateTime? PlannedDelivery(Service? service, DateTime billedAt)
    {
        if (service is null) return null;
        var days = service.DeliveryDays is > 0 ? service.DeliveryDays.Value : 0;
        if (service.DeliveryTime is TimeSpan time)
        {
            var from = billedAt.TimeOfDay >= DeliveryCutOff ? billedAt.Date.AddDays(1) : billedAt.Date;
            var due = from.AddDays(days).Add(time);
            return due < billedAt ? due.AddDays(1) : due;
        }
        if (days > 0) return billedAt.AddDays(days);
        return service.DeliveryHours is > 0 ? billedAt.AddHours(service.DeliveryHours.Value) : null;
    }

    /// <summary>Short delivery label for the test list: "4d · 5:00 PM", "4d", "5:00 PM", "96h", or "Std".</summary>
    public static string DeliveryLabel(Service service)
    {
        var days = service.DeliveryDays is > 0 ? $"{service.DeliveryDays}d" : (service.DeliveryTime.HasValue ? "0d" : "");
        var time = service.DeliveryTime is TimeSpan t ? DateTime.Today.Add(t).ToString("h:mm tt", System.Globalization.CultureInfo.InvariantCulture) : "";
        if (days.Length > 0 || time.Length > 0) return string.Join(" · ", new[] { days, time }.Where(x => x.Length > 0));
        return service.DeliveryHours is > 0 ? $"{service.DeliveryHours}h" : "Std";
    }

    public static bool IsDiscountExcluded(Service? service) =>
        service is not null && (string.Equals(service.DiscountType, DiscountNotApplicable, StringComparison.OrdinalIgnoreCase)
            || string.Equals(service.DiagnosticType, Material, StringComparison.OrdinalIgnoreCase));

    public sealed record TestDiscountInfo(decimal OriginalRate, decimal DiscountAmount, decimal EffectiveRate, bool IsActive, bool IsExpired, bool IsScheduled);

    public static TestDiscountInfo EvaluateDiscount(Service service, DateTime? now = null)
    {
        var rate = Math.Max(0m, service.SaleRate ?? 0m);
        if (service.DiscountValue is not > 0m || string.IsNullOrWhiteSpace(service.DiscountType) || IsDiscountExcluded(service))
            return new(rate, 0m, rate, IsActive: false, IsExpired: false, IsScheduled: false);

        var current = now ?? DateTime.Now;
        var expired = service.DiscountEnd.HasValue && current > service.DiscountEnd.Value;
        var scheduled = !expired && service.DiscountStart.HasValue && current < service.DiscountStart.Value;
        if (expired || scheduled)
            return new(rate, 0m, rate, IsActive: false, IsExpired: expired, IsScheduled: scheduled);

        var discAmount = string.Equals(service.DiscountType, "Percent", StringComparison.OrdinalIgnoreCase)
            ? Math.Round(rate * Math.Clamp(service.DiscountValue.Value, 0m, 100m) / 100m, 2)
            : Math.Min(rate, Math.Max(0m, service.DiscountValue.Value));

        return new(rate, discAmount, Math.Max(0m, rate - discAmount), IsActive: discAmount > 0m, IsExpired: false, IsScheduled: false);
    }

    public static decimal GetEffectiveSaleRate(Service service, DateTime? now = null) =>
        EvaluateDiscount(service, now).EffectiveRate;

    public static string CodePrefix(Service service, ServiceCategory? category = null) => Resolve(service, category) switch
    {
        Pathology => "PAT",
        Procedure => "SPL",
        Material => "MAT",
        _ => "IMG"
    };

    public static string FormatCode(Service service, ServiceCategory? category = null) =>
        $"{CodePrefix(service, category)}-{service.ID}";

    public static bool TryParseCode(string? raw, out int id)
    {
        id = 0;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var clean = raw.Trim().TrimStart('#');
        var dash = clean.LastIndexOf('-');
        if (dash >= 0 && dash < clean.Length - 1)
            clean = clean[(dash + 1)..];
        return int.TryParse(clean, out id) && id > 0;
    }
}
