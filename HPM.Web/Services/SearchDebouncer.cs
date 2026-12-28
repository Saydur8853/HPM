namespace HPM.Web.Services;

/// <summary>
/// Search-as-you-type helper for one search box. Each keystroke calls <see cref="RunAsync"/>;
/// the search runs only after typing pauses, only for the latest text, and never two at once,
/// so an older, slower search cannot overwrite the results of a newer one.
/// Use one instance per search box; a Blazor circuit runs these calls one at a time.
/// </summary>
public sealed class SearchDebouncer(int delayMilliseconds = 300)
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private long version;

    /// <summary>Runs <paramref name="search"/> once typing has paused; skips it if newer text arrived meanwhile.</summary>
    public async Task RunAsync(Func<Task> search)
    {
        var mine = ++version;
        await Task.Delay(delayMilliseconds);
        if (mine != version) return;

        await gate.WaitAsync();
        try
        {
            if (mine != version) return;
            await search();
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Runs <paramref name="search"/> at once (for example on focus or Enter), still one at a time,
    /// and drops any search that was waiting for typing to pause.</summary>
    public async Task RunNowAsync(Func<Task> search)
    {
        var mine = ++version;
        await gate.WaitAsync();
        try
        {
            if (mine != version) return;
            await search();
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Drops any search still waiting, for example when the box is cleared or a result is picked.</summary>
    public void Cancel() => version++;
}
