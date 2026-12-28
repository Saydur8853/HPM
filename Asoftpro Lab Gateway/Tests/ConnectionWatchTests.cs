using Asoftpro.LabGateway;
using Hpm.LabIntegration;
using Xunit;

public class ConnectionWatchTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);
    private static readonly LabDevice Maglumi = DeviceCatalog.All.Single(d => d.Id == "MAGLUMI800");
    private static readonly DeviceConnection Settings = new() { BindAddress = "192.168.10.5", DeviceAddress = "192.168.10.3", Port = 2001 };

    [Fact]
    public void A_short_reconnect_is_not_an_outage_but_a_long_gap_is_reported_once()
    {
        var link = new LinkTracker(T0);
        Assert.Null(link.Connected(T0.AddSeconds(20), out _)); // Service start, analyzer in 20 s.
        link.Lost(T0.AddMinutes(5));
        link.Lost(T0.AddMinutes(6)); // The first loss counts.
        var outage = link.Connected(T0.AddMinutes(20), out _);
        Assert.Equal((T0.AddMinutes(5), T0.AddMinutes(20)), outage);
        Assert.Null(link.DisconnectedAt);
        Assert.Equal(T0.AddMinutes(5), link.LastOutageFrom);
        Assert.Null(link.Connected(T0.AddMinutes(21), out _)); // A replace without a loss reports nothing new.
    }

    [Fact]
    public void Four_connections_in_ten_minutes_start_flapping_once_and_it_expires()
    {
        var link = new LinkTracker(T0);
        var started = new List<bool>();
        foreach (var minute in new[] { 0, 2, 4, 6, 7 })
        { link.Connected(T0.AddMinutes(minute), out var s); started.Add(s); }
        Assert.Equal([false, false, false, true, false], started);
        Assert.Equal(5, link.FlapCount);
        Assert.Equal(T0.AddMinutes(17), link.FlappingUntil);
        // A calm reconnect after the window does not start it again.
        link.Connected(T0.AddMinutes(40), out var again);
        Assert.False(again);
    }

    [Fact]
    public void Outage_spans_read_as_local_times_with_a_duration()
    {
        Assert.EndsWith("(15 min)", LinkTracker.Span(T0, T0.AddMinutes(15)));
        Assert.EndsWith("(3 h)", LinkTracker.Span(T0, T0.AddHours(3)));
    }

    [Fact]
    public void Powercfg_output_is_parsed_and_a_sleeping_pc_is_a_warning()
    {
        Assert.Equal(1800, PowerSettings.ParseAcSeconds("    Current AC Power Setting Index: 0x00000708\n    Current DC Power Setting Index: 0x00000384"));
        Assert.Null(PowerSettings.ParseAcSeconds("nothing"));
        Assert.Equal(GatewayHealthStatus.Warning, HealthChecks.Power(30).Status);
        Assert.Equal(GatewayHealthStatus.Ok, HealthChecks.Power(0).Status);
        Assert.Equal(GatewayHealthStatus.Ok, HealthChecks.Power(null).Status);
    }

    [Fact]
    public void The_adapter_script_only_accepts_an_ip_address()
    {
        Assert.Contains("'192.168.10.5'", PowerSettings.AdapterScript("192.168.10.5"));
        Assert.Throws<ArgumentException>(() => PowerSettings.AdapterScript("1.2.3.4'; Remove-Item C:\\"));
    }

    private static DeviceRowState Row(bool connected, string status, DateTimeOffset now) =>
        new(status, connected, now.AddSeconds(-2), connected ? now.AddMinutes(-30) : null, now.AddMinutes(-5), now.AddMinutes(-5), "");

    private static GatewayHealthReport Health(DateTimeOffset now, bool? reachable = true)
    {
        var report = new GatewayHealthReport { GeneratedAt = now };
        report.Checks.Add(new() { Key = "network:192.168.10.5" });
        report.Devices.Add(new() { DeviceId = "MAGLUMI800", Reachable = reachable });
        return report;
    }

    [Fact]
    public void Waiting_for_the_lab_ip_and_flapping_are_red_alerts()
    {
        var now = DateTimeOffset.UtcNow;
        var waiting = StatusIndicator.ForDevice(Maglumi, Settings, Row(false, "Waiting for lab IP", now), null, now);
        Assert.Equal(Light.Red, waiting.Light);
        Assert.True(waiting.Alert);
        Assert.Contains("waiting for it to come back", waiting.Headline);

        var flapping = StatusIndicator.ForDevice(Maglumi, Settings, Row(true, "Connected", now) with { FlappingUntil = now.AddMinutes(5), FlapCount = 6 }, Health(now), now);
        Assert.Equal(Light.Red, flapping.Light);
        Assert.Contains("6 reconnects", flapping.Headline);
        Assert.Contains("also uses the lab IP 192.168.10.5", flapping.Action);
    }

    [Fact]
    public void Not_connected_alerts_only_after_two_minutes()
    {
        var now = DateTimeOffset.UtcNow;
        var fresh = StatusIndicator.ForDevice(Maglumi, Settings, Row(false, "Listening", now) with { DisconnectedAt = now.AddSeconds(-40) }, Health(now), now);
        Assert.Equal(Light.Amber, fresh.Light);
        Assert.False(fresh.Alert);
        var longer = StatusIndicator.ForDevice(Maglumi, Settings, Row(false, "Listening", now) with { DisconnectedAt = now.AddMinutes(-7) }, Health(now), now);
        Assert.True(longer.Alert);
        Assert.EndsWith("for 7 min", longer.Headline);
        Assert.Contains(longer.Rows, r => r.Value.StartsWith("Not connected since"));
    }

    [Fact]
    public void A_recent_outage_asks_to_resend_while_staying_green()
    {
        var now = DateTimeOffset.UtcNow;
        var row = Row(true, "Connected", now) with { OutageFrom = now.AddMinutes(-50), OutageTo = now.AddMinutes(-30) };
        var i = StatusIndicator.ForDevice(Maglumi, Settings, row, Health(now), now);
        Assert.Equal(Light.Green, i.Light);
        Assert.Contains("may be missing", i.Action);
        Assert.Contains(i.Rows, r => r.Label == "Last disconnection" && r.Value.EndsWith("(20 min)"));

        var old = StatusIndicator.ForDevice(Maglumi, Settings, row with { OutageFrom = now.AddHours(-5), OutageTo = now.AddHours(-4) }, Health(now), now);
        Assert.Equal("", old.Action);
        Assert.Contains(old.Rows, r => r.Label == "Last disconnection");
    }
}
