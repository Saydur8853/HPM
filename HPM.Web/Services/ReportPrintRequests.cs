namespace HPM.Web.Services;

// A page asks for a bill's published lab reports to be printed; the global bill scan handler (in the layout)
// opens the same report print window a bill scan opens. One per circuit.
public sealed class ReportPrintRequests
{
    public event Func<long, Task>? Requested;

    public Task RequestAsync(long billId) => Requested?.Invoke(billId) ?? Task.CompletedTask;
}
