using HPM.Web.Data.Entities;

namespace HPM.Web.Services;

/// <summary>Stable identity matching for editable medicine catalogue files.</summary>
public sealed class MedicineCatalogueIndex(IEnumerable<Service> medicines)
{
    private readonly Dictionary<int, Service> byId = medicines.ToDictionary(x => x.ID);
    private readonly ILookup<string, Service> bySku = medicines.Where(x => !string.IsNullOrWhiteSpace(x.Sku))
        .ToLookup(x => x.Sku!.Trim(), StringComparer.OrdinalIgnoreCase);
    private readonly ILookup<string, Service> byName = medicines.Where(x => !string.IsNullOrWhiteSpace(x.Name))
        .ToLookup(x => x.Name!.Trim(), StringComparer.OrdinalIgnoreCase);

    public (Service? Medicine, string? Error) Resolve(int? id, string? sku, string name)
    {
        var skuMatches = string.IsNullOrWhiteSpace(sku) ? [] : bySku[sku.Trim()].ToList();
        var nameMatches = byName[name.Trim()].ToList();
        if (skuMatches.Count > 1) return (null, "SKU is ambiguous; use a unique SKU.");
        Service? target;
        if (id.HasValue)
        {
            if (!byId.TryGetValue(id.Value, out target))
                return (null, $"MedicineID {id} was not found. Leave MedicineID blank for a new medicine.");
            if (skuMatches.Any(x => x.ID != target.ID))
                return (null, "MedicineID and SKU refer to different medicines.");
        }
        else if (skuMatches.Count == 1) target = skuMatches[0];
        else
        {
            if (nameMatches.Count > 1) return (null, "Name matches multiple medicines; supply MedicineID or SKU.");
            target = nameMatches.SingleOrDefault();
        }
        if (nameMatches.Any(x => x.ID != target?.ID))
            return (null, "Name already belongs to another medicine.");
        return (target, null);
    }
}

public static class MedicineCatalogueRules
{
    public const int CategoryId = 3;

    // Reserve each generated value as it is assigned, including custom SKUs already in the file.
    public static string AllocateSku(int id, ISet<string> reserved)
    {
        var basis = $"MED-{id:D5}";
        var candidate = basis;
        for (var suffix = 2; !reserved.Add(candidate); suffix++) candidate = $"{basis}-{suffix}";
        return candidate;
    }
}
