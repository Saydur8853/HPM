using HPM.Web.Data;
using HPM.Web.Data.Entities;

namespace HPM.Web.Tests;

public sealed class TestDeliveryTimeTests
{
    private static readonly DateTime BilledAt = new(2026, 12, 20, 10, 30, 0);

    [Fact]
    public void Days_and_time_give_that_time_on_the_day_so_many_days_after_the_bill()
    {
        var test = new Service { DeliveryDays = 4, DeliveryTime = new TimeSpan(17, 0, 0) };
        Assert.Equal(new DateTime(2026, 12, 24, 17, 0, 0), DiagnosticTestRouting.PlannedDelivery(test, BilledAt));
        Assert.Equal("4d · 5:00 PM", DiagnosticTestRouting.DeliveryLabel(test));
    }

    [Fact]
    public void Time_only_is_the_same_day_until_it_has_passed_then_the_next_day()
    {
        var test = new Service { DeliveryTime = new TimeSpan(17, 0, 0) };
        Assert.Equal(new DateTime(2026, 12, 20, 17, 0, 0), DiagnosticTestRouting.PlannedDelivery(test, BilledAt));
        Assert.Equal(new DateTime(2026, 12, 21, 17, 0, 0), DiagnosticTestRouting.PlannedDelivery(test, new DateTime(2026, 12, 20, 18, 15, 0)));
    }

    [Fact]
    public void Days_only_keep_the_bill_time_and_old_hours_are_used_only_without_days_or_time()
    {
        Assert.Equal(new DateTime(2026, 12, 22, 10, 30, 0), DiagnosticTestRouting.PlannedDelivery(new Service { DeliveryDays = 2 }, BilledAt));
        Assert.Equal(new DateTime(2026, 12, 20, 16, 30, 0), DiagnosticTestRouting.PlannedDelivery(new Service { DeliveryHours = 6 }, BilledAt));
        Assert.Equal(new DateTime(2026, 12, 21, 17, 0, 0),
            DiagnosticTestRouting.PlannedDelivery(new Service { DeliveryDays = 1, DeliveryTime = new TimeSpan(17, 0, 0), DeliveryHours = 6 }, BilledAt));
        Assert.Null(DiagnosticTestRouting.PlannedDelivery(new Service(), BilledAt));
        Assert.Equal("Std", DiagnosticTestRouting.DeliveryLabel(new Service()));
    }
}
