using System.Net;
using System.Net.Sockets;
using System.Text;
using Asoftpro.LabGateway;
using Xunit;

// Order download (host query), checked against the exchange in MAGLUMI's own host log
// (GOOD_HEALTH/Maglumi LIS Connection Reference Material) and its Host Interface Manual.
public class MaglumiOrderTests
{
    private const byte ENQ = 5, ACK = 6, STX = 2, ETX = 3, EOT = 4, NAK = 21;
    private const string IdQuery = "H|\\^&||PSWD|Maglumi User|||||Lis||P|E1394-97|20261222\rQ|1|1000000030^^0^1^N||ALL||||||||O\rL|1|N\r";

    [Fact]
    public void Query_gives_the_tube_barcode_or_the_sample_number_and_keeps_the_field_to_echo()
    {
        var id = MaglumiQuery.TryParse(IdQuery)!;
        Assert.Equal("1000000030", id.SampleId);
        Assert.Equal("1000000030^^0^1^N", id.Specimen);
        var number = MaglumiQuery.TryParse("H|\\^&||PSWD|Maglumi User|||||Lis||P|E1394-97|20120613\rQ|1|^1||ALL||||||||O\rL|1|N\r")!;
        Assert.Equal("1", number.SampleId);
        Assert.Equal("^1", number.Specimen);
        Assert.Null(MaglumiQuery.TryParse("H|\\^&\rQ|1|||ALL||||||||O\rL|1|N\r"));
        Assert.Null(MaglumiQuery.TryParse("H|\\^&\rP|1\rO|1|146||^^^TSH\rL|1|N\r"));
        Assert.Null(MaglumiQuery.TryParse("H|\\^&\rQ|1|12345678901234567890123||ALL\rL|1|N\r")); // over 22 characters
    }

    [Fact]
    public void Reply_has_one_order_record_per_test_as_in_the_host_log()
    {
        var reply = MaglumiOrderReply.Build(new MaglumiQuery("1", "1"), ["Anti-TPO", "B2-MG"], new DateTime(2010, 3, 19));
        Assert.Equal("H|\\^&||PSWD|Maglumi 1000|||||Lis||P|E1394-97|20100319\rP|1\rO|1|1||^^^Anti-TPO|R\rO|2|1||^^^B2-MG|R\rL|1|N\r", reply);
        var byId = MaglumiOrderReply.Build(MaglumiQuery.TryParse(IdQuery)!, ["TSH", "FT4"], new DateTime(2026, 12, 22));
        Assert.Contains("\rO|1|1000000030^^0^1^N||^^^TSH|R\rO|2|1000000030^^0^1^N||^^^FT4|R\r", byId);
        Assert.False(MaglumiOrderReply.UsableCode("TSH-THIRDGEN"));
        Assert.False(MaglumiOrderReply.UsableCode("T|SH"));
        Assert.True(MaglumiOrderReply.UsableCode("TSH II"));
    }

    [Fact]
    public async Task Tests_go_ENQ_STX_text_ETX_EOT_each_answered_by_ACK()
    {
        await using var pair = await Pair.OpenAsync();
        var analyzer = pair.AnswerAsync(ACK, ACK, ACK, ACK, ACK);
        var text = MaglumiOrderReply.Build(new MaglumiQuery("1", "1"), ["TSH", "FT4"], DateTime.Today);
        var host = new HostTransmitter((m, t) => pair.Host.ReadAsync(m, t), async (b, t) => await pair.Host.WriteAsync(b, t));
        Assert.Equal(HostSendOutcome.Sent, await host.SendAsync(text, pair.Token));
        var seen = await analyzer;
        Assert.Equal([ENQ, STX, .. Encoding.Latin1.GetBytes(text), ETX, EOT], seen);
        Assert.Empty(host.Leftover);
    }

    [Fact]
    public async Task Nothing_to_run_is_ENQ_then_EOT()
    {
        await using var pair = await Pair.OpenAsync();
        var analyzer = pair.AnswerAsync(ACK, ACK);
        var host = new HostTransmitter((m, t) => pair.Host.ReadAsync(m, t), async (b, t) => await pair.Host.WriteAsync(b, t));
        Assert.Equal(HostSendOutcome.NoOrdersSent, await host.SendAsync(null, pair.Token));
        Assert.Equal(new byte[] { ENQ, EOT }, await analyzer);
    }

    [Fact]
    public async Task Analyzer_that_starts_sending_wins_and_its_ENQ_is_kept_for_the_receiver()
    {
        await using var pair = await Pair.OpenAsync();
        var analyzer = pair.AnswerAsync(ENQ);
        var host = new HostTransmitter((m, t) => pair.Host.ReadAsync(m, t), async (b, t) => await pair.Host.WriteAsync(b, t));
        Assert.Equal(HostSendOutcome.AnalyzerBusy, await host.SendAsync("H|\\^&\rL|1|N\r", pair.Token));
        Assert.Equal(new byte[] { ENQ }, host.Leftover);
        Assert.Equal(new byte[] { ENQ }, await analyzer);
    }

