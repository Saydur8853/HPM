using Microsoft.EntityFrameworkCore;

namespace HPM.Web.Data;

/// <summary>
/// When a saved diagnostic bill can no longer be changed. Once a sample tube of the bill is taken, or once the
/// bill's day has passed, its tests, prices, discounts and patient details stay as billed; the only thing left
/// to do on it is to collect what is still due. A test wanted later goes on a new bill, so a closed day's
/// figures never change.
/// </summary>
public static class DiagnosticBillLock
{
    public enum Reason { None, SampleTaken, DayPassed }

    /// <summary>The bill was made on an earlier calendar day than <paramref name="now"/>.</summary>
    public static bool DayHasPassed(DateTime billedAt, DateTime now) => billedAt.Date < now.Date;

    /// <summary>A tube counts as taken once it leaves "Pending" (collected, received, in process, rejected …).</summary>
    public static Task<bool> SampleTakenAsync(HpmDbContext db, long memoId) =>
        db.LabSpecimens.AnyAsync(x => x.MemoID == memoId && (x.CollectedAt != null || x.Status != "Pending"));

    public static async Task<Reason> ReasonAsync(HpmDbContext db, long memoId, DateTime billedAt, DateTime now)
    {
        if (memoId <= 0) return Reason.None;
        if (await SampleTakenAsync(db, memoId)) return Reason.SampleTaken;
        return DayHasPassed(billedAt, now) ? Reason.DayPassed : Reason.None;
    }

    public static string Message(Reason reason, DateTime billedAt, bool bangla) => reason switch
    {
        Reason.SampleTaken => bangla
            ? "এই বিলের স্যাম্পল নেওয়া হয়ে গেছে, তাই বিলটা আর বদলানো যাবে না। বকেয়া থাকলে শুধু তা আদায় করা যাবে। নতুন টেস্টের জন্য নতুন বিল করুন।"
            : "A sample of this bill has been taken, so the bill can no longer be changed. Only a due amount can be collected. Make a new bill for another test.",
        Reason.DayPassed => bangla
            ? $"বিলটা {billedAt:dd MMM yyyy}-এর; দিন পার হয়ে গেছে, তাই এতে আর টেস্ট যোগ বা কিছু বদলানো যাবে না। বকেয়া থাকলে শুধু তা আদায় করা যাবে। নতুন টেস্টের জন্য নতুন বিল করুন।"
            : $"This bill is from {billedAt:dd MMM yyyy}; its day has passed, so no test can be added and nothing changed. Only a due amount can be collected. Make a new bill for another test.",
        _ => ""
    };
}
