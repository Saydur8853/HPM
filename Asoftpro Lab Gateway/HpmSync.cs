using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Hpm.LabIntegration;
using Npgsql;

namespace Asoftpro.LabGateway;

public sealed class HpmSyncSettings
{
    public bool Enabled { get; set; }
    public string BaseUrl { get; set; } = "";
    public Guid GatewayId { get; set; }
    public string ApiToken { get; set; } = "";
    public void Validate()
    {
        if (!Enabled) return;
        if (!SecureUrl(BaseUrl))
            throw new ArgumentException("Use an HTTPS HPM URL without credentials, query or fragment. HTTP is allowed only for local development.");
        if (!ValidCredentials)
            throw new ArgumentException("Enter the Gateway ID and 64-character API token from HPM Gateway Setup.");
    }

    private static bool SecureUrl(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) && string.IsNullOrEmpty(uri.UserInfo)
        && string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment)
        && (uri.Scheme == "https" || uri.Scheme == "http" && uri.IsLoopback);

    private bool ValidCredentials => GatewayId != Guid.Empty && ApiToken.Length == 64 && ApiToken.All(Uri.IsHexDigit);

    /// <summary>URL, Gateway ID and token are set: the health report can reach HPM even while sending results is off.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool CanReachHpm => SecureUrl(BaseUrl) && ValidCredentials;
    [System.Text.Json.Serialization.JsonIgnore]
    public Uri Endpoint => new(BaseUrl.TrimEnd('/') + "/api/lab-gateway/results");
    [System.Text.Json.Serialization.JsonIgnore]
    public Uri HealthEndpoint => new(BaseUrl.TrimEnd('/') + "/api/lab-gateway/health");
    [System.Text.Json.Serialization.JsonIgnore]
    public Uri OrdersEndpoint => new(BaseUrl.TrimEnd('/') + "/api/lab-gateway/orders");
    [System.Text.Json.Serialization.JsonIgnore]
    public Uri WorklistEndpoint => new(BaseUrl.TrimEnd('/') + "/api/lab-gateway/orders/worklist");
}

