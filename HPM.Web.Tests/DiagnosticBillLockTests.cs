using HPM.Web.Data;

namespace HPM.Web.Tests;

public sealed class DiagnosticBillLockTests
{
    [Fact]
    public void A_bill_locks_from_the_next_calendar_day()
    {
        var billedAt = new DateTime(2026, 12, 19, 19, 54, 0);
        Assert.False(DiagnosticBillLock.DayHasPassed(billedAt, new DateTime(2026, 12, 19, 23, 59, 0)));
        Assert.True(DiagnosticBillLock.DayHasPassed(billedAt, new DateTime(2026, 12, 20, 0, 1, 0)));
        Assert.Contains("19 Dec 2026", DiagnosticBillLock.Message(DiagnosticBillLock.Reason.DayPassed, billedAt, bangla: false));
        Assert.Equal("", DiagnosticBillLock.Message(DiagnosticBillLock.Reason.None, billedAt, bangla: false));
    }
}
