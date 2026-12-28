namespace HPM.Web.Services;

// Plans the tubes of a bill from each test's auto material (Tube Purple (EDTA), Urine Pot …): one tube per material,
// and per sample number, so a test ordered twice gets two tubes. Tests without a material are left for the user.
// A test taken in several samples (OGTT: Fasting, 1 hr, 2 hrs) names each sample's tube, and each gets a tube of its own.
// A test marked "own auto material" (Urine for C/S) also gets a tube of its own.
// Tests in a tube group (Hormone) share a tube only with tests of the same group: TSH and FT4 get a Tube Red apart
// from the Creatinine and LFT Tube Red.
public static class LabAutoTubePlan
{
    public sealed record Order(long ItemID, int ServiceID, int Occurrence, string Name, int SampleNo = 1, int? MaterialID = null);

    public sealed record Tube(int MaterialID, string MaterialName, string SpecimenType, int Occurrence, IReadOnlyList<Order> Orders);

    public sealed record Plan(IReadOnlyList<Tube> Tubes, IReadOnlyList<Order> Manual);

    private static readonly string[] SpecimenWords = ["Urine", "Stool", "Sputum", "Swab", "Semen", "Fluid"];

    // specimenOf: the specimen set on the tube (Whole Blood …); when it is empty the tube's name decides.
    public static Plan Build(IEnumerable<Order> orders, Func<int, int?> materialOf, Func<int, string?> materialName,
        Func<int, string?>? specimenOf = null, Func<int, bool>? ownMaterial = null, Func<int, string?>? tubeGroupOf = null)
    {
        var tubes = new List<(int Material, string Name, int Occurrence, bool Own, string Group, List<Order> Orders)>();
        var manual = new List<Order>();
        foreach (var order in orders)
        {
            var material = order.MaterialID ?? materialOf(order.ServiceID);
            var name = material is { } id ? materialName(id) : null;
            if (material is not { } materialId || string.IsNullOrWhiteSpace(name))
            {
                manual.Add(order);
                continue;
            }
            var own = order.MaterialID.HasValue || ownMaterial?.Invoke(order.ServiceID) == true;
            var group = GroupKey(tubeGroupOf?.Invoke(order.ServiceID));
            var index = own ? -1 : tubes.FindIndex(x => x.Material == materialId && x.Occurrence == order.Occurrence && !x.Own && x.Group == group);
            if (index < 0) tubes.Add((materialId, name.Trim(), order.Occurrence, own, group, [order]));
            else tubes[index].Orders.Add(order);
        }
        return new Plan(
            tubes.OrderBy(x => x.Occurrence)
                .Select(x => new Tube(x.Material, x.Name,
                    specimenOf?.Invoke(x.Material) is { Length: > 0 } set ? set.Trim() : SpecimenTypeOf(x.Name), x.Occurrence, x.Orders))
                .ToList(),
            manual);
    }

    /// <summary>The tube group as tests are matched on it: trimmed, case ignored; empty for none.</summary>
    public static string GroupKey(string? group) => (group ?? "").Trim().ToUpperInvariant();

    // What the patient gives, not the tube's additive: "Tube Purple (EDTA)" -> "Whole Blood", "Tube Red (Serum)" -> "Serum",
    // "Tube Gray (Fluoride)" -> "Plasma", "Urine Pot" -> "Urine". Any other name is used as it is.
    public static string SpecimenTypeOf(string materialName)
    {
        var name = materialName.Trim();
        var open = name.LastIndexOf('(');
        var close = name.LastIndexOf(')');
        if (open >= 0 && close > open + 1)
        {
            var inside = name[(open + 1)..close].Trim();
            if (inside.Equals("EDTA", StringComparison.OrdinalIgnoreCase)) return "Whole Blood";
            if (inside.Equals("Serum", StringComparison.OrdinalIgnoreCase) || inside.Equals("Clot", StringComparison.OrdinalIgnoreCase)) return "Serum";
            if (inside is { Length: > 0 } && new[] { "Fluoride", "Citrate", "Heparin" }.Any(x => inside.Contains(x, StringComparison.OrdinalIgnoreCase))) return "Plasma";
            if (inside.Length > 0) return inside;
        }
        foreach (var word in SpecimenWords)
            if (name.Contains(word, StringComparison.OrdinalIgnoreCase)) return word;
        return name;
    }
}
