using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server.Circuits;

namespace HPM.Web.Services;

/// <summary>
/// Writes one log line when a browser tab opens, loses, regains or closes its live connection,
/// so "the page froze / asked me to refresh" reports can be matched to a user and a time.
/// </summary>
public sealed class ConnectionLogCircuitHandler(
    AuthenticationStateProvider authStateProvider,
    ILogger<ConnectionLogCircuitHandler> logger) : CircuitHandler
{
    private string userName = "anonymous";
    private DateTime? downSince;

    public override async Task OnCircuitOpenedAsync(Circuit circuit, CancellationToken cancellationToken)
    {
        try
        {
            var state = await authStateProvider.GetAuthenticationStateAsync();
            userName = state.User.Identity?.Name is { Length: > 0 } name ? name : "anonymous";
        }
        catch (InvalidOperationException)
        {
            // Authentication state is not ready yet; keep "anonymous".
        }
        logger.LogInformation("Connection opened for {UserName} (circuit {CircuitId})", userName, circuit.Id);
    }

    public override Task OnConnectionDownAsync(Circuit circuit, CancellationToken cancellationToken)
    {
        downSince = DateTime.UtcNow;
        logger.LogInformation("Connection lost for {UserName} (circuit {CircuitId})", userName, circuit.Id);
        return Task.CompletedTask;
    }

    public override Task OnConnectionUpAsync(Circuit circuit, CancellationToken cancellationToken)
    {
        if (downSince is { } since)
        {
            logger.LogInformation("Connection restored for {UserName} after {Seconds:0}s (circuit {CircuitId})",
                userName, (DateTime.UtcNow - since).TotalSeconds, circuit.Id);
            downSince = null;
        }
        return Task.CompletedTask;
    }

    public override Task OnCircuitClosedAsync(Circuit circuit, CancellationToken cancellationToken)
    {
        if (downSince is { } since)
            logger.LogInformation("Session ended for {UserName} after being disconnected {Minutes:0.#} min (circuit {CircuitId})",
                userName, (DateTime.UtcNow - since).TotalMinutes, circuit.Id);
        else
            logger.LogInformation("Connection closed for {UserName} (circuit {CircuitId})", userName, circuit.Id);
        return Task.CompletedTask;
    }
}