public sealed class HpmSyncWorker(GatewayConfig config, HttpClient http)
{
    public static HttpClient CreateClient() => new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(20) };

    public static async Task RunAsync(GatewayConfig config, CancellationToken ct)
    {
        if (!config.HpmSync.Enabled)
        {
            GatewayDiagnostics.Write("Warning", "Gateway", "HPM Sync", "SYNC_DISABLED", "HPM Sync is off: analyzer results stay on this PC.",
                "", "Open the HPM Sync tab, enter the HPM URL, Gateway ID and token, tick Enabled and save.");
            return;
        }
        using var http = CreateClient(); var worker = new HpmSyncWorker(config, http);
        while (!ct.IsCancellationRequested)
        {
            try { await worker.SyncOnceAsync(ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (InvalidOperationException error)
            {
                GatewayDiagnostics.Error("Gateway", "HPM Sync", "SYNC_CONFIGURATION", error, "Check HPM Sync settings and the original destination binding. Pending results are retained.");
                try { await worker.StateAsync(error.Message, ct); } catch { }
            }
            catch (Exception error)
            {
                GatewayDiagnostics.Error("Gateway", "HPM Sync", "SYNC_FAILED", error, "Check HPM URL, access token, network and PostgreSQL. Unsent results are retained for retry.");
                // Do not put request bodies, API credentials, or remote HTML into logs/status.
                try { await worker.StateAsync("HPM sync unavailable. Check network, server and database; unsent results are retained.", ct); } catch { }
            }
            try { await Task.Delay(TimeSpan.FromSeconds(10), ct); } catch (OperationCanceledException) { return; }
        }
    }

    public async Task<int> SyncOnceAsync(CancellationToken ct = default)
    {
        if (!config.HpmSync.Enabled) return 0;
        config.HpmSync.Validate();
        await using var db = new NpgsqlConnection(config.ConnectionString); await db.OpenAsync(ct);
        // A copied/reconfigured lab PC must not silently send its backlog to a different hospital.
        var destination = config.HpmSync.Endpoint.AbsoluteUri;
        await using (var binding = new NpgsqlCommand("SELECT gateway_id,endpoint FROM hpm_sync_binding WHERE id=1", db))
        await using (var reader = await binding.ExecuteReaderAsync(ct))
        {
            if (await reader.ReadAsync(ct) && (reader.GetGuid(0) != config.HpmSync.GatewayId || reader.GetString(1) != destination))
                throw new InvalidOperationException("This database is bound to a different HPM gateway or URL. Keep the original destination; use a new gateway database for another hospital.");
        }
        var pending = new List<(long Id, GatewayResultRequest Request, int Attempts)>();
        await using (var query = new NpgsqlCommand("SELECT id,sync_event_id,device_id,COALESCE(hpm_sample_id,sample_id),test_code,result_value,unit,reference_range,flag,completed_at_raw,source_status,sync_attempts FROM results WHERE hpm_sent_at IS NULL AND NOT sync_blocked AND sync_next_at<=now() ORDER BY id LIMIT 50", db))
        await using (var r = await query.ExecuteReaderAsync(ct))
        {
            while (await r.ReadAsync(ct)) pending.Add((r.GetInt64(0), new GatewayResultRequest
            {
                EventId = r.GetGuid(1), DeviceId = r.GetString(2), SampleId = r.GetString(3), TestCode = r.GetString(4), Value = r.GetString(5),
                Unit = r.GetString(6), ReferenceRange = r.GetString(7), Flag = r.GetString(8), CompletedAtRaw = r.GetString(9), SourceStatus = r.GetString(10)
            }, r.GetInt32(11)));
        }
        var sent = 0;
        foreach (var item in pending)
        {
            var valid = item.Request.IsValid();
            bool stored = false, blocked = !valid;
            var detail = "Result exceeds the HPM API field limits or has an empty value; review the raw message.";
            if (valid)
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
                deadline.CancelAfter(TimeSpan.FromSeconds(20));
                var sendToken = deadline.Token;
                using var request = new HttpRequestMessage(HttpMethod.Post, config.HpmSync.Endpoint);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.HpmSync.ApiToken);
                request.Headers.Add("X-Gateway-Id", config.HpmSync.GatewayId.ToString());
                request.Content = JsonContent.Create(item.Request);
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, sendToken);
                detail = $"HPM returned HTTP {(int)response.StatusCode}. Check HPM URL, access token and server status.";
                blocked = response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Conflict or HttpStatusCode.RequestEntityTooLarge;
                if (response.IsSuccessStatusCode)
                {
                    // Mark delivered only after a matching durable receipt, never on HTML/login/redirect success.
                    await using var body = await response.Content.ReadAsStreamAsync(sendToken);
                    using var buffer = new MemoryStream(); var bytes = new byte[1024]; int count;
                    while ((count = await body.ReadAsync(bytes, sendToken)) > 0)
                    {
                        if (buffer.Length + count > 4096) throw new InvalidDataException("Invalid HPM receipt.");
                        await buffer.WriteAsync(bytes.AsMemory(0, count), sendToken);
                    }
                    var receipt = System.Text.Json.JsonSerializer.Deserialize<GatewayReceipt>(buffer.ToArray(), new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
                    stored = receipt?.EventId == item.Request.EventId && receipt.Status == "Stored";
                    detail = stored ? "Stored in HPM inbox; clinical verification is still required." : "HPM returned an invalid receipt. Result retained for retry.";
                }
            }
            if (stored)
            {
                // A mistyped URL/token must remain editable before the first successful receipt.
                await using var bind = new NpgsqlCommand("INSERT INTO hpm_sync_binding(id,gateway_id,endpoint) VALUES(1,@gateway,@endpoint) ON CONFLICT DO NOTHING", db);
                bind.Parameters.AddWithValue("gateway", config.HpmSync.GatewayId); bind.Parameters.AddWithValue("endpoint", destination);
                await bind.ExecuteNonQueryAsync(ct);
            }
            await using var update = new NpgsqlCommand("""
                UPDATE results SET hpm_sent_at=CASE WHEN @sent THEN now() ELSE NULL END,
                  sync_blocked=@blocked,sync_attempts=sync_attempts+1,sync_next_at=now()+make_interval(secs=>@delay),
                  sync_detail=@detail,status=CASE WHEN @sent THEN 'Sent to HPM inbox' WHEN @blocked THEN 'HPM sync needs review' ELSE 'HPM retry pending' END WHERE id=@id
                """, db);
            update.Parameters.AddWithValue("sent", stored); update.Parameters.AddWithValue("blocked", blocked);
            update.Parameters.AddWithValue("delay", Math.Min(1800, 10 * (1 << Math.Min(item.Attempts, 7))));
            update.Parameters.AddWithValue("detail", detail); update.Parameters.AddWithValue("id", item.Id); await update.ExecuteNonQueryAsync(ct);
            await StateAsync(detail, ct);
            if (!stored)
                GatewayDiagnostics.Write(blocked ? "Error" : "Warning", item.Request.DeviceId, "HPM Sync", "DELIVERY_FAILED",
                    blocked ? "HPM delivery needs review." : "HPM delivery pending retry.", detail,
                    "Open HPM Sync for pending/review details. Check HPM credentials, response status and mapping; do not delete the pending result.");
            if (stored) sent++;
            if (!stored && !blocked) break; // Do not hammer the server on authentication/rate-limit/server failures.
        }
        if (pending.Count == 0) await StateAsync("Sync is running. Results already sent are awaiting review in HPM; check pending/review counts below.", ct);
        return sent;
    }

    private async Task StateAsync(string detail, CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(config.ConnectionString); await db.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("INSERT INTO hpm_sync_state(id,detail,updated_at) VALUES(1,@detail,now()) ON CONFLICT(id) DO UPDATE SET detail=excluded.detail,updated_at=now()", db);
        cmd.Parameters.AddWithValue("detail", detail); await cmd.ExecuteNonQueryAsync(ct);
    }
}
