using System.Net;
using System.Net.Sockets;
using System.ServiceProcess;

namespace Asoftpro.LabGateway;

public sealed class ReceiverService : ServiceBase
{
    private CancellationTokenSource? stop;
    private Task? worker;
    public ReceiverService() { ServiceName = GatewayConfig.ServiceName; CanStop = true; AutoLog = true; }
    protected override void OnStart(string[] args)
    {
        GatewayDiagnostics.Write("Info", "Gateway", "Service", "SERVICE_STARTED", "Receiver service started.");
        stop = new CancellationTokenSource();
        worker = Task.Run(() => RunAsync(stop.Token));
    }
    protected override void OnStop()
    {
        stop?.Cancel();
        try { worker?.Wait(TimeSpan.FromSeconds(15)); } catch { }
        GatewayDiagnostics.Write("Info", "Gateway", "Service", "SERVICE_STOPPED", "Receiver service stopped.");
    }

    private static async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            GatewayStore? store = null;
            try
            {
                var config = GatewayConfig.Load();
                store = new GatewayStore(config);
                await store.InitializeAsync(ct);
                var workers = config.Connections.Select(c => RunDeviceLoopAsync(config, c.Id, c.Settings, ct))
                    .Append(HpmSyncWorker.RunAsync(config, ct)).Append(HealthMonitor.RunAsync(config, ct))
                    .Append(DicomSyncWorker.RunAsync(config, ct));
                // Order download: keep each analyzer's worklist (MAGLUMI 800, BS-240) for the moments HPM cannot be reached.
                foreach (var c in config.Connections.Where(c => OrdersAvailable(c.Id, c.Settings)))
                    workers = workers.Append(OrderLookup.RunWorklistAsync(config, c.Id, ct));
                await Task.WhenAll(workers);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception e)
            {
                GatewayDiagnostics.Error("Gateway", "Service", "RECEIVER_FAILED", e, "Check PostgreSQL service and Gateway setup. The receiver retries automatically.");
                if (store != null)
                    try { await store.StatusAsync("Error", SafeError.Describe(e), false, ct); } catch { }
                try { await Task.Delay(TimeSpan.FromSeconds(10), ct); } catch (OperationCanceledException) { break; }
            }
        }
    }

    private static async Task RunDeviceLoopAsync(GatewayConfig config, string id, DeviceConnection settings, CancellationToken ct)
    {
        var store = new GatewayStore(config, id);
        var link = new LinkTracker(DateTimeOffset.UtcNow); // Kept across listener restarts, so an outage spans them.
        string? lastFailure = null;
        var loggedAt = DateTimeOffset.MinValue;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (id == DicomReceiver.DeviceId) await DicomReceiver.RunAsync(config, settings, store, ct);
                else await RunDeviceListenerAsync(settings, store, id, ct, link);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception error)
            {
                // Retried every 5 seconds: log a failure when it starts or changes, then every 30 minutes while it lasts,
                // instead of once a minute (2,500 lines for a cable that was out for three days).
                var failure = $"{error.GetType().Name}: {SafeError.Describe(error)}";
                if (failure != lastFailure || DateTimeOffset.UtcNow - loggedAt > TimeSpan.FromMinutes(30))
                {
                    GatewayDiagnostics.Error(id, "Receiver", "LISTENER_FAILED", error, failure == lastFailure
                        ? "Still failing. Check the lab adapter IP, listener port, firewall and PostgreSQL. Receiver retries every 5 seconds."
                        : "Check the lab adapter IP, listener port, firewall and PostgreSQL. Receiver retries every 5 seconds; this is logged again in 30 minutes if it lasts.");
                    (lastFailure, loggedAt) = (failure, DateTimeOffset.UtcNow);
                }
                try { await store.StatusAsync("Error", SafeError.Describe(error), false, ct); } catch { }
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
            }
        }
    }

    public static Task RunListenerAsync(GatewayConfig config, GatewayStore store, CancellationToken ct)
        => RunDeviceListenerAsync(config.GetDevice("MAGLUMI800"), store, "MAGLUMI800", ct);

    public static async Task RunDeviceListenerAsync(DeviceConnection settings, GatewayStore store, string deviceId, CancellationToken ct, LinkTracker? link = null)
    {
        link ??= new LinkTracker(DateTimeOffset.UtcNow);
        if (!settings.Enabled)
        {
            while (!ct.IsCancellationRequested)
            {
                await store.StatusAsync("Not configured", "Devices can be configured later in Connection settings. No device listener is open.", false, ct);
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
            }
            return;
        }
        if (!LabNetwork.HasAddress(settings.BindAddress))
        {
            // Cable out, switch off or the IP removed: wait for it instead of failing every 5 seconds, then reopen at once.
            var waiting = $"This PC does not have the lab IP {settings.BindAddress} on a connected adapter; the receiver reopens by itself when it is back.";
            GatewayDiagnostics.Write("Warning", deviceId, "Connection", "LAB_IP_MISSING", $"Lab IP {settings.BindAddress} is not available; waiting for it.",
                waiting, "Connect the lab LAN cable and check the switch. Nothing else is needed: the receiver reopens on its own.");
            await LabNetwork.WaitForAddressAsync(settings.BindAddress, () => store.StatusAsync("Waiting for lab IP", waiting, false, ct), ct);
            GatewayDiagnostics.Write("Info", deviceId, "Connection", "LAB_IP_BACK", $"Lab IP {settings.BindAddress} is back; the receiver reopened.",
                "", "Nothing to do. The analyzer reconnects by itself; results finished meanwhile may need to be resent.");
        }
        var listener = new TcpListener(IPAddress.Parse(settings.BindAddress), settings.Port);
        listener.Start(4);
        using var labIpLost = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var labIpWatch = LabNetwork.WatchAddressAsync(settings.BindAddress, labIpLost, labIpLost.Token);
        GatewayDiagnostics.Write("Info", deviceId, "Connection", "LISTENING", "Waiting for analyzer connection.",
            $"Gateway {settings.BindAddress}:{settings.Port}; expected analyzer {settings.DeviceAddress}; framing {settings.FrameMode}",
            "The analyzer must connect to this PC IP and listener port.");
        using var heartbeatStop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var state = new ReceiverState();
        var heartbeat = Task.Run(async () =>
        {
            while (!heartbeatStop.IsCancellationRequested)
            {
                try { await store.StatusAsync(state.Status, state.Detail, state.Connected, heartbeatStop.Token); }
                catch (Npgsql.NpgsqlException error)
                { GatewayDiagnostics.Error(deviceId, "Database", "HEARTBEAT_FAILED", error, "Check the PostgreSQL service. Logs remain available while the database is offline."); }
                await Task.Delay(TimeSpan.FromSeconds(5), heartbeatStop.Token);
            }
        }, heartbeatStop.Token);
        Connection? active = null;
        try
        {
            while (!labIpLost.IsCancellationRequested)
            {
                if (active == null || active.Task.IsCompleted)
                {
                    state.Set("Listening", "Waiting for the configured device PC.", false);
                    await store.StatusAsync(state.Status, state.Detail, false, ct);
                }
                // Keep accepting while a connection is open: an analyzer that reconnects (its PC or the network
                // restarted and the old connection died without notice) is taken at once, instead of waiting
                // behind the dead connection, where its results were lost.
                var client = await listener.AcceptTcpClientAsync(labIpLost.Token);
                var remote = ((IPEndPoint)client.Client.RemoteEndPoint!).Address;
                if (!remote.Equals(IPAddress.Parse(settings.DeviceAddress)))
                {
                    GatewayDiagnostics.Write("Warning", deviceId, "Connection", "PEER_REJECTED", "Connection rejected: unexpected analyzer IP.",
                        $"Received {remote}; configured {settings.DeviceAddress}.", "Correct Device PC IP in this device's Connection settings; do not enter the Gateway PC IP there.");
                    // An unrelated peer must not be presented as a connected analyzer.
                    client.Dispose();
                    continue;
                }
                if (active != null)
                {
                    if (!active.Task.IsCompleted)
                        GatewayDiagnostics.Write("Info", deviceId, "Connection", "CONNECTION_REPLACED", "Analyzer reconnected; the previous connection was closed.",
                            $"Peer {remote}; port {settings.Port}.", "Nothing to do. Results sent on the new connection are received normally.");
                    await active.CloseAsync();
                }
                var now = DateTimeOffset.UtcNow;
                var outage = link.Connected(now, out var startedFlapping);
                if (outage is { } o)
                    GatewayDiagnostics.Write("Warning", deviceId, "Connection", "OUTAGE_ENDED", $"Analyzer reconnected after {LinkTracker.Span(o.From, o.To)} without a connection.",
                        $"Peer {remote}; port {settings.Port}.", "Results finished in that time were probably not sent: on the analyzer, select them and send again (MAGLUMI: Result → Online).");
                if (startedFlapping)
                    GatewayDiagnostics.Write("Warning", deviceId, "Connection", "CONNECTION_FLAPPING", $"The analyzer connection dropped and reconnected {link.FlapCount} times in 10 minutes.",
                        $"Peer {remote}; lab IP {settings.BindAddress}.", $"Usually another PC also uses the lab IP {settings.BindAddress}, a loose LAN cable or a failing switch port. Make sure only this PC uses {settings.BindAddress} and reseat the cables.");
                try { await store.SaveLinkAsync(link, ct); }
                catch (Npgsql.NpgsqlException error) { GatewayDiagnostics.Error(deviceId, "Database", "HEARTBEAT_FAILED", error, "Check the PostgreSQL service."); }
                active = new Connection(client, CancellationTokenSource.CreateLinkedTokenSource(ct));
                active.Task = HandleClientAsync(active, remote, settings, store, deviceId, state, link, ct);
            }
        }
        catch (OperationCanceledException) when (labIpLost.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            if (active != null && !active.Task.IsCompleted) link.Lost(DateTimeOffset.UtcNow);
            GatewayDiagnostics.Write("Warning", deviceId, "Connection", "LAB_IP_LOST", $"Lab IP {settings.BindAddress} disappeared; the connection was closed.",
                "Cable out, adapter down or the IP changed.", "Reconnect the lab LAN cable. The receiver reopens by itself as soon as the IP is back.");
            try { await store.SaveLinkAsync(link, ct); } catch (Npgsql.NpgsqlException) { }
        }
        finally
        {
            labIpLost.Cancel();
            if (active != null) await active.CloseAsync();
            listener.Stop(); heartbeatStop.Cancel();
            try { await heartbeat; } catch (OperationCanceledException) { }
            try { await labIpWatch; } catch (OperationCanceledException) { }
            // Only a real stop says "Stopped": a reopen after a lost lab IP goes straight to "Waiting for lab IP".
            if (ct.IsCancellationRequested)
                try { await store.StatusAsync("Stopped", "Receiver service stopped.", false, CancellationToken.None); } catch { }
        }
    }

    private static async Task HandleClientAsync(Connection connection, IPAddress remote, DeviceConnection settings, GatewayStore store,
        string deviceId, ReceiverState state, LinkTracker link, CancellationToken ct)
    {
        await Task.Yield();
        using var client = connection.Client;
        client.NoDelay = true;
        EnableKeepAlive(client.Client);
        var receivedBytes = 0L;
        var receivedMessage = false;
        var midTransmission = false;
        try
        {
            state.Set("TCP connected", "Expected PC connected; waiting for a complete result message.", true);
            await store.StatusAsync(state.Status, state.Detail, true, ct);
            GatewayDiagnostics.Write("Info", deviceId, "Connection", "TCP_CONNECTED", "Analyzer TCP connection accepted.",
                $"Peer {remote}; port {settings.Port}.", "TCP connected alone does not mean a result was sent. Check automatic upload or resend one completed sample.");
            await using var stream = client.GetStream();
            var orders = OrdersAvailable(deviceId, settings) ? new OrderLookup(store.Config, store) : null;
            AskedOrder? asked = null;
            var session = new AstmSession(deviceId == "BC760" || settings.FrameMode == "StandardChecksum", async (message, token) =>
            {
                if (deviceId == "BC760") message = new System.Text.UTF8Encoding(false, true).GetString(System.Text.Encoding.Latin1.GetBytes(message));
                await store.SaveMessageAsync(message, token);
                // A host query: ask HPM now, answer once the analyzer has ended its transmission (EOT).
                if (orders != null && IsQuery(message))
                    asked = MaglumiQuery.TryParse(message) is { } query
                        ? new(query.SampleId, query.Specimen, query, orders.FindAsync(deviceId, query.SampleId, ct))
                        : new(null, "", null, Task.FromResult(new OrderLookupResult(null, "None", "The query has no readable tube barcode or sample number.")));
                receivedMessage = true;
                state.Set("Connected", "ASTM message stored. Review received results and raw-message status.", true);
            }, async (b, token) => await stream.WriteAsync(new byte[] { b }, token), store.StageFrameAsync, mindrayChecksum: deviceId == "BC760",
                reportFault: detail => ProtocolFault(deviceId, detail));
            var chemistry = deviceId == "BS240" ? new Bs240Session(async (message, token) =>
            {
                await store.SaveMessageAsync(message, token); receivedMessage = true;
                // A host query (ASTM, LIS bidirectional on): ask HPM now, answer once the analyzer has sent EOT.
                if (orders != null && message.StartsWith("H|", StringComparison.Ordinal) && IsQuery(message) && Bs240Query.TryParse(message) is { } query)
                    asked = query.Cancel ? null : query.SampleId.Length > 0
                        ? new(query.SampleId, query.SampleId, null, orders.FindAsync(deviceId, query.SampleId, ct))
                        : new(null, "", null, Task.FromResult(new OrderLookupResult(null, "None", "The query has no tube barcode (asked by sample number or time).")));
                state.Set("Connected", "BS-240 message stored. Review results and raw-message status.", true);
            }, async (bytes, token) => await stream.WriteAsync(bytes, token), store.StageFrameAsync,
                detail => ProtocolFault(deviceId, detail)) : null;
            var buffer = new byte[8192];
            var waitingForEot = false;
            while (!ct.IsCancellationRequested)
            {
                using var readDeadline = CancellationTokenSource.CreateLinkedTokenSource(connection.Cancel.Token);
                if (midTransmission) readDeadline.CancelAfter(TimeSpan.FromSeconds(30));
                else if (waitingForEot) readDeadline.CancelAfter(TimeSpan.FromSeconds(2));
                int count;
                try { count = await stream.ReadAsync(buffer, readDeadline.Token); }
                catch (OperationCanceledException) when (waitingForEot && !connection.Cancel.IsCancellationRequested) { count = -1; }
                if (count == 0) break;
                if (count > 0)
                {
                    receivedBytes += count;
                    state.Set("Receiving", "Processing result transmission.", true);
                    if (chemistry != null) await chemistry.FeedAsync(buffer.AsMemory(0, count), ct);
                    else await session.FeedAsync(buffer.AsMemory(0, count), ct);
                }
                waitingForEot = false;
                midTransmission = chemistry?.InTransmission ?? session.InTransmission;
                if (!midTransmission && asked is { } ask)
                {
                    // The BS-240 query is complete at its L record, but the line is the analyzer's until its EOT:
                    // wait up to 2 seconds for it, then answer anyway (an analyzer that never sends EOT).
                    if (count > 0 && chemistry is { Idle: false }) { waitingForEot = true; continue; }
                    asked = null;
                    state.Set("Receiving", "Sending the tube's tests to the analyzer.", true);
                    var leftover = await AnswerOrderAsync(stream, ask, store, deviceId, connection.Cancel.Token);
                    if (leftover.Length > 0)
                    {
                        if (chemistry != null) await chemistry.FeedAsync(leftover, ct);
                        else await session.FeedAsync(leftover, ct);
                    }
                    midTransmission = chemistry?.InTransmission ?? session.InTransmission;
                }
                if (!midTransmission)
                    state.Set(receivedMessage ? "Connected" : "TCP connected", receivedMessage
                        ? "Transmission finished. Waiting for the next result."
                        : "Expected PC connected; waiting for a complete result message.", true);
            }
        }
        catch (Exception) when (connection.Replaced || ct.IsCancellationRequested)
        {
            // Closed on purpose: the analyzer opened a new connection, or the service is stopping.
        }
        catch (OperationCanceledException)
        {
            state.Set("Protocol timeout", "Incomplete transmission discarded; analyzer must resend.", false);
            GatewayDiagnostics.Write("Error", deviceId, "Protocol", "TRANSMISSION_TIMEOUT", state.Detail,
                $"Received {receivedBytes} bytes.", "Check protocol/framing settings and resend the completed sample. Partial results were not published.");
        }
        catch (Exception e) when (!midTransmission && e is IOException or SocketException)
        {
            // Keep-alive found the analyzer gone between results (its PC or the network restarted); it reconnects by itself.
            state.Set("Disconnected", "Analyzer connection lost; waiting for it to reconnect.", false);
            GatewayDiagnostics.Write("Warning", deviceId, "Connection", "CONNECTION_LOST", "Analyzer connection lost between results.",
                SafeError.Describe(e), "Nothing was being sent. The gateway waits for the analyzer to reconnect; if a result is missing, resend that sample.");
        }
        catch (Exception e)
        {
            state.Set("Error", SafeError.Describe(e), false);
            GatewayDiagnostics.Error(deviceId, "Receiver", "TRANSMISSION_FAILED", e, "Check protocol, checksum/framing and PostgreSQL. Review Messages before resending the sample.");
        }
        finally
        {
            // A reconnect in the middle of a message drops it: say how much was lost, so a framing problem is visible.
            if (connection.Replaced && !ct.IsCancellationRequested && receivedBytes > 0 && !receivedMessage)
                GatewayDiagnostics.Write("Warning", deviceId, "Connection", "INCOMPLETE_BEFORE_RECONNECT",
                    "Analyzer reconnected before finishing a message; the partial message was discarded.",
                    $"Received {receivedBytes} bytes on the closed connection; framing {settings.FrameMode}.",
                    "If this repeats, check the analyzer's protocol and framing settings and resend the sample.");
            if (!connection.Replaced && !ct.IsCancellationRequested)
            {
                if (!receivedMessage)
                    GatewayDiagnostics.Write("Warning", deviceId, "Connection", receivedBytes == 0 ? "NO_DATA" : "INCOMPLETE_MESSAGE",
                        receivedBytes == 0 ? "Analyzer disconnected without sending result data." : "Analyzer disconnected without a complete saved message.",
                        $"Received {receivedBytes} bytes; framing {settings.FrameMode}.",
                        "Check the analyzer's automatic upload, completed sample selection and protocol/checksum settings; resend one sample.");
                link.Lost(DateTimeOffset.UtcNow);
                try
                {
                    await store.SaveLinkAsync(link, ct);
                    await store.StatusAsync("Disconnected", state.Detail, false, ct);
                    state.Set("Listening", "Waiting for the configured device PC.", false);
                    await store.StatusAsync(state.Status, state.Detail, false, ct);
                }
                catch (Exception e) when (e is Npgsql.NpgsqlException or OperationCanceledException)
                {
                    GatewayDiagnostics.Error(deviceId, "Database", "HEARTBEAT_FAILED", e, "Check the PostgreSQL service. Logs remain available while the database is offline.");
                }
            }
        }
    }

    // A dead connection (the analyzer PC or the network restarted) is noticed within about a minute instead of never.
    private static void EnableKeepAlive(Socket socket)
    {
        try
        {
            socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
            socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime, 30);
            socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval, 5);
            socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveRetryCount, 4);
        }
        catch (SocketException) { } // Older Windows: the reconnect rule above still applies.
    }

    private static bool OrdersOn(DeviceConnection settings) => settings.FrameMode == "MaglumiLegacy";

    // MAGLUMI 800 answers in its legacy exchange only. The BS-240 asks only when its LIS bidirectional setting is on.
    private static bool OrdersAvailable(string deviceId, DeviceConnection settings) =>
        deviceId == GatewayStore.DeviceId ? OrdersOn(settings) : deviceId == OrderCodes.Bs240 && settings.Enabled;

    /// <summary>A query waiting for the analyzer's EOT: the tube (null when unreadable), what is logged as its specimen, and HPM's answer.</summary>
    private sealed record AskedOrder(string? SampleId, string Specimen, MaglumiQuery? Maglumi, Task<OrderLookupResult> Lookup);

    private static bool IsQuery(string message) =>
        message.Replace("\r\n", "\r").Replace('\n', '\r').Split('\r').Any(r => r.StartsWith("Q|", StringComparison.Ordinal));

    // Tells the analyzer the tube's tests and logs what was sent; returns bytes read past the reply.
    // MAGLUMI: its legacy exchange, or ENQ, EOT for nothing. BS-240: standard frames, or a QA answer ended with I for nothing.
    private static async Task<byte[]> AnswerOrderAsync(NetworkStream stream, AskedOrder ask, GatewayStore store, string deviceId, CancellationToken ct)
    {
        OrderLookupResult found;
        try { found = await ask.Lookup; }
        catch (Exception error) when (error is not OperationCanceledException || !ct.IsCancellationRequested)
        { found = new(null, "None", "Order lookup failed: " + SafeError.Describe(error)); }
        var assays = ask.SampleId != null && found.Answer?.Status == Hpm.LabIntegration.GatewayOrderStatus.Orders
            ? found.Answer.Assays.Select(a => a.Trim()).Where(code => OrderCodes.Usable(deviceId, code)).Distinct(StringComparer.Ordinal).ToList() : [];
        var transmitter = new HostTransmitter((memory, token) => stream.ReadAsync(memory, token), async (bytes, token) => await stream.WriteAsync(bytes, token));
        var analyzer = deviceId == OrderCodes.Bs240 ? "BS-240" : "MAGLUMI";
        var outcome = deviceId == OrderCodes.Bs240
            ? await transmitter.SendFramesAsync(AstmFrames.Build(assays.Count > 0
                ? Bs240OrderReply.Build(ask.SampleId!, assays, DateTime.Now) : Bs240OrderReply.NotFound(DateTime.Now)), assays.Count > 0, ct)
            : await transmitter.SendAsync(assays.Count > 0 ? MaglumiOrderReply.Build(ask.Maglumi!, assays, DateTime.Now) : null, ct);
        var tube = ask.SampleId ?? "(unreadable)";
        var reason = found.Answer?.Detail is { Length: > 0 } d ? d : found.Detail;
        if (outcome == HostSendOutcome.Sent)
            GatewayDiagnostics.Write("Info", deviceId, "Orders", "ORDER_SENT", $"Tube {tube}: sent {string.Join(", ", assays)} to the analyzer.",
                found.Source == "HPM" ? reason : $"{found.Detail}", "Nothing to do. The analyzer runs these tests; results come back to HPM as usual.");
        else if (outcome == HostSendOutcome.NoOrdersSent)
            GatewayDiagnostics.Write("Warning", deviceId, "Orders", "ORDER_NONE", $"Tube {tube}: no tests sent to the analyzer.", reason,
                $"Check the tube in HPM (billed, collected and received in the lab) and that its tests are mapped to {analyzer} codes. Or select the tests on the analyzer by hand.");
        else
            GatewayDiagnostics.Write("Warning", deviceId, "Orders", "ORDER_NOT_DELIVERED", $"Tube {tube}: the analyzer did not take the test list ({outcome}).",
                outcome == HostSendOutcome.AnalyzerBusy ? "The analyzer started sending at the same moment." : "No ACK, or NAK, from the analyzer.",
                $"Read the barcode again on {analyzer}, or select the tests by hand.");
        if (ask.SampleId != null)
            try { await store.SaveOrderQueryAsync(ask.SampleId, ask.Specimen, found, outcome == HostSendOutcome.Sent ? assays : [], outcome.ToString(), ct); }
            catch (Npgsql.NpgsqlException) { }
        return transmitter.Leftover;
    }

    private sealed class Connection(TcpClient client, CancellationTokenSource cancel)
    {
        private volatile bool replaced;
        public TcpClient Client { get; } = client;
        public CancellationTokenSource Cancel { get; } = cancel;
        public Task Task { get; set; } = Task.CompletedTask;
        public bool Replaced => replaced;

        // Ends this connection on purpose; its handler then logs nothing more and leaves the status to the new one.
        public async Task CloseAsync()
        {
            replaced = true;
            try { Cancel.Cancel(); } catch (ObjectDisposedException) { }
            try { Client.Close(); } catch { }
            try { await Task.WaitAsync(TimeSpan.FromSeconds(10)); } catch { }
            Cancel.Dispose();
        }
    }

    private static void ProtocolFault(string deviceId, string detail) => GatewayDiagnostics.Write("Warning", deviceId, "Protocol", "FRAME_REJECTED",
        "ASTM frame rejected; NAK sent.", detail, "Match protocol/checksum settings to the analyzer. Check earlier errors and resend a completed sample.");

    private sealed class ReceiverState
    {
        public volatile string Status = "Listening";
        public volatile string Detail = "Waiting for device.";
        public volatile bool Connected;
        public void Set(string status, string detail, bool connected) => (Status, Detail, Connected) = (status, detail, connected);
    }
}
