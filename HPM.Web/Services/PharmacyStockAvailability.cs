using System.Linq.Expressions;
using HPM.Web.Data;
using HPM.Web.Data.Entities;

namespace HPM.Web.Services;

public static class PharmacyStockAvailability
{
    public static Expression<Func<MedicineStoreBalance, bool>> AvailableOn(DateTime today) =>
        b => b.Balance > 0 && (b.ExpireDate == null || b.ExpireDate >= today.Date);

    public static IQueryable<MedicineStoreBalance> Query(HpmDbContext db, DateTime today, int storeId = 0) =>
        db.MedicineStoreBalances.Where(AvailableOn(today))
            .Where(b => (storeId == 0 || b.MedicineStoreID == storeId)
                && db.MedicineStores.Any(s => s.ID == b.MedicineStoreID && s.IsActive));

    public static Summary Summarize(IEnumerable<MedicineStoreBalance> balances, DateTime today)
    {
        // Plain predicate (same rule as AvailableOn). Compiling the expression here cost milliseconds per call
        // and the stock page calls this once per medicine/store row, which froze the page on real data.
        var day = today.Date;
        var positive = balances.Where(x => x.Balance > 0).ToList();
        var available = positive.Where(x => x.ExpireDate == null || x.ExpireDate >= day).ToList();
        return new Summary(available.Sum(x => x.Balance),
            positive.Where(x => x.ExpireDate < today.Date).Sum(x => x.Balance),
            available.Select(x => x.ExpireDate).DefaultIfEmpty().Min());
    }

    public sealed record Summary(decimal Available, decimal Expired, DateTime? NearestExpiry);
}
