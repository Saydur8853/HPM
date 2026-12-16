using HPM.Web.Data;
using HPM.Web.Data.Entities;

namespace HPM.Web.Services;

/// <summary>
/// Keeps one needle on a new OPD diagnostic bill while it has a test marked "Needs blood" (outside a package).
/// The needle is the service ticked as the auto needle in Investigations Setup. Saved bills are never changed,
/// a needle added by hand or inside a package is left alone, and once the counter removes the auto needle it
/// does not come back on that bill. The auto needle is kept as the last row.
/// </summary>
public sealed class DiagnosticAutoNeedle
{
    public Service? Needle { get; set; }
    /// <summary>The needle row on the bill was added by this class.</summary>
    public bool Added { get; private set; }
    /// <summary>The counter removed the auto needle from this bill.</summary>
    public bool Dismissed { get; private set; }

    /// <summary>Call when a different bill is opened or started.</summary>
    public void Reset() => Added = Dismissed = false;

    public bool IsAutoRow(CashMemoSubDInvestigation item) =>
        Added && Needle is not null && item.TestID == Needle.ID && !item.PackageId.HasValue;

    /// <summary>Call before the counter removes a row by hand.</summary>
    public void NoteRemoved(CashMemoSubDInvestigation item)
    {
        if (!IsAutoRow(item)) return;
        Added = false;
        Dismissed = true;
    }

    /// <summary>Call before adding a package: a package that brings the needle replaces the auto one.</summary>
    public void YieldTo(List<CashMemoSubDInvestigation> items, IEnumerable<int> incomingTestIds)
    {
        if (!Added || Needle is null || !incomingTestIds.Contains(Needle.ID)) return;
        items.RemoveAll(IsAutoRow);
        Added = false;
        Renumber(items);
    }

    /// <summary>Adds or removes the auto needle to match the bill. Returns true when the rows changed.</summary>
    public bool Sync(List<CashMemoSubDInvestigation> items, bool isNewBill, bool isOpd, Func<int, bool> needsBlood)
    {
        if (Needle is null || !isNewBill) return false;
        var needleId = Needle.ID;
        var wanted = isOpd && !Dismissed
            && items.Any(x => !x.PackageId.HasValue && x.TestID != needleId && needsBlood(x.TestID));
        if (wanted && items.All(x => x.TestID != needleId))
        {
            items.Add(new CashMemoSubDInvestigation
            {
                SLNo = items.Count + 1,
                TestID = needleId,
                Rate = DiagnosticTestRouting.GetEffectiveSaleRate(Needle),
                Quantity = 1
            });
            Added = true;
            return true;
        }
        if (wanted)
        {
            // Keep the auto needle as the last row, under the tests it is for.
            var row = items.FindIndex(IsAutoRow);
            if (row < 0 || row == items.Count - 1) return false;
            var needleRow = items[row];
            items.RemoveAt(row);
            items.Add(needleRow);
            Renumber(items);
            return true;
        }
        if (!Added) return false;
        items.RemoveAll(IsAutoRow);
        Added = false;
        Renumber(items);
        return true;
    }

    private static void Renumber(List<CashMemoSubDInvestigation> items)
    {
        for (var i = 0; i < items.Count; i++) items[i].SLNo = i + 1;
    }
}
