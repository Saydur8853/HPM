using HPM.Web.Data;
using HPM.Web.Services;
using Microsoft.EntityFrameworkCore;

namespace Hpm.LabIntegration;

public static class LabGatewayEndpoints
{
    public static void MapLabGateway(this WebApplication app)
    {
        app.MapPost("/api/lab-gateway/results", async (HttpContext context, IDbContextFactory<HpmDbContext> factory,
            LabGatewayService service, HPM.Web.Security.HospitalLicenseService licenses, IWebHostEnvironment environment, CancellationToken ct) =>
        {
            if (!context.Request.IsHttps && !(environment.IsDevelopment() && context.Connection.RemoteIpAddress is { } peer && System.Net.IPAddress.IsLoopback(peer)))
                return Results.Json(new { error = "HTTPS is required." }, statusCode: 400);
            if (context.Request.ContentLength > 32768) return Results.StatusCode(413);
            if (!Guid.TryParse(context.Request.Headers["X-Gateway-Id"], out var id)) return Results.Unauthorized();
            var auth = context.Request.Headers.Authorization.ToString();
            if (!auth.StartsWith("Bearer ", StringComparison.Ordinal)) return Results.Unauthorized();
            await using var db = await factory.CreateDbContextAsync(ct);
            var client = await db.LabGatewayClients.AsNoTracking().SingleOrDefaultAsync(x => x.ID == id && x.Enabled, ct);
            if (client == null || !LabGatewayService.TokenMatches(auth[7..], client.TokenHash)) return Results.Unauthorized();
            if (!(await licenses.EnabledModulesAsync(ct)).Contains(HPM.Web.Security.LicensedModules.Diagnostics)) return Results.StatusCode(403);
            GatewayResultRequest? payload;
            try
            {
                // Bound chunked requests too; do not trust Content-Length alone.
                using var buffer = new MemoryStream();
                var bytes = new byte[4096]; int count;
                while ((count = await context.Request.Body.ReadAsync(bytes, ct)) > 0)
                {
                    if (buffer.Length + count > 32768) return Results.StatusCode(413);
                    await buffer.WriteAsync(bytes.AsMemory(0, count), ct);
                }
                payload = System.Text.Json.JsonSerializer.Deserialize<GatewayResultRequest>(buffer.ToArray(), new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
            }
            catch (System.Text.Json.JsonException) { return Results.BadRequest(new { error = "Invalid JSON." }); }
            if (payload == null || !payload.IsValid()) return Results.BadRequest(new { error = "Invalid result payload or field length." });
            try { return Results.Ok(await service.ReceiveAsync(id, payload, ct)); }
            catch (ArgumentException error) when (error.ParamName == nameof(GatewayResultRequest.SampleId))
            {
                return Results.BadRequest(new { code = "sample_not_registered", error = "No registered HPM tube or billed legacy sample matches this identifier." });
            }
            catch (InvalidOperationException) { return Results.Conflict(new { error = "Event conflict or gateway disabled. Review configuration; result has not been replaced." }); }
        }).AllowAnonymous().DisableAntiforgery().RequireRateLimiting("lab-gateway");
    }
}
