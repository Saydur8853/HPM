using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using Hpm.LabIntegration;
using Xunit;
using TestCluster = PostgresTests.TestCluster;

namespace Asoftpro.LabGateway.Tests;

public sealed class HpmSyncTests
{
    [Fact]
    public void Astm_source_status_is_preserved_and_missing_status_is_not_invented_as_final()
    {
        var message = "H|\\^&\rP|1\rO|1|SMP-1250-32\rR|1|^^^TSH|1.22|uIU/mL|0.4 to 4.5|N||P||||20131228162937\rL|1|N\r";
        Assert.Equal("P", AstmParser.Parse(message).Results.Single().SourceStatus);
        Assert.Equal("", MindrayAstmParser.Parse(MindrayTests.BcMessage).Results.Single().SourceStatus);
        var preliminary = MindrayTests.BcMessage.Replace("H^^A^^^^\r", "H^^A^^^^||P\r");
        Assert.Equal("P", MindrayAstmParser.Parse(preliminary).Results.Single().SourceStatus);
    }
    [Theory]
    [InlineData("https://hpm.example.com", true)]
    [InlineData("https://hpm.example.com/hospital", true)]
    [InlineData("http://localhost:5123", true)]
    [InlineData("http://192.168.1.10", false)]
    [InlineData("https://user:secret@hpm.example.com", false)]
    [InlineData("https://hpm.example.com?token=secret", false)]
    [InlineData("file:///C:/hpm", false)]
    public void Only_secure_destinations_or_loopback_development_are_allowed(string url, bool valid)
    {
        var settings = Settings(url);
        if (valid) settings.Validate(); else Assert.Throws<ArgumentException>(settings.Validate);
    }

    [PostgresFact]
    public async Task Lost_ack_retries_same_event_and_restart_does_not_duplicate_delivery()
    {
        await using var cluster = await TestCluster.StartAsync(); cluster.Config.HpmSync = Settings();
        var store = new GatewayStore(cluster.Config, "BS240"); await store.InitializeAsync(); await store.SaveMessageAsync(MindrayTests.BsMessage, CancellationToken.None);
        var received = new Dictionary<Guid, GatewayResultRequest>(); var loseAck = true;
        using var http = new HttpClient(new Handler(async request =>
        {
            Assert.Equal(cluster.Config.HpmSync.Endpoint, request.RequestUri);
            Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
            Assert.Equal(cluster.Config.HpmSync.GatewayId.ToString(), request.Headers.GetValues("X-Gateway-Id").Single());
            var payload = (await request.Content!.ReadFromJsonAsync<GatewayResultRequest>())!;
            if (received.TryGetValue(payload.EventId, out var old)) Assert.Equal(old.Value, payload.Value);
            received[payload.EventId] = payload;
            if (loseAck) { loseAck = false; throw new HttpRequestException("Simulated loss after server commit"); }
            return Receipt(payload.EventId);
        }));
        await Assert.ThrowsAsync<HttpRequestException>(() => new HpmSyncWorker(cluster.Config, http).SyncOnceAsync());
        Assert.Equal(0L, (await store.QueryAsync("SELECT count(*) FROM hpm_sync_binding")).Rows[0][0]);
        Assert.Equal(0L, (await store.QueryAsync("SELECT count(*) FROM results WHERE hpm_sent_at IS NOT NULL")).Rows[0][0]);
        Assert.Equal(2, await new HpmSyncWorker(cluster.Config, http).SyncOnceAsync());
        Assert.Equal(0, await new HpmSyncWorker(cluster.Config, http).SyncOnceAsync());
        Assert.Equal(2, received.Count);
        Assert.Equal(1L, (await store.QueryAsync("SELECT count(*) FROM hpm_sync_binding")).Rows[0][0]);
        Assert.Equal(2L, (await store.QueryAsync("SELECT count(*) FROM results WHERE hpm_sent_at IS NOT NULL")).Rows[0][0]);
        await store.SaveMessageAsync(MindrayTests.BsMessage, CancellationToken.None);
        Assert.Equal(2L, (await store.QueryAsync("SELECT count(*) FROM results")).Rows[0][0]);
        cluster.Config.HpmSync.GatewayId = Guid.NewGuid();
        await Assert.ThrowsAsync<InvalidOperationException>(() => new HpmSyncWorker(cluster.Config, http).SyncOnceAsync());
    }

