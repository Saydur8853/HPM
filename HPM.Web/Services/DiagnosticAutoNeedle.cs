using HPM.Web.Data;
using HPM.Web.Data.Entities;

namespace HPM.Web.Services;

/// <summary>
/// Keeps the materials a new OPD diagnostic bill needs: one needle while it has a test marked "Needs blood", and one
/// of each material (a tube, a urine pot) that a test on the bill names as its auto material. Tests inside a package
/// add nothing. The needle is the service ticked as the auto needle in Investigations Setup. Saved bills are never
/// changed, a material added by hand or inside a package is left alone, and once the counter removes an auto material
/// it does not come back on that bill. Auto materials are kept as the last rows.
/// </summary>
public sealed class DiagnosticAutoNeedle
{
    private readonly HashSet<int> added = [];
    private readonly HashSet<int> dismissed = [];

    public Service? Needle { get; set; }
    /// <summary>The materials a test can name as its auto material, by ID.</summary>
    public Dictionary<int, Service> Materials { get; set; } = [];

    /// <summary>Call when a different bill is opened or started.</summary>
    public void Reset()
    {
        added.Clear();
        dismissed.Clear();
    }

    public bool IsAutoRow(CashMemoSubDInvestigation item) => !item.PackageId.HasValue && added.Contains(item.TestID);

    /// <summary>Call before the counter removes a row by hand.</summary>
    public void NoteRemoved(CashMemoSubDInvestigation item)
    {
        if (!IsAutoRow(item)) return;
        added.Remove(item.TestID);
        dismissed.Add(item.TestID);
    }

    /// <summary>Call before adding a package: a package that brings one of the materials replaces the auto one.</summary>
    public void YieldTo(List<CashMemoSubDInvestigation> items, IEnumerable<int> incomingTestIds)
    {
        var yielded = incomingTestIds.Where(added.Contains).ToHashSet();
        if (yielded.Count == 0) return;
        items.RemoveAll(x => IsAutoRow(x) && yielded.Contains(x.TestID));
        added.ExceptWith(yielded);
        Renumber(items);
    }

    /// <summary>Adds or removes the auto materials to match the bill. Returns true when the rows changed.</summary>
    public bool Sync(List<CashMemoSubDInvestigation> items, bool isNewBill, bool isOpd, Func<int, bool> needsBlood,
        Func<int, int?>? materialOf = null)
    {
        if (!isNewBill) return false;
        var wanted = isOpd ? Wanted(items, needsBlood, materialOf) : [];
        var before = items.Select(x => x.TestID).ToList();

        items.RemoveAll(x => IsAutoRow(x) && !wanted.Contains(x.TestID));
        added.IntersectWith(wanted);
        foreach (var id in wanted.Where(id => items.All(x => x.TestID != id)))
        {
            var material = Needle?.ID == id ? Needle : Materials[id];
            items.Add(new CashMemoSubDInvestigation
            {
                TestID = id,
                Rate = DiagnosticTestRouting.GetEffectiveSaleRate(material),
                Quantity = 1
            });
            added.Add(id);
        }

        // Keep the auto materials as the last rows, under the tests they are for.
        var autoRows = wanted.Select(id => items.Find(x => IsAutoRow(x) && x.TestID == id)).OfType<CashMemoSubDInvestigation>().ToList();
        items.RemoveAll(IsAutoRow);
        items.AddRange(autoRows);
        Renumber(items);
        return !before.SequenceEqual(items.Select(x => x.TestID));
    }

    // The needle first, then each material in the order its first test was added.
    private List<int> Wanted(List<CashMemoSubDInvestigation> items, Func<int, bool> needsBlood, Func<int, int?>? materialOf)
    {
        var tests = items.Where(x => !x.PackageId.HasValue && !IsAutoRow(x)).Select(x => x.TestID).ToList();
        var wanted = new List<int>();
        if (Needle is not null && tests.Any(id => id != Needle.ID && needsBlood(id))) wanted.Add(Needle.ID);
        if (materialOf is not null)
            foreach (var id in tests)
                if (materialOf(id) is int material && material != id && Materials.ContainsKey(material)) wanted.Add(material);
        return wanted.Distinct().Where(id => !dismissed.Contains(id)).ToList();
    }

    private static void Renumber(List<CashMemoSubDInvestigation> items)
    {
        for (var i = 0; i < items.Count; i++) items[i].SLNo = i + 1;
    }
}
