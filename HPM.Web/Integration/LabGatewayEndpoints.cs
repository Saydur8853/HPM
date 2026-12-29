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
            var (id, denied) = await AuthorizeAsync(context, factory, licenses, environment, 32768, ct);
            if (denied != null) return denied;
            var (body, tooLarge) = await ReadBodyAsync(context, 32768, ct);
            if (tooLarge) return Results.StatusCode(413);
            GatewayResultRequest? payload;
            try { payload = System.Text.Json.JsonSerializer.Deserialize<GatewayResultRequest>(body, Json); }
            catch (System.Text.Json.JsonException) { return Results.BadRequest(new { error = "Invalid JSON." }); }
            if (payload == null || !payload.IsValid()) return Results.BadRequest(new { error = "Invalid result payload or field length." });
            try { return Results.Ok(await service.ReceiveAsync(id, payload, ct)); }
            catch (ArgumentException error) when (error.ParamName == nameof(GatewayResultRequest.SampleId))
            {
                return Results.BadRequest(new { code = "sample_not_registered", error = "No registered HPM tube or billed legacy sample matches this identifier." });
            }
            catch (InvalidOperationException) { return Results.Conflict(new { error = "Event conflict or gateway disabled. Review configuration; result has not been replaced." }); }
        }).AllowAnonymous().DisableAntiforgery().RequireRateLimiting("lab-gateway");

        // A picture from a DICOM machine (ultrasound, X-ray ...), as a JPEG made on the lab PC.
        app.MapPost("/api/lab-gateway/images", async (HttpContext context, IDbContextFactory<HpmDbContext> factory,
            DiagnosticImageService images, HPM.Web.Security.HospitalLicenseService licenses, IWebHostEnvironment environment, CancellationToken ct) =>
        {
            var (id, denied) = await AuthorizeAsync(context, factory, licenses, environment, GatewayImageRequest.MaxBytes, ct);
            if (denied != null) return denied;
            var (payload, invalid) = await ReadJsonAsync<GatewayImageRequest>(context, GatewayImageRequest.MaxBytes, q => q.IsValid(), ct);
            if (invalid != null) return invalid;
            try { return Results.Ok(await images.ReceiveFromGatewayAsync(id, payload!, ct)); }
            catch (ArgumentException error) { return Results.BadRequest(new { error = error.Message }); }
        }).AllowAnonymous().DisableAntiforgery().RequireRateLimiting("lab-gateway");

        // The lab PC's self-check, sent about once a minute; the App Owner reads it on Lab Gateway Status.
        app.MapPost("/api/lab-gateway/health", async (HttpContext context, IDbContextFactory<HpmDbContext> factory,
            LabGatewayService service, HPM.Web.Security.HospitalLicenseService licenses, IWebHostEnvironment environment, CancellationToken ct) =>
        {
            var (id, denied) = await AuthorizeAsync(context, factory, licenses, environment, GatewayHealthReport.MaxBytes, ct);
            if (denied != null) return denied;
            var (body, tooLarge) = await ReadBodyAsync(context, GatewayHealthReport.MaxBytes, ct);
            if (tooLarge) return Results.StatusCode(413);
            GatewayHealthReport? report;
            try { report = System.Text.Json.JsonSerializer.Deserialize<GatewayHealthReport>(body, Json); }
            catch (System.Text.Json.JsonException) { return Results.BadRequest(new { error = "Invalid JSON." }); }
            if (report == null || !report.IsValid()) return Results.BadRequest(new { error = "Invalid health report or field length." });
            await service.SaveHealthAsync(id, report, context.Connection.RemoteIpAddress?.ToString(), ct);
            return Results.Ok(new { status = "Stored", serverTime = DateTimeOffset.UtcNow });
        }).AllowAnonymous().DisableAntiforgery().RequireRateLimiting("lab-gateway");

        // Order download: the analyzer read a tube barcode and asks which of its tests to run.
        app.MapPost("/api/lab-gateway/orders", async (HttpContext context, IDbContextFactory<HpmDbContext> factory,
            LabGatewayService service, HPM.Web.Security.HospitalLicenseService licenses, IWebHostEnvironment environment, CancellationToken ct) =>
        {
            var (id, denied) = await AuthorizeAsync(context, factory, licenses, environment, 4096, ct);
            if (denied != null) return denied;
            var (query, invalid) = await ReadJsonAsync<GatewayOrderQuery>(context, 4096, q => q.IsValid(), ct);
            return invalid ?? Results.Ok(await service.ResolveOrdersAsync(id, query!, ct));
        }).AllowAnonymous().DisableAntiforgery().RequireRateLimiting("lab-gateway");

        // The tubes waiting on one analyzer, kept on the lab PC so it can still answer while HPM is unreachable.
        app.MapPost("/api/lab-gateway/orders/worklist", async (HttpContext context, IDbContextFactory<HpmDbContext> factory,
            LabGatewayService service, HPM.Web.Security.HospitalLicenseService licenses, IWebHostEnvironment environment, CancellationToken ct) =>
        {
            var (id, denied) = await AuthorizeAsync(context, factory, licenses, environment, 4096, ct);
            if (denied != null) return denied;
            var (query, invalid) = await ReadJsonAsync<GatewayWorklistQuery>(context, 4096, q => q.IsValid(), ct);
            return invalid ?? Results.Ok(await service.WorklistAsync(id, query!, ct));
        }).AllowAnonymous().DisableAntiforgery().RequireRateLimiting("lab-gateway");
    }

    private static async Task<(T? Value, IResult? Invalid)> ReadJsonAsync<T>(HttpContext context, int maxBytes, Func<T, bool> isValid, CancellationToken ct) where T : class
    {
        var (body, tooLarge) = await ReadBodyAsync(context, maxBytes, ct);
        if (tooLarge) return (null, Results.StatusCode(413));
        T? value;
        try { value = System.Text.Json.JsonSerializer.Deserialize<T>(body, Json); }
        catch (System.Text.Json.JsonException) { return (null, Results.BadRequest(new { error = "Invalid JSON." })); }
        if (value == null || !isValid(value)) return (null, Results.BadRequest(new { error = "Invalid request or field length." }));
        return (value, null);
    }

    private static readonly System.Text.Json.JsonSerializerOptions Json = new(System.Text.Json.JsonSerializerDefaults.Web);

    // HTTPS, the lab PC's ID and token, and the Diagnostics licence: the same gate for results and health.
    private static async Task<(Guid Id, IResult? Denied)> AuthorizeAsync(HttpContext context, IDbContextFactory<HpmDbContext> factory,
        HPM.Web.Security.HospitalLicenseService licenses, IWebHostEnvironment environment, int maxBytes, CancellationToken ct)
    {
        if (!context.Request.IsHttps && !(environment.IsDevelopment() && context.Connection.RemoteIpAddress is { } peer && System.Net.IPAddress.IsLoopback(peer)))
            return (default, Results.Json(new { error = "HTTPS is required." }, statusCode: 400));
        if (context.Request.ContentLength > maxBytes) return (default, Results.StatusCode(413));
        if (!Guid.TryParse(context.Request.Headers["X-Gateway-Id"], out var id)) return (default, Results.Unauthorized());
        var auth = context.Request.Headers.Authorization.ToString();
        if (!auth.StartsWith("Bearer ", StringComparison.Ordinal)) return (default, Results.Unauthorized());
        await using var db = await factory.CreateDbContextAsync(ct);
        var client = await db.LabGatewayClients.AsNoTracking().SingleOrDefaultAsync(x => x.ID == id && x.Enabled, ct);
        if (client == null || !LabGatewayService.TokenMatches(auth[7..], client.TokenHash)) return (default, Results.Unauthorized());
        if (!(await licenses.EnabledModulesAsync(ct)).Contains(HPM.Web.Security.LicensedModules.Diagnostics)) return (default, Results.StatusCode(403));
        return (id, null);
    }

    // Bound chunked requests too; do not trust Content-Length alone.
    private static async Task<(byte[] Body, bool TooLarge)> ReadBodyAsync(HttpContext context, int maxBytes, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        var bytes = new byte[4096]; int count;
        while ((count = await context.Request.Body.ReadAsync(bytes, ct)) > 0)
        {
            if (buffer.Length + count > maxBytes) return ([], true);
            await buffer.WriteAsync(bytes.AsMemory(0, count), ct);
        }
        return (buffer.ToArray(), false);
    }
}
