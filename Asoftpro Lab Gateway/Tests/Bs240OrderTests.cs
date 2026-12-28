using System.Net;
using System.Net.Sockets;
using System.Text;
using Asoftpro.LabGateway;
using Xunit;

// BS-240 order download (host query), checked against the ASTM part of the Mindray LIS interface manual
// (artifacts/Lis Interface Manual Mindray BS-430.txt, sections 2.2.3 record Q and 2.3.2–2.3.3).
public class Bs240OrderTests
{
    private const byte ENQ = 5, ACK = 6, STX = 2, ETX = 3, EOT = 4, NAK = 21, ETB = 23;
    private const string Creatinine = "Creatinine (Sarcosine Oxidase Method)", Alt = "Alanine Aminotransferase";
    // The manual's query, with an HPM tube barcode in place of SAMPLE123.
    private const string Query = "H|\\^&|||BS-XXX^01.03.07.03^123456|||||||RQ|1394-97|20261227102501\rQ|1|^1000000032||||||||||O\rL|1|N\r";

    [Fact]
    public void Query_gives_the_tube_barcode_and_a_cancel_is_recognised()
    {
        var query = Bs240Query.TryParse(Query)!;
        Assert.Equal("1000000032", query.SampleId);
        Assert.False(query.Cancel);
        Assert.True(Bs240Query.TryParse(Query.Replace("||||||||||O\r", "||||||||||A\r"))!.Cancel);
        // Asked by sample number (Q-3 empty, Q-4 the sample ID): no barcode for HPM.
        Assert.Equal("", Bs240Query.TryParse("H|\\^&\rQ|1||12|12|||||||||O\rL|1|N\r")!.SampleId);
        Assert.Equal("", Bs240Query.TryParse("H|\\^&\rQ|1|^" + new string('1', 30) + "||||||||||O\rL|1|N\r")!.SampleId); // over 29
        Assert.Null(Bs240Query.TryParse("H|\\^&\rP|1\rO|1|2^^|123|^ALT^^|R\rL|1|N\r"));
    }

    [Fact]
    public void Reply_is_the_manuals_return_inquired_sample_with_every_field_written()
    {
        var records = Bs240OrderReply.Build("1000000032", [Creatinine, Alt], new DateTime(2026, 12, 27, 10, 30, 5));
        Assert.Equal(4, records.Count);
        Assert.Equal("H|\\^&|||Asoftpro^^|||||||SA|1394-97|20261227103005", records[0]);
        var patient = records[1].Split('|');
        Assert.Equal(35, patient.Length); Assert.Equal(["P", "1"], patient[..2]); Assert.All(patient[2..], f => Assert.Equal("", f)); // no patient details
        var order = records[2].Split('|');
        Assert.Equal(31, order.Length);
        Assert.Equal("1", order[1]);
        Assert.Equal("", order[2]);                       // O-3 sample ID: the analyzer keeps its own
        Assert.Equal("1000000032", order[3]);             // O-4 sample bar code
        Assert.Equal($"^{Creatinine}^^\\^{Alt}^^", order[4]); // O-5 no^name^dilution^repeat, repeated with \
        Assert.Equal("R", order[5]);
        Assert.Equal("Q", order[25]);                     // O-26 query response
        Assert.Equal("L|1|N", records[3]);
        Assert.Equal(["H|\\^&|||Asoftpro^^|||||||QA|1394-97|20261227103005", "L|1|I"], Bs240OrderReply.NotFound(new DateTime(2026, 12, 27, 10, 30, 5)));
    }

    [Fact]
    public void Only_names_the_BS240_can_take_back_are_sent()
    {
        Assert.True(Bs240OrderReply.UsableCode(Creatinine));
        Assert.False(Bs240OrderReply.UsableCode(new string('X', 61)));
        Assert.False(Bs240OrderReply.UsableCode("ALT^2"));
        Assert.False(Bs240OrderReply.UsableCode("A|T"));
        Assert.True(OrderCodes.Usable("BS240", Creatinine));
        Assert.False(OrderCodes.Usable("MAGLUMI800", Creatinine)); // MAGLUMI keeps 10 characters
    }

