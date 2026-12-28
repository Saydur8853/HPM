namespace HPM.Web.Services;

/// <summary>
/// Tells open Doctor Desk pages that a doctor's queue changed (a check-in, a ticket, a visit started or closed),
/// so they reload at once instead of waiting for a page refresh. In-process: every site runs as one app.
/// </summary>
public static class ClinicalQueueSignal
{
    public static event Action<int>? Changed;

    public static void Raise(int doctorId)
    {
        var handlers = Changed;
        if (handlers is null) return;
        foreach (var handler in handlers.GetInvocationList().Cast<Action<int>>())
        {
            try { handler(doctorId); }
            catch { /* a closed page must not stop the others */ }
        }
    }

    /// <summary>
    /// Raised after a save. Inside a transaction the rows are not visible to other connections until it commits,
    /// so the signal is sent again a little later as well.
    /// </summary>
    public static void RaiseAfterSave(IReadOnlyCollection<int> doctorIds, bool insideTransaction)
    {
        if (doctorIds.Count == 0) return;
        _ = Task.Run(async () =>
        {
            if (insideTransaction) await Task.Delay(800);
            foreach (var id in doctorIds) Raise(id);
            if (insideTransaction)
            {
                await Task.Delay(2500);
                foreach (var id in doctorIds) Raise(id);
            }
        });
    }
}
