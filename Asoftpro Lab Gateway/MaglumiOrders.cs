using System.Globalization;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using Hpm.LabIntegration;

namespace Asoftpro.LabGateway;

/// <summary>A MAGLUMI host query: Q|1|&lt;specimen field&gt;||ALL||||||||O, sent when it reads a tube barcode.</summary>
/// <param name="Specimen">The specimen field exactly as sent (barcode^sample no^disk^position^diluent); the reply's O records echo it.</param>
/// <param name="SampleId">The tube barcode (ID mode), else the sample number (sample-number mode).</param>
public sealed record MaglumiQuery(string Specimen, string SampleId)
{
    public const int MaxSpecimenId = 22;

    public static MaglumiQuery? TryParse(string message)
    {
        var records = message.Replace("\r\n", "\r").Replace('\n', '\r').Split('\r', StringSplitOptions.RemoveEmptyEntries);
        var q = records.FirstOrDefault(r => r.StartsWith("Q|", StringComparison.Ordinal));
        if (q == null) return null;
        var f = q.Split('|');
        if (f.Length < 3) return null;
        var specimen = f[2].Trim();
        var parts = specimen.Split('^');
        var id = parts[0].Trim();
        if (id.Length == 0 && parts.Length > 1) id = parts[1].Trim();
        // The reply echoes the field: keep it to printable ASCII and away from the record and field separators.
        if (id.Length is 0 or > MaxSpecimenId || specimen.Length > 60 || specimen.Any(c => c is < ' ' or > '~' or '|' or '\\')) return null;
        return new(specimen, id);
    }
}

public static class MaglumiOrderReply
{
    /// <summary>The test selection message, as MAGLUMI's own host log shows it: one O record per test, records ended by CR.</summary>
    public static string Build(MaglumiQuery query, IReadOnlyList<string> assays, DateTime today)
    {
        var text = new StringBuilder();
        text.Append("H|\\^&||PSWD|Maglumi 1000|||||Lis||P|E1394-97|").Append(today.ToString("yyyyMMdd", CultureInfo.InvariantCulture)).Append('\r');
        text.Append("P|1\r");
        for (var i = 0; i < assays.Count; i++)
            text.Append("O|").Append(i + 1).Append('|').Append(query.Specimen).Append("||^^^").Append(assays[i]).Append("|R\r");
        text.Append("L|1|N\r");
        return text.ToString();
    }

    /// <summary>A code MAGLUMI can take back: at most 10 characters (Universal Test ID), none of the ASTM delimiters.</summary>
    public static bool UsableCode(string code) => code.Length is > 0 and <= 10 && code.All(c => c is >= ' ' and <= '~' and not '|' and not '\\' and not '^' and not '&');
}

public enum HostSendOutcome { Sent, NoOrdersSent, AnalyzerBusy, NoAnswer, Refused }

/// <summary>
/// Sends the host's answer over the analyzer connection, in the MAGLUMI legacy exchange: ENQ, STX, text, ETX, EOT,
/// each answered by ACK. With nothing to send it is ENQ then EOT, as the Host Interface Manual asks.
/// </summary>
public sealed class HostTransmitter(Func<Memory<byte>, CancellationToken, ValueTask<int>> read, Func<byte[], CancellationToken, Task> write)
{
    public static TimeSpan AckTimeout { get; set; } = TimeSpan.FromSeconds(10);
    private readonly Queue<byte> pending = new();

    /// <summary>Bytes read past the exchange (the analyzer started a transmission of its own): feed them to the receiving session.</summary>
    public byte[] Leftover => pending.ToArray();

    public async Task<HostSendOutcome> SendAsync(string? text, CancellationToken ct)
    {
        var first = await StepAsync([AstmSession.ENQ], AckTimeout, ct);
        if (first != AstmSession.ACK) return Failed(first);
        if (text == null)
        {
            await StepAsync([AstmSession.EOT], TimeSpan.FromSeconds(3), ct);
            return HostSendOutcome.NoOrdersSent;
        }
        var stx = await StepAsync([AstmSession.STX], AckTimeout, ct);
        if (stx != AstmSession.ACK) { await EndAsync(ct); return Failed(stx); }
        // MAGLUMI acknowledges the text once; a missing ACK is tolerated, the ETX answer decides.
        var body = await StepAsync(Encoding.Latin1.GetBytes(text), TimeSpan.FromSeconds(3), ct);
        if (body is AstmSession.NAK) { await EndAsync(ct); return HostSendOutcome.Refused; }
        var etx = await StepAsync([AstmSession.ETX], AckTimeout, ct);
        await StepAsync([AstmSession.EOT], TimeSpan.FromSeconds(3), ct);
        return etx == AstmSession.ACK ? HostSendOutcome.Sent : etx == AstmSession.NAK ? HostSendOutcome.Refused : HostSendOutcome.NoAnswer;
    }