    [Fact]
    public async Task Frames_carry_standard_checksums_and_the_gateways_own_receiver_reads_them_back()
    {
        var records = Bs240OrderReply.Build("1000000032", Enumerable.Range(1, 30).Select(i => $"{Creatinine} {i}").ToList(), DateTime.Today);
        var frames = AstmFrames.Build(records);
        Assert.Equal(AstmTests.Frame('1', records[0] + "\r", ETX), frames[0]);
        Assert.True(frames.Count > records.Count);                   // the long O record continues in ETB frames
        Assert.Contains(frames, f => f[^5] == ETB);
        Assert.Equal("1234567", Encoding.ASCII.GetString(frames.Take(7).Select(f => f[1]).ToArray()));
        Assert.Equal((byte)'0', frames[7][1]);                       // frame numbers wrap 7 → 0
        Assert.All(frames, f => Assert.True(f.Length - 7 <= AstmFrames.MaxText)); // STX, FN, text, ETB/ETX, 2 checksum, CR LF

        var saved = new List<string>(); var replies = new List<byte>();
        var session = new AstmSession(true, (m, _) => { saved.Add(m); return Task.CompletedTask; }, (b, _) => { replies.Add(b); return Task.CompletedTask; });
        await session.FeedAsync(new[] { ENQ });
        foreach (var frame in frames) await session.FeedAsync(frame);
        await session.FeedAsync(new[] { EOT });
        Assert.Equal(string.Join("\r", records) + "\r", Assert.Single(saved));
        Assert.All(replies, b => Assert.Equal(ACK, b));
        Assert.True(session.Idle);
    }

    [Fact]
    public async Task Tests_go_ENQ_then_each_frame_answered_by_ACK_then_EOT_and_a_NAK_resends_the_frame()
    {
        await using var pair = await MaglumiOrderTests.Pair.OpenAsync();
        var frames = AstmFrames.Build(Bs240OrderReply.Build("1000000032", [Alt], DateTime.Today));
        var analyzer = PlayAnalyzerAsync(pair, nakFrames: 1);
        var host = new HostTransmitter((m, t) => pair.Host.ReadAsync(m, t), async (b, t) => await pair.Host.WriteAsync(b, t));
        Assert.Equal(HostSendOutcome.Sent, await host.SendFramesAsync(frames, true, pair.Token));
        var seen = await analyzer;
        Assert.Equal([frames[0], frames[0], .. frames.Skip(1)], seen.Frames); // first frame NAKed once, then sent again
        Assert.True(seen.Eot);
        Assert.Empty(host.Leftover);
    }

    [Fact]
    public async Task Nothing_for_the_tube_is_a_QA_answer_ended_with_I()
    {
        await using var pair = await MaglumiOrderTests.Pair.OpenAsync();
        var analyzer = PlayAnalyzerAsync(pair);
        var host = new HostTransmitter((m, t) => pair.Host.ReadAsync(m, t), async (b, t) => await pair.Host.WriteAsync(b, t));
        Assert.Equal(HostSendOutcome.NoOrdersSent, await host.SendFramesAsync(AstmFrames.Build(Bs240OrderReply.NotFound(DateTime.Today)), false, pair.Token));
        var seen = await analyzer;
        Assert.Equal(2, seen.Frames.Count);
        Assert.Contains("L|1|I\r", Encoding.ASCII.GetString(seen.Frames[1]));
    }

    [Fact]
    public async Task Analyzer_that_starts_sending_wins_and_its_ENQ_is_kept()
    {
        await using var pair = await MaglumiOrderTests.Pair.OpenAsync();
        var analyzer = pair.AnswerAsync(ENQ);
        var host = new HostTransmitter((m, t) => pair.Host.ReadAsync(m, t), async (b, t) => await pair.Host.WriteAsync(b, t));
        Assert.Equal(HostSendOutcome.AnalyzerBusy, await host.SendFramesAsync(AstmFrames.Build(Bs240OrderReply.NotFound(DateTime.Today)), false, pair.Token));
        Assert.Equal(new byte[] { ENQ }, host.Leftover);
        await analyzer;
    }

