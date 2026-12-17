namespace HPM.Web.Services;

// Plans the tubes of a bill from each test's auto material (Tube Purple (EDTA), Urine Pot …): one tube per material,
// and per sample number, so a test ordered twice gets two tubes. Tests without a material are left for the user.
public static class LabAutoTubePlan
{
    public sealed record Order(long ItemID, int ServiceID, int Occurrence, string Name);

    public sealed record Tube(int MaterialID, string MaterialName, string SpecimenType, int Occurrence, IReadOnlyList<Order> Orders);

    public sealed record Plan(IReadOnlyList<Tube> Tubes, IReadOnlyList<Order> Manual);

    private static readonly string[] SpecimenWords = ["Urine", "Stool", "Sputum", "Swab", "Semen", "Fluid"];

    public static Plan Build(IEnumerable<Order> orders, Func<int, int?> materialOf, Func<int, string?> materialName)
    {
        var tubes = new List<(int Material, string Name, int Occurrence, List<Order> Orders)>();
        var manual = new List<Order>();
        foreach (var order in orders)
        {
            var material = materialOf(order.ServiceID);
            var name = material is { } id ? materialName(id) : null;
            if (material is not { } materialId || string.IsNullOrWhiteSpace(name))
            {
                manual.Add(order);
                continue;
            }
            var index = tubes.FindIndex(x => x.Material == materialId && x.Occurrence == order.Occurrence);
            if (index < 0) tubes.Add((materialId, name.Trim(), order.Occurrence, [order]));
            else tubes[index].Orders.Add(order);
        }
        return new Plan(
            tubes.OrderBy(x => x.Occurrence)
                .Select(x => new Tube(x.Material, x.Name, SpecimenTypeOf(x.Name), x.Occurrence, x.Orders))
                .ToList(),
            manual);
    }

    // "Tube Purple (EDTA)" -> "EDTA"; "Urine Pot" -> "Urine"; any other name is used as it is.
    public static string SpecimenTypeOf(string materialName)
    {
        var name = materialName.Trim();
        var open = name.LastIndexOf('(');
        var close = name.LastIndexOf(')');
        if (open >= 0 && close > open + 1)
        {
            var inside = name[(open + 1)..close].Trim();
            if (inside.Length > 0) return inside;
        }
        foreach (var word in SpecimenWords)
            if (name.Contains(word, StringComparison.OrdinalIgnoreCase)) return word;
        return name;
    }
}