    /// <summary>
    /// The standard ASTM exchange the BS-240 uses: ENQ, then each frame answered by ACK (a NAK resends the frame, up
    /// to six times), then EOT. <paramref name="orders"/> says whether the frames carry tests or only "nothing for it".
    /// </summary>
    public async Task<HostSendOutcome> SendFramesAsync(IReadOnlyList<byte[]> frames, bool orders, CancellationToken ct)
    {
        var first = await StepAsync([AstmSession.ENQ], AckTimeout, ct);
        if (first != AstmSession.ACK) return Failed(first);
        foreach (var frame in frames)
        {
            byte? answer = null;
            for (var attempt = 0; attempt < 6 && (answer = await StepAsync(frame, AckTimeout, ct)) == AstmSession.NAK; attempt++) { }
            if (answer != AstmSession.ACK)
            {
                await write([AstmSession.EOT], ct);
                return answer == AstmSession.NAK ? HostSendOutcome.Refused : answer == AstmSession.ENQ ? HostSendOutcome.AnalyzerBusy : HostSendOutcome.NoAnswer;
            }
        }
        // EOT is not answered: the next byte is the analyzer's own, for the receiving session.
        await write([AstmSession.EOT], ct);
        return orders ? HostSendOutcome.Sent : HostSendOutcome.NoOrdersSent;
    }

    // ASTM contention: the analyzer's ENQ wins; it stays queued so the receiving session answers it.
    private static HostSendOutcome Failed(byte? answer) =>
        answer == AstmSession.ENQ ? HostSendOutcome.AnalyzerBusy : answer == AstmSession.NAK ? HostSendOutcome.Refused : HostSendOutcome.NoAnswer;

    private async Task EndAsync(CancellationToken ct) => await StepAsync([AstmSession.EOT], TimeSpan.FromSeconds(3), ct);

    // Write, then wait for one answering byte; null when none came in time.
    private async Task<byte?> StepAsync(byte[] bytes, TimeSpan timeout, CancellationToken ct)
    {
        await write(bytes, ct);
        if (pending.Count == 0)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(timeout);
            var buffer = new byte[256];
            int count;
            try { count = await read(buffer, deadline.Token); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
            if (count == 0) throw new IOException("The analyzer closed the connection during the order reply.");
            for (var i = 0; i < count; i++) pending.Enqueue(buffer[i]);
        }
        // An analyzer ENQ (it wants to send) stays queued for the receiving session.
        return pending.Peek() == AstmSession.ENQ ? AstmSession.ENQ : pending.Dequeue();
    }
}

public sealed record OrderLookupResult(GatewayOrderAnswer? Answer, string Source, string Detail);

/// <summary>Asks HPM which tests a tube needs; when HPM is slow or unreachable, answers from the worklist kept on this PC.</summary>
public sealed class OrderLookup(GatewayConfig config, GatewayStore store)
{
    public static TimeSpan LiveTimeout { get; set; } = TimeSpan.FromSeconds(2.5);
    private static readonly Lazy<HttpClient> Http = new(() => HpmSyncWorker.CreateClient());
    private static readonly System.Text.Json.JsonSerializerOptions Json = new(System.Text.Json.JsonSerializerDefaults.Web);

    public bool Enabled => config.HpmSync.Enabled && config.HpmSync.CanReachHpm;

