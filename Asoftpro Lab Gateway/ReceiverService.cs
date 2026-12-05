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
        stop = new CancellationTokenSource();
        worker = Task.Run(() => RunAsync(stop.Token));
    }
    protected override void OnStop()
    {
        stop?.Cancel();
        try { worker?.Wait(TimeSpan.FromSeconds(15)); } catch { }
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
        using var heartbeatStop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var state = new ReceiverState();
        var heartbeat = Task.Run(async () =>
        {
            while (!heartbeatStop.IsCancellationRequested)
            {
                try { await store.StatusAsync(state.Status, state.Detail, state.Connected, heartbeatStop.Token); }
                catch (Npgsql.NpgsqlException) { /* Keep retrying when PostgreSQL recovers. */ }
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
                    // An unrelated peer must not be presented as a connected analyzer.
                    continue;
                }
                client.NoDelay = true;
                state.Set("TCP connected", "Expected PC connected; waiting for a complete result message.", true);
                await store.StatusAsync(state.Status, state.Detail, true, ct);
                try
                {
                    await using var stream = client.GetStream();
                    var receivedMessage = false;
                    var session = new AstmSession(deviceId == "BC760" || settings.FrameMode == "StandardChecksum", async (message, token) =>
                    {
                        if (deviceId == "BC760") message = new System.Text.UTF8Encoding(false, true).GetString(System.Text.Encoding.Latin1.GetBytes(message));
                        await store.SaveMessageAsync(message, token);
                        receivedMessage = true;
                        state.Set("Connected", "ASTM message stored. Review received results and raw-message status.", true);
                    }, async (b, token) => await stream.WriteAsync(new byte[] { b }, token), store.StageFrameAsync, mindrayChecksum: deviceId == "BC760");
                    var chemistry = deviceId == "BS240" ? new Bs240Session(async (message, token) =>
                    {
                        await store.SaveMessageAsync(message, token); receivedMessage = true;
                        state.Set("Connected", "BS-240 message stored. Review results and raw-message status.", true);
                    }, async (bytes, token) => await stream.WriteAsync(bytes, token), store.StageFrameAsync) : null;
                    var buffer = new byte[8192];
                    while (!ct.IsCancellationRequested)
                    {
                        using var readDeadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        if (chemistry?.InTransmission ?? session.InTransmission) readDeadline.CancelAfter(TimeSpan.FromSeconds(30));
                        var count = await stream.ReadAsync(buffer, readDeadline.Token);
                        if (count == 0) break;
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
                { state.Set("Protocol timeout", "Incomplete transmission discarded; analyzer must resend.", false); }
                catch (Exception e) when (e is IOException or SocketException or InvalidDataException or Npgsql.NpgsqlException or System.Text.DecoderFallbackException)
                { state.Set("Error", SafeError.Describe(e), false); }
                finally
                {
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

    private sealed class ReceiverState
    {
        public volatile string Status = "Listening";
        public volatile string Detail = "Waiting for device.";
        public volatile bool Connected;
        public void Set(string status, string detail, bool connected) => (Status, Detail, Connected) = (status, detail, connected);
    }
}
