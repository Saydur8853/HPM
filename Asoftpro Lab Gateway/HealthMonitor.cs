using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using Hpm.LabIntegration;
using Npgsql;

namespace Asoftpro.LabGateway;

/// <summary>A network adapter as the checks see it: its name, whether it is up, and its IPv4 addresses.</summary>
public sealed record AdapterInfo(string Name, bool Up, IReadOnlyList<AdapterAddress> Addresses);
public sealed record AdapterAddress(IPAddress Address, bool Duplicate);

/// <summary>A device's row in the gateway database, as the receiver last wrote it.</summary>
public sealed record DeviceState(string Status, bool Connected, DateTimeOffset? HeartbeatAt, DateTimeOffset? LastReceivedAt,
    DateTimeOffset? LastSavedAt, string Detail);

/// <summary>
/// Pure checks: from what the monitor gathered (adapters, ping, database rows) to a check with a plain cause and the
/// person's next step. Kept apart from the gathering so they can be tested without a network or a database.
/// </summary>
public static class HealthChecks
{
    public static GatewayHealthCheck LabAddress(string bindAddress, IReadOnlyList<AdapterInfo> adapters)
    {
        var check = new GatewayHealthCheck { Key = $"network:{bindAddress}", Title = $"Lab network IP {bindAddress} on this PC" };
        var ip = IPAddress.Parse(bindAddress);
        var owner = adapters.FirstOrDefault(a => a.Addresses.Any(x => x.Address.Equals(ip)));
        string Others() => string.Join("; ", adapters.Where(a => a.Up && a.Addresses.Count > 0)
            .Select(a => $"{a.Name} {string.Join(", ", a.Addresses.Select(x => x.Address))}"));
        if (owner is null)
        {
            check.Status = GatewayHealthStatus.Error;
            check.Detail = $"This PC does not have {bindAddress}, so the analyzers that send to it are not received. Adapters up now: {Fallback(Others())}.";
            check.Action = $"Connect the lab LAN cable to this PC and give its lab adapter the static IPv4 {bindAddress}. If the lab IP changed on purpose, set the new IP in Connection settings and on each analyzer.";
        }
        else if (!owner.Up)
        {
            check.Status = GatewayHealthStatus.Error;
            check.Detail = $"{bindAddress} is set on {owner.Name}, but that adapter is down (cable unplugged or switch off).";
            check.Action = $"Check the LAN cable of {owner.Name} and the lab switch.";
        }
        else if (owner.Addresses.First(x => x.Address.Equals(ip)).Duplicate)
        {
            check.Status = GatewayHealthStatus.Error;
            check.Detail = $"Another device on the lab network also uses {bindAddress} (IP conflict). Results can go to the wrong PC.";
            check.Action = $"Give the other device a different IP; the analyzers send to {bindAddress}.";
        }
        else check.Detail = $"Set on {owner.Name}, which is up.";
        return check;
    }

