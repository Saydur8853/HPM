using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Asoftpro.LabGateway;
using Npgsql;
using Xunit;

public sealed class PostgresFactAttribute : FactAttribute
{
    public PostgresFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GATEWAY_TEST_PG_BIN")))
            Skip = "Set GATEWAY_TEST_PG_BIN to portable PostgreSQL bin. Tests never use the installed database.";
    }
}

public class PostgresTests
{
    [PostgresFact] public async Task HistoryFiltersAndSnapshotPagingKeepOlderResultsAccessibleAndDeviceScoped()
    {
        await using var cluster = await TestCluster.StartAsync();
        var store = new GatewayStore(cluster.Config); await store.InitializeAsync();
        await store.QueryAsync("""
            INSERT INTO raw_messages(device_id,fingerprint,payload,parse_status,detail,received_at)
            SELECT 'MAGLUMI800','history-'||i,'payload sample-'||i,'Parsed','Example','2026-01-01 12:00:00+00'::timestamptz FROM generate_series(1,205) i;
            INSERT INTO results(message_id,device_id,sample_id,test_code,result_value,unit,reference_range,flag,completed_at_raw,record_index,received_at)
            SELECT id,device_id,'SAMPLE-'||id,'WBC','5','unit','','','',1,received_at FROM raw_messages;
            INSERT INTO raw_messages(device_id,fingerprint,payload,parse_status,detail) VALUES('BS240','other','other','Parsed','Example');
            INSERT INTO results(message_id,device_id,sample_id,test_code,result_value,unit,reference_range,flag,completed_at_raw,record_index)
            SELECT id,device_id,'SAMPLE-205','WBC','999','','','','',1 FROM raw_messages WHERE device_id='BS240';
            """);
        var first = await store.ReadHistoryAsync("MAGLUMI800", HistoryKind.Results, new(new()));
        Assert.Equal(205, first.Total); Assert.Equal(100, first.Rows.Rows.Count);
        await store.QueryAsync("""
            INSERT INTO raw_messages(device_id,fingerprint,payload,parse_status,detail) VALUES('MAGLUMI800','late','late','Parsed','Example');
            INSERT INTO results(message_id,device_id,sample_id,test_code,result_value,unit,reference_range,flag,completed_at_raw,record_index)
            SELECT id,device_id,'LATE','WBC','5','','','','',1 FROM raw_messages WHERE fingerprint='late';
            """);
        var second = await store.ReadHistoryAsync("MAGLUMI800", HistoryKind.Results, new(new(), 1, first.Anchor));
        var third = await store.ReadHistoryAsync("MAGLUMI800", HistoryKind.Results, new(new(), 2, first.Anchor));
        Assert.Equal(205, second.Total); Assert.Equal(100, second.Rows.Rows.Count); Assert.Equal(5, third.Rows.Rows.Count);
        var ids = first.Rows.Rows.Cast<System.Data.DataRow>().Concat(second.Rows.Rows.Cast<System.Data.DataRow>()).Concat(third.Rows.Rows.Cast<System.Data.DataRow>()).Select(r => (long)r["ID"]).ToList();
        Assert.Equal(205, ids.Distinct().Count());
        var filter = new HistoryFilter("sample-205", new(2026, 1, 1), new(2026, 1, 1));
        var result = await store.ReadHistoryAsync("MAGLUMI800", HistoryKind.Results, new(filter));
        Assert.Equal(1, result.Total); Assert.Equal("5", result.Rows.Rows[0]["Result"]);
        Assert.Equal(new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc).ToLocalTime().TimeOfDay,
            ((DateTime)result.Rows.Rows[0]["Received"]).TimeOfDay);
        var message = await store.ReadHistoryAsync("MAGLUMI800", HistoryKind.Messages, new(filter));
        Assert.Equal(1, message.Total); Assert.Equal("payload sample-205", message.Rows.Rows[0]["payload"]);
        Assert.Equal(0, (await store.ReadHistoryAsync("MAGLUMI800", HistoryKind.Messages, new(new("%")))).Total);
        Assert.Equal(206, (await store.ReadHistoryAsync("MAGLUMI800", HistoryKind.Results, new(new()))).Total);
    }

    [PostgresFact] public async Task ThreeReceiversStoreResultsSeparatelyAndAcknowledgeOnlyAfterCommit()
    {
        await using var cluster = await TestCluster.StartAsync();
        var mag = new GatewayStore(cluster.Config); await mag.InitializeAsync(); await mag.InitializeAsync(); // Repeatable upgrade.
        var statuses = await mag.QueryAsync("SELECT id AS \"ID\", CASE WHEN enabled THEN connection_status ELSE 'Driver not configured' END AS \"Status\" FROM devices");
        Assert.True(statuses.Columns["Status"]!.ReadOnly); // Actual Npgsql CASE metadata that caused the portal failure.
        ConnectionStatusTable.ApplyConfiguration(statuses, cluster.Config);
        Assert.Equal("Not configured", statuses.Select("ID = 'BC760'")[0]["Status"]);
        var bs = new GatewayStore(cluster.Config, "BS240"); var bc = new GatewayStore(cluster.Config, "BC760");
        var bsSettings = new DeviceConnection { BindAddress = "127.0.0.1", DeviceAddress = "127.0.0.1", Port = TestCluster.FreePort() };
        var bcSettings = new DeviceConnection { BindAddress = "127.0.0.1", DeviceAddress = "127.0.0.1", Port = TestCluster.FreePort() };
        using var stop = new CancellationTokenSource();
        var servers = new[] { ReceiverService.RunListenerAsync(cluster.Config, mag, stop.Token),
            ReceiverService.RunDeviceListenerAsync(bsSettings, bs, "BS240", stop.Token), ReceiverService.RunDeviceListenerAsync(bcSettings, bc, "BC760", stop.Token) };
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            var ct = deadline.Token;
            using var bsClient = new TcpClient(); using var bcClient = new TcpClient(); using var magClient = new TcpClient();
            await Task.WhenAll(bsClient.ConnectAsync(IPAddress.Loopback, bsSettings.Port), bcClient.ConnectAsync(IPAddress.Loopback, bcSettings.Port), magClient.ConnectAsync(IPAddress.Loopback, cluster.Config.DevicePort));
            var bsStream = bsClient.GetStream(); var bcStream = bcClient.GetStream(); var magStream = magClient.GetStream();
            await Task.WhenAll(
                Task.Run(async () =>
                {
                    for (var attempt = 0; attempt < 2; attempt++)
                    {
                        foreach (var part in MllpSession.Frame(MindrayTests.BsMessage).Chunk(7)) await bsStream.WriteAsync(part, ct);
                        var reply = new List<byte>(); var b = new byte[1];
                        while (reply.Count < 2 || reply[^2] != 28 || reply[^1] != 13)
                        { Assert.Equal(1, await bsStream.ReadAsync(b, ct)); reply.Add(b[0]); }
                        Assert.Contains("MSA|AA|1|", Encoding.ASCII.GetString(reply.ToArray()));
                        Assert.Equal(2L, (await bs.QueryAsync("SELECT count(*) FROM results WHERE device_id='BS240'")).Rows[0][0]);
                    }
                }),
                Task.Run(async () =>
                {
                    await SendAndAck(bcStream, new byte[] { 5 }, ct);
                    var raw = MindrayTests.BcMessage.Replace("Michael^Jordan", "\u5f20\u4e09^");
                    var number = 1;
                    foreach (var record in raw.Split('\r', StringSplitOptions.RemoveEmptyEntries))
                    {
                        var end = record.StartsWith("L|") ? (byte)3 : (byte)23;
                        var body = Encoding.UTF8.GetBytes(number + record + "\r");
                        var checksum = body.Sum(b => (int)b) & 255;
                        var frame = new byte[] { 2 }.Concat(body).Append(end).Concat(Encoding.ASCII.GetBytes(checksum.ToString("X2") + "\r\n")).ToArray();
                        foreach (var part in frame.Chunk(5)) await bcStream.WriteAsync(part, ct);
                        var ack = new byte[1]; Assert.Equal(1, await bcStream.ReadAsync(ack, ct)); Assert.Equal(6, ack[0]);
                        number = (number + 1) % 8;
                    }
                    Assert.Equal(1L, (await bc.QueryAsync("SELECT count(*) FROM results WHERE device_id='BC760'")).Rows[0][0]);
                    Assert.Contains("\u5f20\u4e09", (await bc.QueryAsync("SELECT payload FROM raw_messages WHERE device_id='BC760'")).Rows[0][0].ToString());
                    await bcStream.WriteAsync(new byte[] { 4 }, ct);
                }),
                Task.Run(async () =>
                {
                    await SendAndAck(magStream, new byte[] { 5 }, ct); await SendAndAck(magStream, new byte[] { 2 }, ct);
                    await magStream.WriteAsync(Encoding.ASCII.GetBytes(Message), ct); await SendAndAck(magStream, new byte[] { 3 }, ct);
                    Assert.Equal(1L, (await mag.QueryAsync("SELECT count(*) FROM results WHERE device_id='MAGLUMI800'")).Rows[0][0]);
                    await SendAndAck(magStream, new byte[] { 4 }, ct);
                }));
            await bc.SaveMessageAsync(MindrayTests.BcMessage.Replace("Automated Count^00001", "LJ QCR^00003"), ct);
            await bs.SaveMessageAsync(MindrayTests.BsMessage.Replace("||||0||ASCII", "||||2||ASCII"), ct);
            Assert.Equal(4L, (await mag.QueryAsync("SELECT count(*) FROM results")).Rows[0][0]);
            Assert.Equal(5L, (await mag.QueryAsync("SELECT count(*) FROM raw_messages")).Rows[0][0]);
            Assert.Empty((await mag.QueryAsync("SELECT * FROM results WHERE device_id=@device", "BW200")).Rows.Cast<System.Data.DataRow>());
        }
        finally
        {
            stop.Cancel(); try { await Task.WhenAll(servers); } catch (OperationCanceledException) { }
        }
    }

    private const string Message = "H|\\^&\rP|1\rO|1|TEST-146||^^^TSH\rR|1|^^^TSH|1.22|uIU/mL|0.4 to 4.5|N||||||20131228162937\rL|1|N\r";

    [PostgresFact] public async Task ConcurrentRetransmissionsCreateExactlyOneMessageAndResult()
    {
        await using var cluster = await TestCluster.StartAsync();
        var store = new GatewayStore(cluster.Config); await store.InitializeAsync();
        await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => store.SaveMessageAsync(Message, CancellationToken.None)));
        var table = await store.QueryAsync("SELECT (SELECT count(*) FROM raw_messages) AS messages,(SELECT count(*) FROM results) AS results");
        Assert.Equal(1L, table.Rows[0]["messages"]); Assert.Equal(1L, table.Rows[0]["results"]);
        Assert.Single((await store.QueryAsync("SELECT * FROM results WHERE device_id=@device", "MAGLUMI800")).Rows.Cast<System.Data.DataRow>());
        Assert.Empty((await store.QueryAsync("SELECT * FROM results WHERE device_id=@device", "BS240")).Rows.Cast<System.Data.DataRow>());
    }

    [PostgresFact] public async Task InvalidResultIsKeptForReviewWithoutPartialClinicalRows()
    {
        await using var cluster = await TestCluster.StartAsync();
        var store = new GatewayStore(cluster.Config); await store.InitializeAsync();
        await store.SaveMessageAsync(Message.Replace("O|1|TEST-146", "O|1|"), CancellationToken.None);
        Assert.Equal("Rejected", (await store.QueryAsync("SELECT parse_status FROM raw_messages")).Rows[0][0]);
        Assert.Empty((await store.QueryAsync("SELECT * FROM results")).Rows.Cast<System.Data.DataRow>());
        await store.StageFrameAsync(Encoding.ASCII.GetBytes("1H|\\^&\r"), CancellationToken.None);
        Assert.Equal(1L, (await store.QueryAsync("SELECT count(*) FROM frame_receipts")).Rows[0][0]);
    }

    [PostgresFact] public async Task TcpReceiverAcknowledgesOnlyAfterResultIsSavedAndHandlesReconnect()
    {
        await using var cluster = await TestCluster.StartAsync();
        var store = new GatewayStore(cluster.Config); await store.InitializeAsync();
        using var stop = new CancellationTokenSource();
        var server = ReceiverService.RunListenerAsync(cluster.Config, store, stop.Token);
        try
        {
            for (var attempt = 0; attempt < 2; attempt++)
            {
                using var client = new TcpClient(); await client.ConnectAsync(IPAddress.Loopback, cluster.Config.DevicePort);
                await using var stream = client.GetStream();
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                await SendAndAck(stream, new byte[] { 5 }, deadline.Token);
                await SendAndAck(stream, new byte[] { 2 }, deadline.Token);
                foreach (var chunk in Encoding.ASCII.GetBytes(Message).Chunk(7)) await stream.WriteAsync(chunk, deadline.Token);
                await SendAndAck(stream, new byte[] { 3 }, deadline.Token);
                Assert.Equal(1L, (await store.QueryAsync("SELECT count(*) FROM results")).Rows[0][0]);
                await SendAndAck(stream, new byte[] { 4 }, deadline.Token);
            }
        }
        finally
        {
            stop.Cancel();
            try { await server; } catch (OperationCanceledException) { }
        }
        Assert.Equal("Stopped", (await store.QueryAsync("SELECT connection_status FROM devices WHERE id='MAGLUMI800'")).Rows[0][0]);
    }

    [PostgresFact] public async Task Bs240AstmReceiverCommitsBeforeAckAndDeduplicatesReconnects()
    {
        await using var cluster = await TestCluster.StartAsync();
        var store = new GatewayStore(cluster.Config, "BS240"); await store.InitializeAsync();
        using var stop = new CancellationTokenSource();
        // An old BS-240 configuration has the MAGLUMI default; it must still use standard ASTM.
        var settings = new DeviceConnection { BindAddress = "127.0.0.1", DeviceAddress = "127.0.0.1", Port = cluster.Config.DevicePort };
        var server = ReceiverService.RunDeviceListenerAsync(settings, store, "BS240", stop.Token);
        try
        {
            for (var attempt = 0; attempt < 2; attempt++)
            {
                using var client = new TcpClient(); await client.ConnectAsync(IPAddress.Loopback, settings.Port);
                await using var stream = client.GetStream();
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                await SendAndAck(stream, new byte[] { 5 }, deadline.Token);
                var frame = AstmTests.Frame('1', Message, 3);
                foreach (var chunk in frame[..^1].Chunk(7)) await stream.WriteAsync(chunk, deadline.Token);
                await SendAndAck(stream, frame[^1..], deadline.Token);
                var rows = await store.QueryAsync("SELECT sample_id,test_code,result_value FROM results WHERE device_id='BS240'");
                Assert.Equal(1, rows.Rows.Count); Assert.Equal("TEST-146", rows.Rows[0][0]);
                Assert.Equal("TSH", rows.Rows[0][1]); Assert.Equal("1.22", rows.Rows[0][2]);
                await stream.WriteAsync(new byte[] { 4 }, deadline.Token);
            }
        }
        finally
        {
            stop.Cancel();
            try { await server; } catch (OperationCanceledException) { }
        }
        Assert.Equal(1L, (await store.QueryAsync("SELECT count(*) FROM raw_messages WHERE device_id='BS240'")).Rows[0][0]);
    }

    [PostgresFact] public async Task Bs240CapturedDirectStxLayoutStoresBarcodeAndValueBeforeAck()
    {
        await using var cluster = await TestCluster.StartAsync();
        var store = new GatewayStore(cluster.Config, "BS240"); await store.InitializeAsync();
        using var stop = new CancellationTokenSource();
        var settings = new DeviceConnection { BindAddress = "127.0.0.1", DeviceAddress = "127.0.0.1", Port = cluster.Config.DevicePort };
        var server = ReceiverService.RunDeviceListenerAsync(settings, store, "BS240", stop.Token);
        try
        {
            using var client = new TcpClient(); await client.ConnectAsync(IPAddress.Loopback, settings.Port);
            await using var stream = client.GetStream();
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var frame = AstmTests.Frame('1', Bs240Tests.CapturedMessage, 3);
            await SendAndAck(stream, frame, deadline.Token); // No ENQ on this BS-240 TCP profile.
            await SendAndAck(stream, frame, deadline.Token);
            var rows = await store.QueryAsync("SELECT sample_id,test_code,result_value,completed_at_raw FROM results WHERE device_id='BS240'");
            Assert.Equal(1, rows.Rows.Count); Assert.Equal("123", rows.Rows[0][0]);
            Assert.Equal("Alanine Aminotransferase", rows.Rows[0][1]); Assert.Equal("17.755694", rows.Rows[0][2]);
            Assert.Equal("20261203181528", rows.Rows[0][3]);
            await SendAndAck(stream, AstmTests.Frame('1', Bs240Tests.CapturedMessage.Replace("|123|", "|M QC LEVEL 2|"), 3), deadline.Token);
            Assert.Equal(1L, (await store.QueryAsync("SELECT count(*) FROM results")).Rows[0][0]);
            Assert.Equal("QC", (await store.QueryAsync("SELECT parse_status FROM raw_messages ORDER BY id DESC LIMIT 1")).Rows[0][0]);
        }
        finally { stop.Cancel(); try { await server; } catch (OperationCanceledException) { } }
    }

    // The analyzer's PC restarted: its old connection is still open on the gateway (never closed), and it connects again.
    // The new connection must be taken and its result saved, not left waiting behind the dead one.
    [PostgresFact] public async Task AnalyzerThatReconnectsIsReceivedWhileTheOldConnectionIsStillOpen()
    {
        await using var cluster = await TestCluster.StartAsync();
        var store = new GatewayStore(cluster.Config); await store.InitializeAsync();
        using var stop = new CancellationTokenSource();
        var server = ReceiverService.RunListenerAsync(cluster.Config, store, stop.Token);
        try
        {
            using var stale = new TcpClient(); await stale.ConnectAsync(IPAddress.Loopback, cluster.Config.DevicePort);
            await Task.Delay(300);
            using var client = new TcpClient(); await client.ConnectAsync(IPAddress.Loopback, cluster.Config.DevicePort);
            await using var stream = client.GetStream();
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await SendAndAck(stream, new byte[] { 5 }, deadline.Token);
            await SendAndAck(stream, new byte[] { 2 }, deadline.Token);
            foreach (var chunk in Encoding.ASCII.GetBytes(Message).Chunk(7)) await stream.WriteAsync(chunk, deadline.Token);
            await SendAndAck(stream, new byte[] { 3 }, deadline.Token);
            await SendAndAck(stream, new byte[] { 4 }, deadline.Token);
            Assert.Equal(1L, (await store.QueryAsync("SELECT count(*) FROM results")).Rows[0][0]);
            // The old connection was closed by the gateway.
            var buffer = new byte[1];
            Assert.Equal(0, await stale.GetStream().ReadAsync(buffer, deadline.Token));
        }
        finally
        {
            stop.Cancel();
            try { await server; } catch (OperationCanceledException) { }
        }
    }

    private static async Task SendAndAck(NetworkStream stream, byte[] bytes, CancellationToken ct)
    {
        await stream.WriteAsync(bytes, ct); var response = new byte[1];
        Assert.Equal(1, await stream.ReadAsync(response, ct)); Assert.Equal((byte)6, response[0]);
    }

    [PostgresFact] public async Task ExistingPostgresIsDetectedAndNewDatabaseIsProvisionedWithoutChangingOtherData()
    {
        await using var cluster = await TestCluster.StartAsync();
        Assert.True(await PostgresDiscovery.IsPostgresAsync(cluster.Config.DatabasePort));
        var app = new GatewayConfig
        {
            DatabasePort = cluster.Config.DatabasePort, Database = "gateway_app", Username = "gateway_app_user",
            Password = "App-Test-Password-'\\-12345"
        };
        var displayed = new List<string>();
        await WindowsInstaller.ProvisionDatabaseAsync(app, "postgres", cluster.Config.Password, false, new SetupLog(new ImmediateLog(displayed), app.Password));
        Assert.Contains(displayed, line => line.Contains("CREATE DATABASE"));
        Assert.DoesNotContain(displayed, line => line.Contains(app.Password) || line.Contains(cluster.Config.Password));
        await new GatewayStore(app).InitializeAsync();
        await using var login = new NpgsqlConnection(app.ConnectionString); await login.OpenAsync();
        await using var role = new NpgsqlCommand("SELECT rolsuper OR rolcreatedb OR rolcreaterole FROM pg_roles WHERE rolname=current_user", login);
        Assert.Equal(false, await role.ExecuteScalarAsync());
        await WindowsInstaller.ProvisionDatabaseAsync(app, "postgres", cluster.Config.Password, false); // Safe reuse.
        // The original database remains present and accessible with unchanged admin credentials.
        await using var admin = new NpgsqlConnection(cluster.Config.ConnectionString); await admin.OpenAsync();
        await using var other = new NpgsqlCommand("SELECT current_database()", admin);
        Assert.Equal("postgres", await other.ExecuteScalarAsync());
        app.Password = "Wrong-Password-12345";
        await Assert.ThrowsAsync<PostgresException>(() => WindowsInstaller.ProvisionDatabaseAsync(app, "postgres", cluster.Config.Password, false));
        // Restore the original application credentials: an incorrect repair password did not change them.
        app.Password = "App-Test-Password-'\\-12345";
        await using var restored = new NpgsqlConnection(app.ConnectionString); await restored.OpenAsync();
    }

    [PostgresFact] public async Task ProvisioningRefusesAnUnrelatedDatabaseAndDoesNotResetAdminPassword()
    {
        await using var cluster = await TestCluster.StartAsync();
        var app = new GatewayConfig { DatabasePort = cluster.Config.DatabasePort, Database = "postgres", Username = "gateway_other_user", Password = "Test-Password-12345" };
        await Assert.ThrowsAsync<InvalidOperationException>(() => WindowsInstaller.ProvisionDatabaseAsync(app, "postgres", cluster.Config.Password, false));
        await using var admin = new NpgsqlConnection(cluster.Config.ConnectionString); await admin.OpenAsync();
        await using var check = new NpgsqlCommand("SELECT current_user", admin);
        Assert.Equal("postgres", await check.ExecuteScalarAsync());
    }

    [PostgresFact] public async Task DeferredSetupReportsNotConfiguredWithoutOpeningADevicePort()
    {
        await using var cluster = await TestCluster.StartAsync();
        cluster.Config.BindAddress = cluster.Config.DeviceAddress = "";
        var store = new GatewayStore(cluster.Config); await store.InitializeAsync();
        var occupiedPort = new TcpListener(IPAddress.Loopback, cluster.Config.DevicePort);
        occupiedPort.Start(); // Deferred mode must not try binding even an already-occupied device port.
        using var stop = new CancellationTokenSource();
        var server = ReceiverService.RunListenerAsync(cluster.Config, store, stop.Token);
        try
        {
            string? status = null;
            for (var i = 0; i < 30; i++)
            {
                status = (await store.QueryAsync("SELECT connection_status FROM devices WHERE id='MAGLUMI800'")).Rows[0][0].ToString();
                if (status == "Not configured") break;
                await Task.Delay(100);
            }
            Assert.Equal("Not configured", status); Assert.False(server.IsFaulted);
            Assert.Equal(false, (await store.QueryAsync("SELECT connected FROM devices WHERE id='MAGLUMI800'")).Rows[0][0]);
            Assert.Equal(0L, (await store.QueryAsync("SELECT count(*) FROM results")).Rows[0][0]);
        }
        finally
        {
            stop.Cancel(); occupiedPort.Stop();
            try { await server; } catch (OperationCanceledException) { }
        }
    }

    internal sealed class TestCluster : IAsyncDisposable
    {
        public GatewayConfig Config { get; } = new();
        private readonly string bin;
        private readonly string root = Path.Combine(Path.GetTempPath(), "AsoftproGatewayTests", Guid.NewGuid().ToString("N"));
        private string Data => Path.Combine(root, "data");
        private TestCluster(string bin) => this.bin = bin;
        public static async Task<TestCluster> StartAsync()
        {
            var c = new TestCluster(Environment.GetEnvironmentVariable("GATEWAY_TEST_PG_BIN")!);
            Directory.CreateDirectory(c.root);
            c.Config.Username = "postgres"; c.Config.Database = "postgres";
            c.Config.Password = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(20));
            c.Config.DatabasePort = FreePort(); c.Config.DevicePort = FreePort();
            c.Config.BindAddress = c.Config.DeviceAddress = "127.0.0.1";
            var passwordFile = Path.Combine(c.root, "pw"); await File.WriteAllTextAsync(passwordFile, c.Config.Password);
            try
            {
                await c.Exec("initdb.exe", "-D", c.Data, "-U", "postgres", "--auth-local=scram-sha-256", "--auth-host=scram-sha-256", "--pwfile", passwordFile, "--no-locale", "--no-sync", "-E", "UTF8");
                await c.Exec("pg_ctl.exe", "-D", c.Data, "-l", Path.Combine(c.root, "postgres.log"), "-o", $"-p {c.Config.DatabasePort} -h 127.0.0.1 -c shared_buffers=16MB -c max_connections=20", "-w", "start");
                return c;
            }
            catch { await c.DisposeAsync(); throw; }
            finally { if (File.Exists(passwordFile)) File.Delete(passwordFile); }
        }
        public static int FreePort()
        { var socket = new TcpListener(IPAddress.Loopback, 0); socket.Start(); var port = ((IPEndPoint)socket.LocalEndpoint).Port; socket.Stop(); return port; }
        private async Task Exec(string exe, params string[] args)
        {
            // pg_ctl's server child can inherit redirected handles and keep ReadToEnd pending.
            var redirect = exe != "pg_ctl.exe";
            var info = new ProcessStartInfo(Path.Combine(bin, exe)) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = redirect, RedirectStandardError = redirect };
            foreach (var a in args) info.ArgumentList.Add(a);
            using var p = Process.Start(info)!;
            var stdout = redirect ? p.StandardOutput.ReadToEndAsync() : Task.FromResult("");
            var stderr = redirect ? p.StandardError.ReadToEndAsync() : Task.FromResult("");
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            try { await p.WaitForExitAsync(deadline.Token); }
            catch (OperationCanceledException) { try { p.Kill(true); } catch { } throw; }
            await stdout; var error = await stderr;
            Assert.True(p.ExitCode == 0, $"Portable {exe} failed ({p.ExitCode}): {error}");
        }
        public async ValueTask DisposeAsync()
        {
            NpgsqlConnection.ClearAllPools();
            if (File.Exists(Path.Combine(Data, "postmaster.pid")))
                await Exec("pg_ctl.exe", "-D", Data, "-m", "fast", "-w", "stop");
            // Root is freshly generated below the OS temp test directory; never remove an installed cluster.
            if (root.StartsWith(Path.Combine(Path.GetTempPath(), "AsoftproGatewayTests") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                Directory.Delete(root, true);
        }
    }

    private sealed class ImmediateLog(List<string> lines) : IProgress<string>
    { public void Report(string value) => lines.Add(value); }
}
