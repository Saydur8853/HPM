using System.Text.Json;
using Hpm.LabIntegration;

namespace Asoftpro.LabGateway;

/// <summary>The colour of a tab dot or a status row.</summary>
public enum Light { Grey, Green, Amber, Red }

/// <summary>One line of the status card: what was checked, what was found and its colour.</summary>
public sealed record StatusRow(string Label, string Value, Light Light);

/// <summary>What the portal shows for one analyzer: the tab dot, a headline, the checks and the next step.</summary>
/// <param name="Alert">Worth a tray notification: a red state, or an analyzer that has stayed unconnected for over 2 minutes.</param>
public sealed record DeviceIndicator(Light Light, string Headline, IReadOnlyList<StatusRow> Rows, string Action, bool Alert = false);

/// <summary>A device's row in the gateway database, as the portal reads it every few seconds.</summary>
public sealed record DeviceRowState(string Status, bool Connected, DateTimeOffset? HeartbeatAt, DateTimeOffset? ConnectedSince,
    DateTimeOffset? LastReceivedAt, DateTimeOffset? LastSavedAt, string Detail,
    DateTimeOffset? DisconnectedAt = null, DateTimeOffset? OutageFrom = null, DateTimeOffset? OutageTo = null,
    DateTimeOffset? FlappingUntil = null, int FlapCount = 0);

/// <summary>
/// Pure rules from the receiver's device row and the service's latest self-check to a colour and plain words,
/// kept apart from WPF so they can be tested. The receiver row is fresh (5 seconds); the self-check adds what only
/// the service can see (lab IP on the adapter, IP conflict, ping to the analyzer PC, HPM answer).
/// </summary>
public static class StatusIndicator
{
    public static readonly TimeSpan ReceiverStale = TimeSpan.FromSeconds(20);
    public static readonly TimeSpan HealthStale = TimeSpan.FromMinutes(3);
    /// <summary>An analyzer that sent within this time counts as receiving, even after a quiet reconnect.</summary>
    public static readonly TimeSpan RecentMessage = TimeSpan.FromHours(12);
    /// <summary>How long an analyzer may stay unconnected (while its PC answers) before the tray warns.</summary>
    public static readonly TimeSpan NotConnectedAlert = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan OutageRowFor = TimeSpan.FromHours(24), OutageActionFor = TimeSpan.FromHours(2);
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string Hex(Light light) => light switch
    {
        Light.Green => "#1FAE5B", Light.Amber => "#E89B00", Light.Red => "#D43C3C", _ => "#9AA7B4"
    };