    public static GatewayHealthCheck Analyzer(LabDevice device, DeviceConnection settings, DeviceState? state, bool labAddressPresent,
        bool? reachable, DateTimeOffset now)
    {
        var check = new GatewayHealthCheck { Key = $"analyzer:{device.Id}", Title = $"{device.TabName} ({settings.DeviceAddress})" };
        var last = state?.LastReceivedAt is { } at ? $" Last message: {at.ToLocalTime():dd MMM HH:mm}." : " No message received yet.";
        if (!labAddressPresent)
        {
            check.Status = GatewayHealthStatus.Error;
            check.Detail = $"Not listening: this PC lacks the lab IP {settings.BindAddress}.{last}";
            check.Action = "Fix the lab network IP above; the gateway starts listening by itself as soon as the IP is back.";
        }
        else if (state is null || state.HeartbeatAt is not { } beat || now - beat > TimeSpan.FromMinutes(2))
        {
            check.Status = GatewayHealthStatus.Error;
            check.Detail = "The receiver for this analyzer is not running.";
            check.Action = "Restart the Asoftpro Lab Gateway Receiver service; if it stops again, send the Logs tab to support.";
        }
        else if (state.Status == "Error")
        {
            check.Status = GatewayHealthStatus.Error;
            check.Detail = $"{state.Detail}{last}";
            check.Action = $"Check that port {settings.Port} is free and allowed in the firewall; the receiver retries every 5 seconds.";
        }
        else if (state.Connected) check.Detail = $"Connected ({state.Status}).{last}";
        else if (reachable == false)
        {
            check.Status = GatewayHealthStatus.Warning;
            check.Detail = $"The analyzer PC {settings.DeviceAddress} does not answer on the lab network: it may be off, or its cable or IP changed.{last}";
            check.Action = $"Turn on the analyzer PC and check its LAN cable and IP ({settings.DeviceAddress}).";
        }
        else
        {
            check.Status = GatewayHealthStatus.Warning;
            check.Detail = $"The analyzer PC is on the network but is not connected to the gateway.{last}";
            check.Action = $"On the analyzer, set the LIS/host to {settings.BindAddress}, port {settings.Port}, with automatic upload on.";
        }
        return check;
    }

    public static GatewayHealthCheck Sync(HpmSyncSettings settings, GatewayHealthSync sync, string? blockedDetail, DateTimeOffset now)
    {
        var check = new GatewayHealthCheck { Key = "sync", Title = "HPM Sync (sending results to HPM)" };
        if (!settings.Enabled)
        {
            check.Status = GatewayHealthStatus.Error;
            check.Detail = $"Off: analyzer results stay on this PC and do not reach HPM. {sync.Pending} result(s) are waiting.";
            check.Action = "Open the HPM Sync tab, enter the HPM URL, Gateway ID and token, tick Enabled and save.";
        }
        else if (sync.Blocked > 0)
        {
            check.Status = GatewayHealthStatus.Warning;
            check.Detail = $"{sync.Blocked} result(s) were refused by HPM and need review. Latest: {Fallback(blockedDetail)}";
            check.Action = "Open the HPM Sync tab for the refused results: usually a sample ID that is not an HPM tube barcode.";
        }
        else if (sync.OldestPendingAt is { } oldest && now - oldest > TimeSpan.FromMinutes(10))
        {
            check.Status = GatewayHealthStatus.Warning;
            check.Detail = $"{sync.Pending} result(s) waiting since {oldest.ToLocalTime():dd MMM HH:mm}. {sync.Detail}";
            check.Action = "Check the internet on the lab PC and the HPM URL and token in the HPM Sync tab.";
        }
        else check.Detail = $"{sync.Sent} sent" + (sync.LastSentAt is { } sent ? $", last at {sent.ToLocalTime():dd MMM HH:mm}." : ".");
        return check;
    }

    /// <summary>What HPM answered to the previous report.</summary>
    public static GatewayHealthCheck Hpm(string host, HttpStatusCode? status, string? failure)
    {
        var check = new GatewayHealthCheck { Key = "hpm", Title = $"HPM server ({host})" };
        if (status == HttpStatusCode.OK) { check.Detail = "Reachable; the last status report was accepted."; return check; }
        if (status is null && failure is null) { check.Detail = "The first status report is being sent now."; return check; }
        check.Status = GatewayHealthStatus.Error;
        (check.Detail, check.Action) = status switch
        {
            null => ($"Cannot reach HPM: {failure}", "Check the internet on the lab PC."),
            HttpStatusCode.Unauthorized => ("HPM refused the Gateway ID or token (HTTP 401).", "Copy the Gateway ID and token again from HPM Lab Gateway Setup into the HPM Sync tab; make sure the lab PC is enabled there."),
            HttpStatusCode.Forbidden => ("HPM refused: the Diagnostics module is not licensed (HTTP 403).", "Ask the App Owner to enable Diagnostics."),
            HttpStatusCode.NotFound => ("HPM has no status endpoint at this URL (HTTP 404): wrong URL or an older HPM.", "Check the HPM URL in the HPM Sync tab."),
            _ => ($"HPM answered HTTP {(int)status}.", "Check the HPM URL; if it repeats, contact support.")
        };
        return check;
    }

