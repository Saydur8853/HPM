using HPM.Web.Data.Entities;

namespace HPM.Web.Data;

public static class DiagnosticPackagePricing
{
    public const decimal MaximumAmount = 9999999999999999.99m;

    public static decimal ListRate(Service service) =>
        Math.Round(Math.Max(0m, service.SaleRate ?? 0m), 2, MidpointRounding.AwayFromZero);

    public static List<CashMemoSubDInvestigation> BuildLines(DiagnosticPackage package, IReadOnlyDictionary<int, Service> catalog)
    {
        if (package.Items.Count == 0 || package.Items.Any(x => x.Quantity <= 0 || !catalog.ContainsKey(x.ServiceId)))
            throw new InvalidOperationException("The package must contain valid items with positive quantities.");
        if (!package.Items.Any(x => DiagnosticTestRouting.Resolve(catalog[x.ServiceId]) != DiagnosticTestRouting.Material))
            throw new InvalidOperationException("The package must contain at least one investigation.");

        var lines = package.Items.OrderBy(x => x.ServiceId).Select(x => new CashMemoSubDInvestigation
        {
            TestID = x.ServiceId,
            Quantity = x.Quantity,
            Rate = ListRate(catalog[x.ServiceId]),
            PackageId = package.Id,
            PackageName = package.Name
        }).ToList();
        var regularTotal = lines.Sum(x => x.Rate * x.Quantity);
        if (regularTotal > MaximumAmount || package.Fee < 0 || package.Fee > regularTotal || decimal.Round(package.Fee, 2) != package.Fee)
            throw new InvalidOperationException("Enter a package fee from zero to the regular total, with up to two decimal places.");

        var offer = regularTotal - package.Fee;
        if (offer == 0) return lines;

        // Round cumulative shares so the offer is fully allocated, even across very small lines.
        decimal cumulativeGross = 0, allocated = 0;
        foreach (var line in lines)
        {
            cumulativeGross += line.Rate * line.Quantity;
            var cumulativeDiscount = Math.Round(offer * (cumulativeGross / regularTotal), 2, MidpointRounding.AwayFromZero);
            line.DiscountAmount = cumulativeDiscount - allocated;
            allocated = cumulativeDiscount;
        }
        return lines;
    }
}
