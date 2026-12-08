using HPM.Web.Data.Entities;

namespace HPM.Web.Data;

/// <summary>
/// Discount rules of a diagnostic bill.
/// A test marked "Not Applicable" takes no discount at all. A test given its own % when added takes only
/// that %. The bill-level discount (% + fixed amount) applies to the remaining tests only and is spread
/// over them in proportion to their amount, so every line knows exactly how much discount it carries
/// (used by returns to refund what the patient really paid for a test).
/// </summary>
public static class DiagnosticBillDiscount
{
    public sealed record Line(decimal Gross, bool Excluded, decimal? ItemPercent);

    public sealed record Result(
        decimal[] LineDiscounts,
        decimal ItemDiscountTotal,
        decimal DiscountableTotal,
        decimal BillDiscount,
        decimal TotalDiscount);

    public static decimal ItemDiscount(decimal gross, decimal? percent) =>
        percent is > 0m ? Math.Round(gross * Math.Min(percent.Value, 100m) / 100m, 2, MidpointRounding.AwayFromZero) : 0m;

    public static bool HasOwnDiscount(Line line) => !line.Excluded && line.ItemPercent is > 0m;

    public static bool TakesBillDiscount(Line line) => !line.Excluded && !HasOwnDiscount(line);

    public static Result Calculate(IReadOnlyList<Line> lines, decimal billPercent, decimal billFixed)
    {
        var discounts = new decimal[lines.Count];
        decimal itemTotal = 0m, discountable = 0m;
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (HasOwnDiscount(line))
            {
                discounts[i] = ItemDiscount(line.Gross, line.ItemPercent);
                itemTotal += discounts[i];
            }
            else if (TakesBillDiscount(line))
            {
                discountable += Math.Max(0m, line.Gross);
            }
        }

        var percentPart = Math.Round(discountable * Math.Clamp(billPercent, 0m, 100m) / 100m, 2, MidpointRounding.AwayFromZero);
        var billDiscount = Math.Round(percentPart + Math.Max(0m, billFixed), 2, MidpointRounding.AwayFromZero);

        // Spread what the discountable lines can carry; the last one takes the rounding remainder.
        var toSpread = Math.Min(billDiscount, discountable);
        if (toSpread > 0m)
        {
            var targets = Enumerable.Range(0, lines.Count).Where(i => TakesBillDiscount(lines[i]) && lines[i].Gross > 0m).ToList();
            var left = toSpread;
            for (var k = 0; k < targets.Count; k++)
            {
                var i = targets[k];
                var share = k == targets.Count - 1
                    ? left
                    : Math.Round(toSpread * lines[i].Gross / discountable, 2, MidpointRounding.AwayFromZero);
                share = Math.Min(share, Math.Min(left, lines[i].Gross));
                discounts[i] += share;
                left -= share;
            }
        }

        return new(discounts, itemTotal, discountable, billDiscount, Math.Round(itemTotal + billDiscount, 2));
    }

    /// <summary>
    /// Value of the returned units before caps. Bills whose lines record their discount use exactly what was paid
    /// per line; older bills (line discounts not recorded) keep the bill-wide proportional rule.
    /// </summary>
    public static decimal ReturnValue(
        IEnumerable<CashMemoSubDInvestigation> allItems,
        decimal memoDiscount,
        IEnumerable<(CashMemoSubDInvestigation Item, int ReturnQty)> returned)
    {
        var items = allItems.ToList();
        var picked = returned.ToList();
        var gross = items.Sum(x => x.Rate * x.Quantity);
        var lineDiscountsRecorded = memoDiscount <= 0m || Math.Abs(items.Sum(x => x.DiscountAmount) - memoDiscount) <= 0.05m;
        if (lineDiscountsRecorded)
            return picked.Sum(p => LineNet(p.Item.Rate, p.Item.Quantity, memoDiscount <= 0m ? 0m : p.Item.DiscountAmount, p.ReturnQty));
        if (gross <= 0m) return 0m;
        var net = Math.Max(0m, gross - memoDiscount);
        return Math.Round(net * picked.Sum(p => p.Item.Rate * p.ReturnQty) / gross, 2, MidpointRounding.AwayFromZero);
    }

    /// <summary>What the patient paid for <paramref name="returnQty"/> units of a saved line (gross less the line's discount).</summary>
    public static decimal LineNet(decimal rate, int quantity, decimal lineDiscount, int returnQty)
    {
        if (quantity <= 0) return 0m;
        var net = Math.Max(0m, rate * quantity - lineDiscount);
        return Math.Round(net * Math.Min(returnQty, quantity) / quantity, 2, MidpointRounding.AwayFromZero);
    }
}