    [PostgresFact]
    public async Task BS240_query_is_answered_after_its_EOT_from_HPM_and_from_the_kept_worklist()
    {
        await using var cluster = await PostgresTests.TestCluster.StartAsync();
        using var hpm = new MaglumiOrderTests.FakeHpm($$"""{"sampleId":"1000000032","status":"Orders","assays":["{{Creatinine}}","{{Alt}}","ALT^BAD"],"detail":""}""");
        cluster.Config.HpmSync = new HpmSyncSettings { Enabled = true, BaseUrl = hpm.Url, GatewayId = Guid.NewGuid(), ApiToken = new string('A', 64) };
        var store = new GatewayStore(cluster.Config, "BS240"); await store.InitializeAsync();
        var settings = new DeviceConnection { BindAddress = "127.0.0.1", DeviceAddress = "127.0.0.1", Port = PostgresTests.TestCluster.FreePort(), FrameMode = "StandardChecksum" };
        using var stop = new CancellationTokenSource();
        var server = ReceiverService.RunDeviceListenerAsync(settings, store, "BS240", stop.Token);
        try
        {
            // As the manual: ENQ, the query in one frame, EOT; then the host answers.
            var reply = await AskAsync(settings.Port, withEnq: true);
            Assert.Contains($"\rO|1||1000000032|^{Creatinine}^^\\^{Alt}^^|R|", reply);
            Assert.Contains("|SA|1394-97|", reply);
            Assert.DoesNotContain("BAD", reply);
            Assert.Contains("\"deviceId\":\"BS240\"", hpm.LastBody);
            Assert.Contains("\"sampleId\":\"1000000032\"", hpm.LastBody);

            // HPM away: the kept worklist answers. The direct-STX profile of this BS-240 (no ENQ) is answered too.
            hpm.Dispose();
            await store.ReplaceOrderCacheAsync([("1000000032", [Alt])], CancellationToken.None);
            Assert.Contains($"|1000000032|^{Alt}^^|R|", await AskAsync(settings.Port, withEnq: false));
            // Not in the worklist either: QA ended with I.
            await store.ReplaceOrderCacheAsync([], CancellationToken.None);
            Assert.Contains("\rL|1|I\r", await AskAsync(settings.Port, withEnq: true));

            System.Data.DataTable log;
            var until = DateTime.UtcNow.AddSeconds(5);
            while ((log = await store.QueryAsync("SELECT source, assays, outcome FROM order_queries WHERE device_id='BS240' ORDER BY id")).Rows.Count < 3 && DateTime.UtcNow < until) await Task.Delay(100);
            Assert.Equal(["HPM", "Worklist", "None"], log.Rows.Cast<System.Data.DataRow>().Select(r => (string)r[0]));
            Assert.Equal($"{Creatinine}, {Alt}", log.Rows[0][1]);
            Assert.Equal(["Sent", "Sent", "NoOrdersSent"], log.Rows.Cast<System.Data.DataRow>().Select(r => (string)r[2]));
        }
        finally
        {
            stop.Cancel();
            try { await server; } catch (OperationCanceledException) { }
        }
    }

    // Plays the BS-240: sends the query, ends with EOT (a short pause first, as on a real line), then takes the host's frames.
    private static async Task<string> AskAsync(int port, bool withEnq)
    {
        using var client = new TcpClient(); await client.ConnectAsync(IPAddress.Loopback, port);
        await using var stream = client.GetStream();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20)); var ct = deadline.Token;
        async Task<byte> Next() { var one = new byte[1]; Assert.Equal(1, await stream.ReadAsync(one, ct)); return one[0]; }
        if (withEnq) { await stream.WriteAsync(new[] { ENQ }, ct); Assert.Equal(ACK, await Next()); }
        await stream.WriteAsync(AstmTests.Frame('1', Query, ETX), ct); Assert.Equal(ACK, await Next());
        await Task.Delay(300, ct);
        await stream.WriteAsync(new[] { EOT }, ct);
        Assert.Equal(ENQ, await Next()); await stream.WriteAsync(new[] { ACK }, ct);
        var text = new StringBuilder();
        while (true)
        {
            var b = await Next();
            if (b == EOT) return text.ToString();
            Assert.Equal(STX, b);
            var frame = new List<byte> { b };
            while ((b = await Next()) != 10) frame.Add(b);
            frame.Add(10);
            var body = frame.ToArray();
            text.Append(Encoding.Latin1.GetString(body, 2, body.Length - 7));
            await stream.WriteAsync(new[] { ACK }, ct);
        }
    }

    // Plays the analyzer for SendFramesAsync: ACK to ENQ and to each frame (NAK to the first `nakFrames`), until EOT.
    private static async Task<(List<byte[]> Frames, bool Eot)> PlayAnalyzerAsync(MaglumiOrderTests.Pair pair, int nakFrames = 0)
    {
        await Task.Yield();
        var frames = new List<byte[]>(); var current = new List<byte>(); var one = new byte[1];
        while (await pair.Analyzer.ReadAsync(one, pair.Token) == 1)
        {
            var b = one[0];
            if (current.Count == 0 && b == ENQ) { await pair.Analyzer.WriteAsync(new[] { ACK }, pair.Token); continue; }
            if (current.Count == 0 && b == EOT) return (frames, true);
            current.Add(b);
            if (b != 10) continue;
            frames.Add(current.ToArray()); current.Clear();
            await pair.Analyzer.WriteAsync(new[] { frames.Count <= nakFrames ? NAK : ACK }, pair.Token);
        }
        return (frames, false);
    }
}