    /// <summary>A lab PC that sleeps on AC power stops receiving: the analyzers' results in that time are lost.</summary>
    public static GatewayHealthCheck Power(int? acSleepMinutes)
    {
        var check = new GatewayHealthCheck { Key = "power", Title = "Sleep on AC power" };
        if (acSleepMinutes is null) { check.Detail = "Windows did not report the sleep setting."; return check; }
        if (acSleepMinutes == 0) { check.Detail = "Never sleeps on AC power."; return check; }
        check.Status = GatewayHealthStatus.Warning;
        check.Detail = $"This PC goes to sleep after {acSleepMinutes} minutes on AC power. While it sleeps, analyzer results are not received.";
        check.Action = "Open a device's Connection window and save (this turns sleep off), or set Sleep to Never in Windows power settings.";
        return check;
    }

    public static string Fallback(string? text) => string.IsNullOrWhiteSpace(text) ? "none" : text;

    /// <summary>Cuts every text to the contract's limits so a long Windows message never makes the report invalid.</summary>
    public static void Clip(GatewayHealthReport report)
    {
        static string C(string? value, int max) => value is null ? "" : value.Length <= max ? value : value[..(max - 1)] + "…";
        report.Version = C(report.Version, 20); report.MachineName = C(report.MachineName, 100);
        report.Checks = report.Checks.Take(40).ToList();
        foreach (var c in report.Checks)
        { c.Key = C(c.Key, 60); c.Title = C(c.Title, 120); c.Detail = C(c.Detail, 600); c.Action = C(c.Action, 600); c.AutoFixed = C(c.AutoFixed, 300); }
        report.Devices = report.Devices.Take(12).ToList();
        foreach (var d in report.Devices)
        { d.DeviceId = C(d.DeviceId, 40); d.Name = C(d.Name, 100); d.Listener = C(d.Listener, 60); d.DeviceAddress = C(d.DeviceAddress, 45); d.ConnectionStatus = C(d.ConnectionStatus, 40); d.Detail = C(d.Detail, 600); }
        report.Sync.Detail = C(report.Sync.Detail, 600);
        report.RecentProblems = report.RecentProblems.TakeLast(30).ToList();
        foreach (var p in report.RecentProblems)
        { p.Level = C(p.Level, 10); p.Device = C(p.Device, 40); p.Code = C(p.Code, 60); p.Message = C(p.Message, 300); p.Detail = C(p.Detail, 600); }
    }
}

