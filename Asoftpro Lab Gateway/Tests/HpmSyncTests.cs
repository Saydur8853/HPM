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

    private static HpmSyncSettings Settings(string url = "https://hpm.example.com/hospital") => new() { Enabled = true, BaseUrl = url, GatewayId = Guid.NewGuid(), ApiToken = new string('A', 64) };
    private static HttpResponseMessage Receipt(Guid id) => new(HttpStatusCode.OK) { Content = JsonContent.Create(new GatewayReceipt(id, "Stored")) };
    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request);
    }
}