    public static GatewayHealthReport? ParseHealth(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<GatewayHealthReport>(json, Json); }
        catch (JsonException) { return null; }
    }

    private static GatewayHealthReport? Fresh(GatewayHealthReport? health, DateTimeOffset now) =>
        health is not null && now - health.GeneratedAt <= HealthStale ? health : null;

    private static string Time(DateTimeOffset at, DateTimeOffset now) =>
        at.ToLocalTime().Date == now.ToLocalTime().Date ? at.ToLocalTime().ToString("HH:mm") : at.ToLocalTime().ToString("dd MMM HH:mm");

    public static DeviceIndicator ForDevice(LabDevice device, DeviceConnection settings, DeviceRowState? state, GatewayHealthReport? health, DateTimeOffset now)
    {
        if (!device.DriverAvailable)
            return new(Light.Grey, "Driver not available yet", [], "");
        if (!settings.Enabled)
            return new(Light.Grey, "Not configured", [], "Click Connection and enter this PC's lab IP, the analyzer PC IP and the port.");

        health = Fresh(health, now);
        var lab = health?.Checks.FirstOrDefault(c => c.Key == $"network:{settings.BindAddress}");
        var analyzer = health?.Checks.FirstOrDefault(c => c.Key == $"analyzer:{device.Id}");
        var reachable = health?.Devices.FirstOrDefault(d => d.DeviceId == device.Id)?.Reachable;
        var receiverRunning = state?.HeartbeatAt is { } beat && now - beat <= ReceiverStale && state.Status is not ("Stopped");
        var receiverError = receiverRunning && state!.Status == "Error";
        var connected = receiverRunning && state!.Connected;
        var receivedOnThisConnection = connected && state!.LastReceivedAt is { } got && state.ConnectedSince is { } since && got >= since;
        var receivedRecently = state?.LastReceivedAt is { } last && now - last <= RecentMessage;
        var waitingForLabIp = receiverRunning && state!.Status == "Waiting for lab IP";
        var flapping = state?.FlappingUntil is { } flapUntil && flapUntil > now;
        var downFor = !connected && state?.DisconnectedAt is { } down ? now - down : (TimeSpan?)null;
        var outage = state is { OutageFrom: { } of, OutageTo: { } ot } && now - ot <= OutageRowFor ? LinkTracker.Span(of, ot) : null;
        var recentOutage = outage is not null && now - state!.OutageTo!.Value <= OutageActionFor;

        var rows = new List<StatusRow>();
        // 1. The lab IP the analyzers send to.
        if (lab is null) rows.Add(new($"Lab IP {settings.BindAddress} on this PC", "Checking…", Light.Grey));
        else if (lab.Status == GatewayHealthStatus.Ok) rows.Add(new($"Lab IP {settings.BindAddress} on this PC", "Present", Light.Green));
        else rows.Add(new($"Lab IP {settings.BindAddress} on this PC",
            lab.Detail.Contains("IP conflict", StringComparison.Ordinal) ? "IP conflict with another device"
            : lab.Detail.Contains("adapter is down", StringComparison.Ordinal) ? "Adapter down (cable or switch)"
            : "Missing on this PC", Light.Red));
        // 2. The receiver.
        rows.Add(new($"Receiver on port {settings.Port}",
            !receiverRunning ? "Not running" : receiverError ? "Error" : waitingForLabIp ? "Waiting for lab IP" : "Listening",
            !receiverRunning || receiverError || waitingForLabIp ? Light.Red : Light.Green));
        // 3. The analyzer PC on the network.
        rows.Add(new($"Analyzer {settings.DeviceAddress} on the network",
            connected ? "Answering" : reachable == true ? "Answers ping" : reachable == false ? "No answer" : "Unknown",
            connected || reachable == true ? Light.Green : reachable == false ? Light.Red : Light.Grey));
        // 4. The connection.
        rows.Add(new("Analyzer connection",
            connected ? state!.ConnectedSince is { } from ? $"Connected since {Time(from, now)}" : "Connected"
            : state?.DisconnectedAt is { } lost ? $"Not connected since {Time(lost, now)}" : "Not connected",
            connected ? Light.Green : Light.Amber));
        if (flapping) rows.Add(new("Reconnects in 10 minutes", state!.FlapCount.ToString(), Light.Red));
        if (outage is not null) rows.Add(new("Last disconnection", outage, Light.Amber));
        // 5. Data.
        rows.Add(new("Last message", state?.LastReceivedAt is { } msg ? Time(msg, now) : "None yet",
            receivedOnThisConnection || receivedRecently ? Light.Green : Light.Grey));
        rows.Add(new("Last result saved", state?.LastSavedAt is { } saved ? Time(saved, now) : "None yet",
            state?.LastSavedAt is { } s && now - s <= RecentMessage ? Light.Green : Light.Grey));
        // 6. HPM.
        var (syncLight, syncText, _) = Sync(health);
        rows.Add(new("Sending to HPM", syncText, syncLight));

        Light light; string headline; string action;
        if (!receiverRunning)
        {
            (light, headline) = (Light.Red, "The receiver is not running");
            action = "Restart the Asoftpro Lab Gateway Receiver service (Windows Services). If it stops again, send the Logs tab to support.";
        }
        else if (receiverError)
        {
            (light, headline) = (Light.Red, "Receiver error: " + state!.Detail);
            action = analyzer?.Action is { Length: > 0 } a1 ? a1 : $"Check that port {settings.Port} is free and allowed in the firewall; the receiver retries every 5 seconds.";
        }
        else if (waitingForLabIp)
        {
            (light, headline) = (Light.Red, $"This PC does not have the lab IP {settings.BindAddress}: waiting for it to come back");
            action = lab?.Action is { Length: > 0 } a3 ? a3 : "Connect the lab LAN cable and check the switch. The receiver reopens by itself as soon as the IP is back.";
        }
        else if (lab is not null && lab.Status != GatewayHealthStatus.Ok)
        {
            (light, headline) = (Light.Red, lab.Detail);
            action = lab.Action;
        }
        else if (flapping)
        {
            (light, headline) = (Light.Red, $"The connection keeps dropping: {state!.FlapCount} reconnects in 10 minutes");
            action = $"Usually another PC also uses the lab IP {settings.BindAddress}, a loose LAN cable or a failing switch port. Make sure only this PC uses {settings.BindAddress} and reseat the cables.";
        }
        else if (connected && (receivedOnThisConnection || receivedRecently))
        {
            (light, headline) = (Light.Green, "Connected · receiving results");
            action = recentOutage ? $"The analyzer was disconnected {outage}. Results finished in that time may be missing: send them again from the analyzer." : "";
        }
        else if (connected)
        {
            (light, headline) = (Light.Amber, "Connected, but the analyzer has not sent a result yet");
            action = (recentOutage ? $"It was disconnected {outage}. " : "") + "On the analyzer, select a completed sample and send it to the LIS (MAGLUMI: Result → Online). Keep automatic upload on.";
        }
        else if (reachable == false)
        {
            (light, headline) = (Light.Red, $"Analyzer PC {settings.DeviceAddress} does not answer on the lab network");
            action = analyzer?.Action is { Length: > 0 } a2 ? a2 : $"Turn on the analyzer PC and check its LAN cable and IP ({settings.DeviceAddress}).";
        }
        else
        {
            var forText = downFor is { } d && d >= NotConnectedAlert ? $" for {Minutes(d)}" : "";
            (light, headline) = (Light.Amber, reachable == true
                ? $"Analyzer PC is on the network but not connected to the gateway{forText}"
                : $"Waiting for the analyzer to connect{forText}");
            action = $"On the analyzer, set the LIS/host IP to {settings.BindAddress}, port {settings.Port}, protocol TCP/IP, with automatic upload on.";
        }
        var alert = light == Light.Red || (light == Light.Amber && !connected && downFor >= NotConnectedAlert);
        return new(light, headline, rows, action, alert);
    }

    private static string Minutes(TimeSpan span) => span.TotalMinutes >= 120 ? $"{(int)span.TotalHours} h" : $"{Math.Max(1, (int)span.TotalMinutes)} min";

    /// <summary>The HPM Sync tab dot and a short text, from the service's sync and HPM checks.</summary>
    public static (Light Light, string Text, string Action) Sync(GatewayHealthReport? health)
    {
        var sync = health?.Checks.FirstOrDefault(c => c.Key == "sync");
        var hpm = health?.Checks.FirstOrDefault(c => c.Key == "hpm");
        if (sync is null) return (Light.Grey, "Checking…", "");
        if (health!.Sync is { Enabled: false }) return (Light.Red, $"Off · {health.Sync.Pending} waiting", sync.Action);
        if (hpm is { Status: GatewayHealthStatus.Error }) return (Light.Red, hpm.Detail, hpm.Action);
        if (sync.Status == GatewayHealthStatus.Error) return (Light.Red, sync.Detail, sync.Action);
        if (sync.Status == GatewayHealthStatus.Warning) return (Light.Amber, $"{health.Sync.Pending} waiting · {health.Sync.Blocked} need review", sync.Action);
        return (Light.Green, $"On · {health.Sync.Pending} waiting", "");
    }

    public static (Light Light, string Text, string Action) SyncFresh(GatewayHealthReport? health, DateTimeOffset now) => Sync(Fresh(health, now));
}
