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
                await Task.WhenAll(config.Connections.Select(c => RunDeviceLoopAsync(config, c.Id, c.Settings, ct))
                    .Append(HpmSyncWorker.RunAsync(config, ct)));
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
        while (!ct.IsCancellationRequested)
        {
            try { await RunDeviceListenerAsync(settings, store, id, ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception error)
            {
                GatewayDiagnostics.Error(id, "Receiver", "LISTENER_FAILED", error, "Check the lab adapter IP, listener port, firewall and PostgreSQL. Receiver retries in 5 seconds.");
                try { await store.StatusAsync("Error", SafeError.Describe(error), false, ct); } catch { }
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
            }
        }
    }

    public static Task RunListenerAsync(GatewayConfig config, GatewayStore store, CancellationToken ct)
        => RunDeviceListenerAsync(config.GetDevice("MAGLUMI800"), store, "MAGLUMI800", ct);

    public static async Task RunDeviceListenerAsync(DeviceConnection settings, GatewayStore store, string deviceId, CancellationToken ct)
    {
        if (!settings.Enabled)
        {
            while (!ct.IsCancellationRequested)
            {
                await store.StatusAsync("Not configured", "Devices can be configured later in Connection settings. No device listener is open.", false, ct);
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
            }
            return;
        }
        var listener = new TcpListener(IPAddress.Parse(settings.BindAddress), settings.Port);
        listener.Start(4);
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
        try
        {
            while (!ct.IsCancellationRequested)
            {
                state.Set("Listening", "Waiting for the configured device PC.", false);
                await store.StatusAsync(state.Status, state.Detail, false, ct);
                using var client = await listener.AcceptTcpClientAsync(ct);
                var remote = ((IPEndPoint)client.Client.RemoteEndPoint!).Address;
                if (!remote.Equals(IPAddress.Parse(settings.DeviceAddress)))
                {
                    GatewayDiagnostics.Write("Warning", deviceId, "Connection", "PEER_REJECTED", "Connection rejected: unexpected analyzer IP.",
                        $"Received {remote}; configured {settings.DeviceAddress}.", "Correct Device PC IP in this device's Connection settings; do not enter the Gateway PC IP there.");
                    // An unrelated peer must not be presented as a connected analyzer.
                    continue;
                }
                client.NoDelay = true;
                state.Set("TCP connected", "Expected PC connected; waiting for a complete result message.", true);
                await store.StatusAsync(state.Status, state.Detail, true, ct);
                GatewayDiagnostics.Write("Info", deviceId, "Connection", "TCP_CONNECTED", "Analyzer TCP connection accepted.",
                    $"Peer {remote}; port {settings.Port}.", "TCP connected alone does not mean a result was sent. Check automatic upload or resend one completed sample.");
                var receivedBytes = 0L;
                var receivedMessage = false;
                try
                {
                    await using var stream = client.GetStream();
                    var session = new AstmSession(deviceId == "BC760" || settings.FrameMode == "StandardChecksum", async (message, token) =>
                    {
                        if (deviceId == "BC760") message = new System.Text.UTF8Encoding(false, true).GetString(System.Text.Encoding.Latin1.GetBytes(message));
                        await store.SaveMessageAsync(message, token);
                        receivedMessage = true;
                        state.Set("Connected", "ASTM message stored. Review received results and raw-message status.", true);
                    }, async (b, token) => await stream.WriteAsync(new byte[] { b }, token), store.StageFrameAsync, mindrayChecksum: deviceId == "BC760",
                        reportFault: detail => ProtocolFault(deviceId, detail));
                    var chemistry = deviceId == "BS240" ? new Bs240Session(async (message, token) =>
                    {
                        await store.SaveMessageAsync(message, token); receivedMessage = true;
                        state.Set("Connected", "BS-240 message stored. Review results and raw-message status.", true);
                    }, async (bytes, token) => await stream.WriteAsync(bytes, token), store.StageFrameAsync,
                        detail => ProtocolFault(deviceId, detail)) : null;
                    var buffer = new byte[8192];
                    while (!ct.IsCancellationRequested)
                    {
                        using var readDeadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        if (chemistry?.InTransmission ?? session.InTransmission) readDeadline.CancelAfter(TimeSpan.FromSeconds(30));
                        var count = await stream.ReadAsync(buffer, readDeadline.Token);
                        if (count == 0) break;
                        receivedBytes += count;
                        state.Set("Receiving", "Processing result transmission.", true);
                        if (chemistry != null) await chemistry.FeedAsync(buffer.AsMemory(0, count), ct);
                        else await session.FeedAsync(buffer.AsMemory(0, count), ct);
                        if (!(chemistry?.InTransmission ?? session.InTransmission))
                            state.Set(receivedMessage ? "Connected" : "TCP connected", receivedMessage
                                ? "Transmission finished. Waiting for the next result."
                                : "Expected PC connected; waiting for a complete result message.", true);
                    }
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    state.Set("Protocol timeout", "Incomplete transmission discarded; analyzer must resend.", false);
                    GatewayDiagnostics.Write("Error", deviceId, "Protocol", "TRANSMISSION_TIMEOUT", state.Detail,
                        $"Received {receivedBytes} bytes.", "Check protocol/framing settings and resend the completed sample. Partial results were not published.");
                }
                catch (Exception e) when (e is IOException or SocketException or InvalidDataException or Npgsql.NpgsqlException or System.Text.DecoderFallbackException)
                {
                    state.Set("Error", SafeError.Describe(e), false);
                    GatewayDiagnostics.Error(deviceId, "Receiver", "TRANSMISSION_FAILED", e, "Check protocol, checksum/framing and PostgreSQL. Review Messages before resending the sample.");
                }
                finally
                {
                    if (!ct.IsCancellationRequested && !receivedMessage)
                        GatewayDiagnostics.Write("Warning", deviceId, "Connection", receivedBytes == 0 ? "NO_DATA" : "INCOMPLETE_MESSAGE",
                            receivedBytes == 0 ? "Analyzer disconnected without sending result data." : "Analyzer disconnected without a complete saved message.",
                            $"Received {receivedBytes} bytes; framing {settings.FrameMode}.",
                            "Check the analyzer's automatic upload, completed sample selection and protocol/checksum settings; resend one sample.");
                    await store.StatusAsync("Disconnected", state.Detail, false, ct);
                }
            }
        }
        finally
        {
            listener.Stop(); heartbeatStop.Cancel();
            try { await heartbeat; } catch (OperationCanceledException) { }
            try { await store.StatusAsync("Stopped", "Receiver service stopped.", false, CancellationToken.None); } catch { }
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