    [Fact]
    public async Task Refused_text_ends_the_exchange()
    {
        await using var pair = await Pair.OpenAsync();
        var analyzer = pair.AnswerAsync(ACK, ACK, ACK, NAK, ACK);
        var host = new HostTransmitter((m, t) => pair.Host.ReadAsync(m, t), async (b, t) => await pair.Host.WriteAsync(b, t));
        Assert.Equal(HostSendOutcome.Refused, await host.SendAsync("H|\\^&\rL|1|N\r", pair.Token));
        Assert.Equal(EOT, (await analyzer)[^1]);
    }

    [Fact]
    public async Task Late_ACK_outside_a_frame_is_not_answered_with_NAK()
    {
        var replies = new List<byte>();
        var session = new AstmSession(false, (_, _) => Task.CompletedTask, (b, _) => { replies.Add(b); return Task.CompletedTask; });
        await session.FeedAsync(new byte[] { ACK });
        Assert.Empty(replies);
    }

    [PostgresFact]
    public async Task Analyzer_query_is_answered_from_HPM_and_from_the_kept_worklist_when_HPM_is_away()
    {
        await using var cluster = await PostgresTests.TestCluster.StartAsync();
        using var hpm = new FakeHpm("""{"sampleId":"1000000030","status":"Orders","assays":["TSH","FT4","TOO-LONG-CODE"],"detail":""}""");
        cluster.Config.HpmSync = new HpmSyncSettings { Enabled = true, BaseUrl = hpm.Url, GatewayId = Guid.NewGuid(), ApiToken = new string('A', 64) };
        var store = new GatewayStore(cluster.Config); await store.InitializeAsync();
        using var stop = new CancellationTokenSource();
        var server = ReceiverService.RunListenerAsync(cluster.Config, store, stop.Token);
        try
        {
            var text = await QueryAsync(cluster.Config.DevicePort);
            Assert.Contains("\rO|1|1000000030^^0^1^N||^^^TSH|R\rO|2|1000000030^^0^1^N||^^^FT4|R\rL|1|N\r", text);
            Assert.DoesNotContain("TOO-LONG", text);
            Assert.Contains("\"sampleId\":\"1000000030\"", hpm.LastBody);
            Assert.Contains("\"deviceId\":\"MAGLUMI800\"", hpm.LastBody);

            // HPM away: the tube is in the worklist kept on this PC.
            hpm.Dispose();
            await store.ReplaceOrderCacheAsync([("1000000030", ["TSH"])], CancellationToken.None);
            Assert.Contains("\rO|1|1000000030^^0^1^N||^^^TSH|R\rL|1|N\r", await QueryAsync(cluster.Config.DevicePort));
            // Not in the worklist either: ENQ, EOT.
            await store.ReplaceOrderCacheAsync([], CancellationToken.None);
            Assert.Null(await QueryAsync(cluster.Config.DevicePort));

            // The audit row is written just after the analyzer's last ACK.
            System.Data.DataTable log;
            var until = DateTime.UtcNow.AddSeconds(5);
            while ((log = await store.QueryAsync("SELECT source, assays, outcome FROM order_queries ORDER BY id")).Rows.Count < 3 && DateTime.UtcNow < until) await Task.Delay(100);
            Assert.Equal(["HPM", "Worklist", "None"], log.Rows.Cast<System.Data.DataRow>().Select(r => (string)r[0]));
            Assert.Equal("TSH, FT4", log.Rows[0][1]);
            Assert.Equal("NoOrdersSent", log.Rows[2][2]);
        }
        finally
        {
            stop.Cancel();
            try { await server; } catch (OperationCanceledException) { }
        }
    }