    [PostgresFact]
    public async Task Authentication_failure_is_retained_and_invalid_receipts_are_not_acknowledged()
    {
        await using var cluster = await TestCluster.StartAsync(); cluster.Config.HpmSync = Settings();
        var store = new GatewayStore(cluster.Config, "BS240"); await store.InitializeAsync(); await store.SaveMessageAsync(MindrayTests.BsMessage, CancellationToken.None);
        using (var http = new HttpClient(new Handler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)))))
            Assert.Equal(0, await new HpmSyncWorker(cluster.Config, http).SyncOnceAsync());
        Assert.Equal(0L, (await store.QueryAsync("SELECT count(*) FROM results WHERE hpm_sent_at IS NOT NULL OR sync_blocked")).Rows[0][0]);
        await store.QueryAsync("UPDATE results SET sync_next_at=now()");
        using (var http = new HttpClient(new Handler(_ => Task.FromResult(Receipt(Guid.NewGuid())))))
            Assert.Equal(0, await new HpmSyncWorker(cluster.Config, http).SyncOnceAsync());
        Assert.Equal(0L, (await store.QueryAsync("SELECT count(*) FROM results WHERE hpm_sent_at IS NOT NULL")).Rows[0][0]);
        await store.QueryAsync("UPDATE results SET sync_next_at=now()");
        using (var http = new HttpClient(new Handler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Conflict)))))
            Assert.Equal(0, await new HpmSyncWorker(cluster.Config, http).SyncOnceAsync());
        Assert.Equal(2L, (await store.QueryAsync("SELECT count(*) FROM results WHERE sync_blocked")).Rows[0][0]);
        Assert.Equal(2L, (await store.QueryAsync("SELECT count(*) FROM results")).Rows[0][0]);
    }

    [PostgresFact]
    public async Task Bc760_stores_both_ids_and_delivers_the_configured_tube_barcode()
    {
        await using var cluster = await TestCluster.StartAsync();
        cluster.Config.HpmSync = Settings();
        cluster.Config.SetDevice("BC760", new DeviceConnection { Port = 5001, UseInpOutpTubeBarcode = true });
        var store = new GatewayStore(cluster.Config, "BC760");
        await store.InitializeAsync();
        await store.SaveMessageAsync(MindrayTests.BcTubeMessage, CancellationToken.None);
        await store.SaveMessageAsync(MindrayTests.BcTubeMessage, CancellationToken.None);
        var row = (await store.QueryAsync("SELECT sample_id, inp_outp_id, hpm_sample_id FROM results")).Rows.Cast<System.Data.DataRow>().Single();
        Assert.Equal("2", row["sample_id"]);
        Assert.Equal("2612110001", row["inp_outp_id"]);
        Assert.Equal("2612110001", row["hpm_sample_id"]);
        var history = await store.ReadHistoryAsync("BC760", HistoryKind.Results, new(new("2612110001")));
        var visible = history.Rows.Rows.Cast<System.Data.DataRow>().Single();
        Assert.Equal("2", visible["Sample"]);
        Assert.Equal("2612110001", visible["Inp Outp ID"]);
        Assert.Equal("2612110001", visible["HPM match ID"]);

        cluster.Config.GetDevice("BC760").UseInpOutpTubeBarcode = false;
        using var http = new HttpClient(new Handler(async request =>
        {
            var payload = (await request.Content!.ReadFromJsonAsync<GatewayResultRequest>())!;
            Assert.Equal("2612110001", payload.SampleId);
            return Receipt(payload.EventId);
        }));
        Assert.Equal(1, await new HpmSyncWorker(cluster.Config, http).SyncOnceAsync());
    }

    // Gateway versions before 0.3.1 matched BC-760 results only by Sample ID, so their rows have no HPM match ID.
    private static Task SimulateRowStoredBeforeTubeBarcodeMatching(GatewayStore store) =>
        store.QueryAsync("UPDATE results SET hpm_sample_id=NULL");

    [PostgresFact]
    public async Task Resending_bc760_in_barcode_mode_keeps_the_old_event_and_queues_one_corrected_copy()
    {
        await using var cluster = await TestCluster.StartAsync();
        cluster.Config.HpmSync = Settings();
        var store = new GatewayStore(cluster.Config, "BC760");
        await store.InitializeAsync();
        await store.SaveMessageAsync(MindrayTests.BcTubeMessage, CancellationToken.None);
        await SimulateRowStoredBeforeTubeBarcodeMatching(store);
        var original = (Guid)(await store.QueryAsync("SELECT sync_event_id FROM results")).Rows[0][0];
        using (var unauthorized = new HttpClient(new Handler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)))))
            Assert.Equal(0, await new HpmSyncWorker(cluster.Config, unauthorized).SyncOnceAsync());
        await store.QueryAsync("UPDATE results SET sync_next_at=now()+interval '1 hour'");

        cluster.Config.SetDevice("BC760", new DeviceConnection { Port = 5001, UseInpOutpTubeBarcode = true });
        await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => store.SaveMessageAsync(MindrayTests.BcTubeMessage, CancellationToken.None)));

        var rows = (await store.QueryAsync("SELECT sample_id,hpm_sample_id,sync_event_id,sync_attempts FROM results ORDER BY id")).Rows;
        Assert.Equal(2, rows.Count);
        Assert.Equal("2", rows[0]["sample_id"]);
        Assert.Equal(DBNull.Value, rows[0]["hpm_sample_id"]);
        Assert.Equal(original, rows[0]["sync_event_id"]);
        Assert.Equal(1, rows[0]["sync_attempts"]);
        Assert.Equal("2", rows[1]["sample_id"]);
        Assert.Equal("2612110001", rows[1]["hpm_sample_id"]);
        Assert.NotEqual(original, rows[1]["sync_event_id"]);

        using var http = new HttpClient(new Handler(async request =>
        {
            var payload = (await request.Content!.ReadFromJsonAsync<GatewayResultRequest>())!;
            Assert.Equal("2612110001", payload.SampleId);
            Assert.Equal(rows[1]["sync_event_id"], payload.EventId);
            return Receipt(payload.EventId);
        }));
        Assert.Equal(1, await new HpmSyncWorker(cluster.Config, http).SyncOnceAsync());
    }

    [PostgresFact]
    public async Task Saved_bc760_message_can_be_queued_only_for_its_confirmed_tube_barcode()
    {
        await using var cluster = await TestCluster.StartAsync();
        var store = new GatewayStore(cluster.Config, "BC760");
        await store.InitializeAsync();
        await store.SaveMessageAsync(MindrayTests.BcTubeMessage, CancellationToken.None);
        await SimulateRowStoredBeforeTubeBarcodeMatching(store);
        var messageId = (long)(await store.QueryAsync("SELECT id FROM raw_messages")).Rows[0][0];

        await Assert.ThrowsAsync<InvalidOperationException>(() => store.QueueSavedBc760ForHpmAsync(messageId, "2612110002", CancellationToken.None));
        Assert.Equal(1L, (await store.QueryAsync("SELECT count(*) FROM results")).Rows[0][0]);
        Assert.True(await store.QueueSavedBc760ForHpmAsync(messageId, "2612110001", CancellationToken.None));
        Assert.False(await store.QueueSavedBc760ForHpmAsync(messageId, "2612110001", CancellationToken.None));

        var rows = (await store.QueryAsync("SELECT sample_id,hpm_sample_id FROM results ORDER BY id")).Rows;
        Assert.Equal(2, rows.Count);
        Assert.Equal(DBNull.Value, rows[0]["hpm_sample_id"]);
        Assert.Equal("2", rows[1]["sample_id"]);
        Assert.Equal("2612110001", rows[1]["hpm_sample_id"]);
    }

    [PostgresFact]
    public async Task Upgrade_recovers_bc760_history_ids_without_changing_delivery()
    {
        await using var cluster = await TestCluster.StartAsync();
        var store = new GatewayStore(cluster.Config, "BC760");
        await store.InitializeAsync();
        var message = MindrayTests.BcTubeMessage.Replace("L|1|N", "P|2\rO|1|3\rR|1|^WBC^^6690-2|14\rL|1|N");
        await store.SaveMessageAsync(message, CancellationToken.None);
        await store.QueryAsync("""
            UPDATE results SET inp_outp_id='',hpm_sample_id=NULL,hpm_sent_at=now() WHERE sample_id='2';
            DELETE FROM gateway_schema WHERE version=5;
            """);

        await store.InitializeAsync();
        await store.InitializeAsync();

        var history = await store.ReadHistoryAsync("BC760", HistoryKind.Results, new(new("2612110001")));
        var recovered = Assert.Single(history.Rows.Rows.Cast<System.Data.DataRow>());
        Assert.Equal("2", recovered["Sample"]);
        Assert.Equal("2612110001", recovered["Inp Outp ID"]);
        Assert.Equal("2", recovered["HPM match ID"]);
        var counts = await store.QueryAsync("SELECT count(*) FILTER (WHERE hpm_sent_at IS NOT NULL), count(*) FILTER (WHERE inp_outp_id='') FROM results");
        Assert.Equal(1L, counts.Rows[0][0]);
        Assert.Equal(1L, counts.Rows[0][1]);
    }

    private static HpmSyncSettings Settings(string url = "https://hpm.example.com/hospital") => new() { Enabled = true, BaseUrl = url, GatewayId = Guid.NewGuid(), ApiToken = new string('A', 64) };
    private static HttpResponseMessage Receipt(Guid id) => new(HttpStatusCode.OK) { Content = JsonContent.Create(new GatewayReceipt(id, "Stored")) };
    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request);
    }
}
