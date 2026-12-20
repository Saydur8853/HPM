using HPM.Web.Data;
using HPM.Web.Data.Entities;

namespace HPM.Web.Services;

/// <summary>
/// Keeps the materials a new OPD diagnostic bill needs: one needle while it has a test marked "Needs blood", and one
/// of each material (a tube, a urine pot) that a test on the bill names as its auto material. Tests inside a package
/// add nothing. The needle is the service ticked as the auto needle in Investigations Setup. Saved bills are never
/// A test marked "own auto material" (Urine for C/S) takes a pot of its own, so with Urine R/M/E on the same bill
/// the bill gets two urine pots. Tests with the same tube but different tube groups (Hormone) get a tube per group.
/// Saved bills are never
/// changed, a material added by hand or inside a package is left alone, and once the counter removes an auto material
/// it does not come back on that bill. Auto materials are kept as the last rows.
/// A test taken in several samples (OGTT: Fasting, 1 h, 2 h) brings one tube per sample and one more needle for each
/// sample drawn again; its first draw shares the bill's needle.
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
        Func<int, int?>? materialOf = null, Func<int, IReadOnlyList<LabTestSample>>? samplesOf = null, Func<int, bool>? ownMaterial = null,
        Func<int, string?>? tubeGroupOf = null)
    {
        if (!isNewBill) return false;
        var wanted = isOpd ? Wanted(items, needsBlood, materialOf, samplesOf, ownMaterial, tubeGroupOf) : [];
        var wantedIds = wanted.Select(x => x.Id).ToHashSet();
        var before = items.Select(x => (x.TestID, x.Quantity)).ToList();

        items.RemoveAll(x => IsAutoRow(x) && !wantedIds.Contains(x.TestID));
        added.IntersectWith(wantedIds);
        foreach (var (id, quantity) in wanted)
        {
            var row = items.Find(x => IsAutoRow(x) && x.TestID == id);
            if (row is not null) { row.Quantity = quantity; continue; }
            if (items.Any(x => x.TestID == id)) continue;   // added by hand or in a package
            var material = Needle?.ID == id ? Needle : Materials[id];
            items.Add(new CashMemoSubDInvestigation
            {
                TestID = id,
                Rate = DiagnosticTestRouting.GetEffectiveSaleRate(material),
                Quantity = quantity
            });
            added.Add(id);
        }

        // Keep the auto materials as the last rows, under the tests they are for.
        var autoRows = wanted.Select(w => items.Find(x => IsAutoRow(x) && x.TestID == w.Id)).OfType<CashMemoSubDInvestigation>().ToList();
        items.RemoveAll(IsAutoRow);
        items.AddRange(autoRows);
        Renumber(items);
        return !before.SequenceEqual(items.Select(x => (x.TestID, x.Quantity)));
    }

    /// <summary>The draws (needles) one unit of a test needs: its first sample, and each later sample drawn again.</summary>
    public static int Draws(IReadOnlyList<LabTestSample> samples) => samples.Count == 0 ? 1 : samples.Where((s, i) => i == 0 || s.NewDraw).Count();

    // The needle first, then each material in the order its first test was added, with how many the bill needs.
    private List<(int Id, int Quantity)> Wanted(List<CashMemoSubDInvestigation> items, Func<int, bool> needsBlood,
        Func<int, int?>? materialOf, Func<int, IReadOnlyList<LabTestSample>>? samplesOf, Func<int, bool>? ownMaterial,
        Func<int, string?>? tubeGroupOf)
    {
        var tests = items.Where(x => !x.PackageId.HasValue && !IsAutoRow(x) && x.TestID != Needle?.ID && !Materials.ContainsKey(x.TestID)).ToList();
        var wanted = new List<(int Id, int Quantity)>();
        void Want(int id, int quantity)
        {
            if (quantity <= 0 || dismissed.Contains(id)) return;
            var at = wanted.FindIndex(x => x.Id == id);
            if (at < 0) wanted.Add((id, quantity));
            else wanted[at] = (id, wanted[at].Quantity + quantity);
        }

        if (Needle is not null && tests.Any(x => needsBlood(x.TestID)))
        {
            // One needle for the bill's first draw; a test taken in several samples adds one per later draw.
            var extra = tests.Where(x => needsBlood(x.TestID))
                .Sum(x => (Draws(samplesOf?.Invoke(x.TestID) ?? []) - 1) * Math.Max(1, x.Quantity));
            Want(Needle.ID, 1 + extra);
        }
        var shared = new HashSet<(int Material, string Group)>();
        foreach (var test in tests)
        {
            var samples = samplesOf?.Invoke(test.TestID) ?? [];
            if (samples.Count > 0)
            {
                foreach (var sample in samples)
                    if (sample.MaterialID is int own && Materials.ContainsKey(own)) Want(own, Math.Max(1, test.Quantity));
            }
            else if (materialOf?.Invoke(test.TestID) is int material && material != test.TestID && Materials.ContainsKey(material))
            {
                if (ownMaterial?.Invoke(test.TestID) == true) Want(material, Math.Max(1, test.Quantity));
                else if (shared.Add((material, LabAutoTubePlan.GroupKey(tubeGroupOf?.Invoke(test.TestID))))) Want(material, 1);
            }
        }
        return wanted;
    }

    private static void Renumber(List<CashMemoSubDInvestigation> items)
    {
        for (var i = 0; i < items.Count; i++) items[i].SLNo = i + 1;
    }
}