    // Plays MAGLUMI: sends the query as in its host log, then takes the host's reply; null when the host sent ENQ, EOT.
    private static async Task<string?> QueryAsync(int port)
    {
        using var client = new TcpClient(); await client.ConnectAsync(IPAddress.Loopback, port);
        await using var stream = client.GetStream();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20)); var ct = deadline.Token;
        async Task Expect(byte b) { var one = new byte[1]; Assert.Equal(1, await stream.ReadAsync(one, ct)); Assert.Equal(b, one[0]); }
        await stream.WriteAsync(new[] { ENQ }, ct); await Expect(ACK);
        await stream.WriteAsync(new[] { STX }, ct); await Expect(ACK);
        await stream.WriteAsync(Encoding.ASCII.GetBytes(IdQuery), ct);
        await stream.WriteAsync(new[] { ETX }, ct); await Expect(ACK);
        await stream.WriteAsync(new[] { EOT }, ct); await Expect(ACK);
        await Expect(ENQ); await stream.WriteAsync(new[] { ACK }, ct);
        var first = new byte[1]; Assert.Equal(1, await stream.ReadAsync(first, ct));
        if (first[0] == EOT) { await stream.WriteAsync(new[] { ACK }, ct); return null; }
        Assert.Equal(STX, first[0]); await stream.WriteAsync(new[] { ACK }, ct);
        var text = new StringBuilder();
        while (!text.ToString().EndsWith("L|1|N\r", StringComparison.Ordinal))
        { var b = new byte[1]; Assert.Equal(1, await stream.ReadAsync(b, ct)); text.Append((char)b[0]); }
        await stream.WriteAsync(new[] { ACK }, ct);
        await Expect(ETX); await stream.WriteAsync(new[] { ACK }, ct);
        await Expect(EOT); await stream.WriteAsync(new[] { ACK }, ct);
        return text.ToString();
    }

    /// <summary>A loopback stand-in for HPM's order endpoint: answers every POST with the given JSON.</summary>
    internal sealed class FakeHpm : IDisposable
    {
        private readonly TcpListener listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource stop = new();
        public string LastBody { get; private set; } = "";
        public string Url => $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/hospital";
        public FakeHpm(string json) { listener.Start(); _ = ServeAsync(json); }

        private async Task ServeAsync(string json)
        {
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    using var client = await listener.AcceptTcpClientAsync(stop.Token);
                    await using var stream = client.GetStream();
                    var request = new List<byte>(); var buffer = new byte[4096];
                    int headerEnd;
                    while ((headerEnd = Encoding.ASCII.GetString(request.ToArray()).IndexOf("\r\n\r\n", StringComparison.Ordinal)) < 0)
                    { var n = await stream.ReadAsync(buffer, stop.Token); if (n == 0) break; request.AddRange(buffer.AsSpan(0, n).ToArray()); }
                    // The gateway's JSON goes chunked (no Content-Length): read to the last chunk and join the chunks.
                    while (!Encoding.ASCII.GetString(request.ToArray()).EndsWith("\r\n0\r\n\r\n", StringComparison.Ordinal))
                    { var n = await stream.ReadAsync(buffer, stop.Token); if (n == 0) break; request.AddRange(buffer.AsSpan(0, n).ToArray()); }
                    var rest = Encoding.UTF8.GetString(request.ToArray(), headerEnd + 4, request.Count - headerEnd - 4);
                    var joined = new StringBuilder();
                    while (rest.Length > 0)
                    {
                        var line = rest.IndexOf("\r\n", StringComparison.Ordinal);
                        var size = Convert.ToInt32(rest[..line], 16);
                        if (size == 0) break;
                        joined.Append(rest.AsSpan(line + 2, size)); rest = rest[(line + 2 + size + 2)..];
                    }
                    LastBody = joined.ToString();
                    var body = Encoding.UTF8.GetBytes(json);
                    await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n"), stop.Token);
                    await stream.WriteAsync(body, stop.Token);
                }
            }
            catch (Exception) when (stop.IsCancellationRequested) { }
        }

        public void Dispose() { stop.Cancel(); listener.Stop(); }
    }

    /// <summary>The gateway's end and a scripted analyzer end of one loopback TCP connection.</summary>
    internal sealed class Pair : IAsyncDisposable
    {
        private readonly TcpListener listener; private readonly TcpClient hostClient, analyzerClient;
        private readonly CancellationTokenSource deadline = new(TimeSpan.FromSeconds(20));
        public NetworkStream Host => hostClient.GetStream();
        public NetworkStream Analyzer => analyzerClient.GetStream();
        public CancellationToken Token => deadline.Token;
        private Pair(TcpListener l, TcpClient h, TcpClient a) => (listener, hostClient, analyzerClient) = (l, h, a);

        public static async Task<Pair> OpenAsync()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start();
            var analyzer = new TcpClient();
            var accept = listener.AcceptTcpClientAsync();
            await analyzer.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
            return new(listener, await accept, analyzer);
        }

        /// <summary>Plays the analyzer: after each control byte (or the text before ETX) from the host, writes the next answer.</summary>
        public async Task<byte[]> AnswerAsync(params byte[] answers)
        {
            await Task.Yield();
            var seen = new List<byte>(); var buffer = new byte[4096]; var next = 0; var inText = false;
            while (next < answers.Length)
            {
                var count = await Analyzer.ReadAsync(buffer, Token);
                if (count == 0) break;
                foreach (var b in buffer.AsSpan(0, count).ToArray())
                {
                    seen.Add(b);
                    var control = b is ENQ or STX or ETX or EOT;
                    if (b == STX) inText = true;
                    if (control || (inText && b == '\r' && Last(seen, "L|1|N\r")))
                    {
                        if (b == ETX) inText = false;
                        await Analyzer.WriteAsync(new[] { answers[next++] }, Token);
                        if (next == answers.Length) break;
                    }
                }
            }
            return seen.ToArray();
        }

        private static bool Last(List<byte> seen, string tail) =>
            seen.Count >= tail.Length && Encoding.Latin1.GetString(seen.GetRange(seen.Count - tail.Length, tail.Length).ToArray()) == tail;

        public ValueTask DisposeAsync()
        {
            hostClient.Dispose(); analyzerClient.Dispose(); listener.Stop(); deadline.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