/// <summary>
/// Runs inside the receiver service: every 15 seconds (the portal's status card reads the result), and at once when the network changes, it checks the lab network,
/// each analyzer, the gateway database and HPM Sync, fixes what is safe to fix on its own (DNS cache, a stopped
/// database service, results waiting on a long retry while HPM is reachable), logs each problem when it starts and
/// when it ends, and sends the report to HPM for the App Owner's Lab Gateway Status page once a minute, or at once when
/// the overall status changes.
/// </summary>
public sealed class HealthMonitor(GatewayConfig config, HttpClient http)
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan PublishInterval = TimeSpan.FromMinutes(1);
    public static DateTimeOffset StartedAt { get; } = new(System.Diagnostics.Process.GetCurrentProcess().StartTime.ToUniversalTime());
    private readonly Dictionary<string, string> lastStatus = [];
    private HttpStatusCode? lastHttp;
    private string? lastFailure;
    private DateTimeOffset lastPublishedAt = DateTimeOffset.MinValue;
    private string? lastPublishedOverall;

    public static async Task RunAsync(GatewayConfig config, CancellationToken ct)
    {
        using var http = HpmSyncWorker.CreateClient();
        var monitor = new HealthMonitor(config, http);
        using var wake = new SemaphoreSlim(0, 1);
        void Changed(object? sender, EventArgs e) { try { if (wake.CurrentCount == 0) wake.Release(); } catch (ObjectDisposedException) { } }
        NetworkChange.NetworkAddressChanged += Changed;
        NetworkChange.NetworkAvailabilityChanged += Changed;
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(15), ct); // Let the listeners open first.
            while (!ct.IsCancellationRequested)
            {
                try { await monitor.RunOnceAsync(ct); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
                catch (Exception error)
                {
                    GatewayDiagnostics.Error("Gateway", "Health", "HEALTH_CHECK_FAILED", error, "The self-check retries in 15 seconds. Contact support if it repeats.");
                }
                if (await wake.WaitAsync(Interval, ct))
                    await Task.Delay(TimeSpan.FromSeconds(5), ct); // A network change comes in bursts: check once it settles.
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally
        {
            NetworkChange.NetworkAddressChanged -= Changed;
            NetworkChange.NetworkAvailabilityChanged -= Changed;
        }
    }

    public async Task<GatewayHealthReport> RunOnceAsync(CancellationToken ct)
    {
        var report = await CheckAsync(ct);
        LogChanges(report);
        await SaveSnapshotAsync(report, ct);
        // HPM's own answer is left out of the trigger: a refused report would otherwise change the status and resend at once.
        var trigger = GatewayHealthStatus.Worst(report.Checks.Where(c => c.Key != "hpm").Select(c => c.Status));
        if (DateTimeOffset.UtcNow - lastPublishedAt >= PublishInterval || trigger != lastPublishedOverall)
        {
            await PublishAsync(report, ct);
            (lastPublishedAt, lastPublishedOverall) = (DateTimeOffset.UtcNow, trigger);
        }
        return report;
    }

    public async Task<GatewayHealthReport> CheckAsync(CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var version = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0";
        var report = new GatewayHealthReport { Version = version, MachineName = Environment.MachineName, GeneratedAt = now, RunningSince = StartedAt };
        report.Checks.Add(new GatewayHealthCheck { Key = "service", Title = "Gateway receiver service", Detail = $"Running since {StartedAt.ToLocalTime():dd MMM HH:mm}, version {version}." });

        // Database first: the device and sync checks read it.
        var states = new Dictionary<string, DeviceState>();
        string? blockedDetail = null;
        var database = new GatewayHealthCheck { Key = "database", Title = "Gateway database (PostgreSQL)" };
        try { (states, blockedDetail) = await ReadDatabaseAsync(report.Sync, ct); database.Detail = "Connected."; }
        catch (Exception error) when (error is NpgsqlException or System.TimeoutException or InvalidOperationException)
        {
            database.AutoFixed = TryStartDatabase();
            try { (states, blockedDetail) = await ReadDatabaseAsync(report.Sync, ct); database.Detail = "Connected after the service was started."; }
            catch (Exception again) when (again is NpgsqlException or System.TimeoutException or InvalidOperationException)
            {
                database.Status = GatewayHealthStatus.Error;
                database.Detail = SafeError.Describe(again);
                database.Action = $"Start the {config.DatabaseService ?? "PostgreSQL"} service in Windows Services; results cannot be saved meanwhile.";
            }
        }
        report.Checks.Add(database);

        var adapters = ReadAdapters();
        var devices = config.Connections.Where(c => c.Settings.Enabled).ToList();
        var present = new Dictionary<string, bool>();
        foreach (var bind in devices.Select(d => d.Settings.BindAddress).Distinct())
        {
            var check = HealthChecks.LabAddress(bind, adapters);
            var ip = IPAddress.Parse(bind);
            present[bind] = adapters.Any(a => a.Up && a.Addresses.Any(x => x.Address.Equals(ip)));
            report.Checks.Add(check);
        }
        foreach (var (id, settings) in devices)
        {
            var device = DeviceCatalog.All.First(d => d.Id == id);
            var state = states.GetValueOrDefault(id);
            bool? reachable = present[settings.BindAddress] && state?.Connected != true ? await PingAsync(settings.DeviceAddress) : null;
            report.Checks.Add(database.Status == GatewayHealthStatus.Ok
                ? HealthChecks.Analyzer(device, settings, state, present[settings.BindAddress], reachable, now)
                : new GatewayHealthCheck { Key = $"analyzer:{id}", Title = $"{device.TabName} ({settings.DeviceAddress})", Status = GatewayHealthStatus.Warning,
                    Detail = "State unknown while the gateway database is not reachable." });
            report.Devices.Add(new GatewayHealthDevice
            {
                DeviceId = id, Name = device.TabName, Listener = $"{settings.BindAddress}:{settings.Port}", DeviceAddress = settings.DeviceAddress,
                ConnectionStatus = state?.Status ?? "", Connected = state?.Connected == true, Reachable = reachable,
                LastReceivedAt = state?.LastReceivedAt, LastSavedAt = state?.LastSavedAt, Detail = state?.Detail ?? ""
            });
        }

        report.Sync.Enabled = config.HpmSync.Enabled;
        var sync = HealthChecks.Sync(config.HpmSync, report.Sync, blockedDetail, now);
        if (config.HpmSync.CanReachHpm)
        {
            var host = config.HpmSync.HealthEndpoint.Host;
            report.Checks.Add(await InternetAsync(host, ct));
            report.Checks.Add(HealthChecks.Hpm(host, lastHttp, lastFailure));
            // HPM answered the last report: results on a long retry wait (after an outage) go now instead.
            if (config.HpmSync.Enabled && lastHttp == HttpStatusCode.OK && database.Status == GatewayHealthStatus.Ok)
                sync.AutoFixed = await RetryWaitingNowAsync(ct);
        }
        report.Checks.Add(sync);

        if (GatewayDiagnostics.Current?.LastFailure is { } logFailure)
            report.Checks.Add(new GatewayHealthCheck { Key = "logs", Title = "Gateway log files", Status = GatewayHealthStatus.Warning, Detail = logFailure, Action = "Free disk space on the lab PC." });
        report.Checks.Add(Disk());
        if (devices.Count > 0) report.Checks.Add(HealthChecks.Power(PowerSettings.AcSleepMinutes()));

        report.RecentProblems = (GatewayDiagnostics.Current?.RecentProblems() ?? []).Select(e => new GatewayHealthProblem
        { Time = e.Time, Level = e.Level, Device = e.Device, Code = e.Code, Message = e.Message, Detail = e.Detail }).ToList();
        report.Overall = GatewayHealthStatus.Worst(report.Checks.Select(c => c.Status));
        HealthChecks.Clip(report);
        return report;
    }

    private async Task SaveSnapshotAsync(GatewayHealthReport report, CancellationToken ct)
    {
        try { await new GatewayStore(config).SaveHealthSnapshotAsync(System.Text.Json.JsonSerializer.Serialize(report, StatusIndicator.Json), ct); }
        catch (Exception error) when (error is NpgsqlException or System.TimeoutException or InvalidOperationException)
        { } // The database check in the same report already says the database is unreachable.
    }

    private async Task<(Dictionary<string, DeviceState>, string?)> ReadDatabaseAsync(GatewayHealthSync sync, CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(config.ConnectionString);
        await db.OpenAsync(ct);
        var states = new Dictionary<string, DeviceState>();
        await using (var cmd = new NpgsqlCommand("SELECT id,connection_status,connected,heartbeat_at,last_received_at,last_saved_at,detail FROM devices", db))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct))
                states[r.GetString(0)] = new DeviceState(r.GetString(1), r.GetBoolean(2), Time(r, 3), Time(r, 4), Time(r, 5), r.GetString(6));
        await using (var cmd = new NpgsqlCommand("""
            SELECT count(*) FILTER (WHERE hpm_sent_at IS NULL AND NOT sync_blocked),
                   count(*) FILTER (WHERE sync_blocked),
                   count(*) FILTER (WHERE hpm_sent_at IS NOT NULL),
                   min(received_at) FILTER (WHERE hpm_sent_at IS NULL AND NOT sync_blocked),
                   max(hpm_sent_at),
                   (SELECT sync_detail FROM results WHERE sync_blocked ORDER BY id DESC LIMIT 1),
                   (SELECT detail FROM hpm_sync_state WHERE id=1)
            FROM results
            """, db))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
        {
            await r.ReadAsync(ct);
            sync.Pending = (int)r.GetInt64(0); sync.Blocked = (int)r.GetInt64(1); sync.Sent = (int)r.GetInt64(2);
            sync.OldestPendingAt = Time(r, 3); sync.LastSentAt = Time(r, 4);
            sync.Detail = r.IsDBNull(6) ? "" : r.GetString(6);
            return (states, r.IsDBNull(5) ? null : r.GetString(5));
        }
    }

    private static DateTimeOffset? Time(NpgsqlDataReader r, int i) =>
        r.IsDBNull(i) ? null : new DateTimeOffset(DateTime.SpecifyKind(r.GetDateTime(i), DateTimeKind.Utc));

    private string TryStartDatabase()
    {
        if (string.IsNullOrWhiteSpace(config.DatabaseService)) return "";
        try
        {
            using var service = new ServiceController(config.DatabaseService);
            if (service.Status != ServiceControllerStatus.Stopped) return "";
            service.Start();
            service.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30));
            GatewayDiagnostics.Write("Warning", "Gateway", "Health", "DATABASE_STARTED", "The gateway database service was stopped; it was started.", config.DatabaseService);
            return $"Started the stopped {config.DatabaseService} service.";
        }
        catch (Exception error) when (error is InvalidOperationException or System.ServiceProcess.TimeoutException or System.ComponentModel.Win32Exception)
        { return ""; }
    }

    private async Task<string> RetryWaitingNowAsync(CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(config.ConnectionString);
        await db.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            "UPDATE results SET sync_next_at=now() WHERE hpm_sent_at IS NULL AND NOT sync_blocked AND sync_next_at>now()+interval '30 seconds'", db);
        var count = await cmd.ExecuteNonQueryAsync(ct);
        return count > 0 ? $"HPM is reachable again: {count} waiting result(s) sent now instead of after the retry delay." : "";
    }

    private async Task<GatewayHealthCheck> InternetAsync(string host, CancellationToken ct)
    {
        var check = new GatewayHealthCheck { Key = "internet", Title = $"Internet and DNS ({host})" };
        if (await ResolvesAsync(host, ct)) { check.Detail = "The HPM address resolves."; return check; }
        if (FlushDns() && await ResolvesAsync(host, ct))
        {
            check.Detail = "The HPM address resolves after the DNS cache was cleared.";
            check.AutoFixed = "Cleared the Windows DNS cache (ipconfig /flushdns).";
            GatewayDiagnostics.Write("Warning", "Gateway", "Health", "DNS_FLUSHED", "HPM address did not resolve; the DNS cache was cleared and it works again.", host);
            return check;
        }
        check.Status = GatewayHealthStatus.Error;
        check.Detail = $"{host} cannot be resolved: this PC has no internet, or its DNS is not working. The DNS cache was cleared without effect.";
        check.Action = "Check the internet connection (Wi-Fi or router) of the lab PC.";
        return check;
    }

    private static async Task<bool> ResolvesAsync(string host, CancellationToken ct)
    {
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(5));
            return (await Dns.GetHostAddressesAsync(host, deadline.Token)).Length > 0;
        }
        catch (Exception error) when (error is System.Net.Sockets.SocketException or OperationCanceledException && !ct.IsCancellationRequested) { return false; }
    }

    [DllImport("dnsapi.dll", EntryPoint = "DnsFlushResolverCache")]
    private static extern bool DnsFlushResolverCache();

    private static bool FlushDns()
    {
        try { return DnsFlushResolverCache(); }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException) { return false; }
    }

    private static async Task<bool?> PingAsync(string address)
    {
        try
        {
            using var ping = new Ping();
            return (await ping.SendPingAsync(IPAddress.Parse(address), 1500)).Status == IPStatus.Success;
        }
        catch (PingException) { return null; }
    }

    private static IReadOnlyList<AdapterInfo> ReadAdapters()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .Select(n => new AdapterInfo(n.Name, n.OperationalStatus == OperationalStatus.Up,
                    n.GetIPProperties().UnicastAddresses
                        .Where(a => a.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !IPAddress.IsLoopback(a.Address)
                            && !a.Address.ToString().StartsWith("169.254.", StringComparison.Ordinal))
                        .Select(a => new AdapterAddress(a.Address, OperatingSystem.IsWindows() && a.DuplicateAddressDetectionState == DuplicateAddressDetectionState.Duplicate))
                        .ToList()))
                .ToList();
        }
        catch (NetworkInformationException) { return []; }
    }

    private static GatewayHealthCheck Disk()
    {
        var check = new GatewayHealthCheck { Key = "disk", Title = "Free disk space" };
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(GatewayConfig.Root)!);
            var freeGb = drive.AvailableFreeSpace / 1024d / 1024 / 1024;
            check.Detail = $"{freeGb:0.0} GB free on {drive.Name}.";
            if (freeGb < 1)
            {
                check.Status = GatewayHealthStatus.Warning;
                check.Action = "Free disk space: the gateway database and logs need room to keep results.";
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { check.Detail = "Could not read the drive."; }
        return check;
    }

    // Each problem is logged once when it starts and once when it ends, not every minute.
    private void LogChanges(GatewayHealthReport report)
    {
        foreach (var check in report.Checks)
        {
            var before = lastStatus.GetValueOrDefault(check.Key, GatewayHealthStatus.Ok);
            lastStatus[check.Key] = check.Status;
            if (before == check.Status) continue;
            if (check.Status == GatewayHealthStatus.Ok)
                GatewayDiagnostics.Write("Info", "Gateway", "Health", "CHECK_RECOVERED", $"Resolved: {check.Title}.", check.Detail);
            else
                GatewayDiagnostics.Write(check.Status, "Gateway", "Health", "CHECK_FAILED", $"Problem: {check.Title}.", check.Detail, check.Action);
        }
    }

    private async Task PublishAsync(GatewayHealthReport report, CancellationToken ct)
    {
        if (!config.HpmSync.CanReachHpm) { lastHttp = null; lastFailure = "HPM URL, Gateway ID or token is not set."; return; }
        if (!report.IsValid())
        {
            GatewayDiagnostics.Write("Error", "Gateway", "Health", "HEALTH_REPORT_INVALID", "The status report could not be built within HPM's limits.", "", "Contact support.");
            return;
        }
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(20));
            using var request = new HttpRequestMessage(HttpMethod.Post, config.HpmSync.HealthEndpoint);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.HpmSync.ApiToken);
            request.Headers.Add("X-Gateway-Id", config.HpmSync.GatewayId.ToString());
            request.Content = JsonContent.Create(report);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            lastHttp = response.StatusCode;
            lastFailure = null;
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            lastHttp = null;
            lastFailure = error is OperationCanceledException ? "no answer within 20 seconds" : SafeError.Describe(error);
        }
    }
}