    public async Task<OrderLookupResult> FindAsync(string deviceId, string sampleId, CancellationToken ct)
    {
        if (!Enabled) return new(null, "Off", "HPM Sync is off, so the gateway cannot ask HPM for the tube's tests.");
        string failure;
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(LiveTimeout);
            var answer = await PostAsync<GatewayOrderAnswer>(config.HpmSync.OrdersEndpoint, new GatewayOrderQuery { DeviceId = deviceId, SampleId = sampleId }, deadline.Token);
            if (answer != null && answer.SampleId == sampleId) return new(answer, "HPM", answer.Detail);
            failure = "HPM sent an answer for another tube.";
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { failure = "HPM did not answer in time."; }
        catch (HttpRequestException error) { failure = error.StatusCode is { } code ? $"HPM returned HTTP {(int)code}." : "HPM could not be reached."; }
        catch (Exception error) when (error is System.Text.Json.JsonException or InvalidDataException) { failure = "HPM sent an answer the gateway cannot read."; }
        var cached = await store.CachedOrderAsync(sampleId, ct);
        return cached == null
            ? new(null, "None", failure + " The tube is not in the worklist kept on this PC either.")
            : new(new GatewayOrderAnswer { SampleId = sampleId, Status = GatewayOrderStatus.Orders, Assays = cached.Value.Assays }, "Worklist",
                $"{failure} Answered from the worklist kept on this PC (updated {cached.Value.RefreshedAt.ToLocalTime():HH:mm}).");
    }

    /// <summary>Keeps the worklist of tubes waiting on an analyzer (MAGLUMI 800, BS-240), every minute, for the moments HPM cannot be reached.</summary>
    public static async Task RunWorklistAsync(GatewayConfig config, string deviceId, CancellationToken ct)
    {
        var store = new GatewayStore(config, deviceId);
        var lookup = new OrderLookup(config, store);
        string? lastFailure = null;
        while (!ct.IsCancellationRequested)
        {
            if (lookup.Enabled)
                try
                {
                    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    deadline.CancelAfter(TimeSpan.FromSeconds(30));
                    var list = await lookup.PostAsync<GatewayWorklist>(config.HpmSync.WorklistEndpoint, new GatewayWorklistQuery { DeviceId = deviceId }, deadline.Token)
                        ?? throw new InvalidDataException("Empty worklist.");
                    await store.ReplaceOrderCacheAsync(list.Items.Where(i => i.Status == GatewayOrderStatus.Orders).Select(i => (i.SampleId, i.Assays.Where(code => OrderCodes.Usable(deviceId, code)).ToList()))
                        .Where(i => i.Item2.Count > 0).ToList(), ct);
                    if (lastFailure != null)
                        GatewayDiagnostics.Write("Info", deviceId, "Orders", "WORKLIST_BACK", "The worklist from HPM is updating again.", $"{list.Items.Count} tubes waiting.");
                    lastFailure = null;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
                catch (Exception error)
                {
                    var detail = error is HttpRequestException { StatusCode: { } code } ? $"HPM returned HTTP {(int)code}." : SafeError.Describe(error);
                    if (detail != lastFailure)
                        GatewayDiagnostics.Write("Warning", deviceId, "Orders", "WORKLIST_FAILED", "The worklist from HPM could not be updated.", detail,
                            "Tubes are still asked from HPM one by one; the kept worklist is only for when HPM cannot be reached. Check the HPM Sync tab.");
                    lastFailure = detail;
                }
            try { await Task.Delay(TimeSpan.FromMinutes(1), ct); } catch (OperationCanceledException) { return; }
        }
    }

    private async Task<T?> PostAsync<T>(Uri endpoint, object body, CancellationToken ct) where T : class
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.HpmSync.ApiToken);
        request.Headers.Add("X-Gateway-Id", config.HpmSync.GatewayId.ToString());
        request.Content = JsonContent.Create(body);
        using var response = await Http.Value.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode) throw new HttpRequestException($"HTTP {(int)response.StatusCode}", null, response.StatusCode);
        if (response.Content.Headers.ContentType?.MediaType != "application/json") throw new InvalidDataException("HPM did not answer with JSON.");
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var buffer = new MemoryStream(); var bytes = new byte[8192]; int count;
        while ((count = await stream.ReadAsync(bytes, ct)) > 0)
        {
            if (buffer.Length + count > 2 * 1024 * 1024) throw new InvalidDataException("HPM answer is too large.");
            await buffer.WriteAsync(bytes.AsMemory(0, count), ct);
        }
        return System.Text.Json.JsonSerializer.Deserialize<T>(buffer.ToArray(), Json);
    }
}
