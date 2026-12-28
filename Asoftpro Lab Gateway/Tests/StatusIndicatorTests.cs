using Asoftpro.LabGateway;
using Hpm.LabIntegration;
using Xunit;

public class StatusIndicatorTests
{
    private const string Bind = "192.168.10.5";
    private static readonly LabDevice Maglumi = DeviceCatalog.All.Single(d => d.Id == "MAGLUMI800");
    private static readonly DeviceConnection Settings = new() { BindAddress = Bind, DeviceAddress = "192.168.10.3", Port = 2001 };
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private static DeviceRowState Row(bool connected, string status = "TCP connected", TimeSpan? beatAge = null,
        DateTimeOffset? since = null, DateTimeOffset? lastMessage = null) =>
        new(status, connected, Now - (beatAge ?? TimeSpan.FromSeconds(3)), connected ? since ?? Now.AddMinutes(-10) : null, lastMessage, lastMessage, "");

    private static GatewayHealthReport Health(string labStatus = GatewayHealthStatus.Ok, string labDetail = "Set on Ethernet, which is up.",
        bool? reachable = null, bool syncOn = true, string? hpmStatus = GatewayHealthStatus.Ok, TimeSpan? age = null)
    {
        var report = new GatewayHealthReport { GeneratedAt = Now - (age ?? TimeSpan.FromSeconds(10)), Sync = { Enabled = syncOn, Pending = 2 } };
        report.Checks.Add(new() { Key = $"network:{Bind}", Status = labStatus, Detail = labDetail, Action = "Fix the lab IP." });
        report.Checks.Add(new() { Key = "analyzer:MAGLUMI800", Status = GatewayHealthStatus.Warning, Action = "Analyzer action." });
        report.Checks.Add(new() { Key = "sync", Status = syncOn ? GatewayHealthStatus.Ok : GatewayHealthStatus.Error, Action = "Turn sync on." });
        if (hpmStatus is not null) report.Checks.Add(new() { Key = "hpm", Status = hpmStatus, Detail = "HPM refused the Gateway ID or token (HTTP 401).", Action = "Copy the token." });
        report.Devices.Add(new() { DeviceId = "MAGLUMI800", Reachable = reachable });
        return report;
    }

    [Fact]
    public void Connected_with_a_message_on_this_connection_is_green_with_no_action()
    {
        var i = StatusIndicator.ForDevice(Maglumi, Settings, Row(true, "Connected", lastMessage: Now.AddMinutes(-2)), Health(), Now);
        Assert.Equal(Light.Green, i.Light);
        Assert.Equal("", i.Action);
        Assert.Contains(i.Rows, r => r.Label == "Analyzer connection" && r.Value.StartsWith("Connected since") && r.Light == Light.Green);
    }

    [Fact]
    public void Connected_but_no_data_is_amber_and_says_to_resend_from_the_analyzer()
    {
        var i = StatusIndicator.ForDevice(Maglumi, Settings, Row(true, lastMessage: Now.AddDays(-2)), Health(), Now);
        Assert.Equal(Light.Amber, i.Light);
        Assert.Contains("has not sent a result", i.Headline);
        Assert.Contains("Online", i.Action);
    }

    [Fact]
    public void A_quiet_reconnect_after_recent_results_stays_green()
    {
        var i = StatusIndicator.ForDevice(Maglumi, Settings, Row(true, since: Now.AddMinutes(-1), lastMessage: Now.AddHours(-3)), Health(), Now);
        Assert.Equal(Light.Green, i.Light);
    }

    [Fact]
    public void Not_connected_is_amber_when_the_analyzer_answers_and_red_when_it_does_not()
    {
        var online = StatusIndicator.ForDevice(Maglumi, Settings, Row(false, "Listening"), Health(reachable: true), Now);
        Assert.Equal(Light.Amber, online.Light);
        Assert.Contains("on the network but not connected", online.Headline);
        Assert.Contains("192.168.10.5, port 2001", online.Action);

        var gone = StatusIndicator.ForDevice(Maglumi, Settings, Row(false, "Listening"), Health(reachable: false), Now);
        Assert.Equal(Light.Red, gone.Light);
        Assert.Contains(gone.Rows, r => r.Value == "No answer" && r.Light == Light.Red);
    }

    [Fact]
    public void A_stale_heartbeat_or_receiver_error_is_red()
    {
        Assert.Equal(Light.Red, StatusIndicator.ForDevice(Maglumi, Settings, Row(true, beatAge: TimeSpan.FromMinutes(1)), Health(), Now).Light);
        Assert.Equal(Light.Red, StatusIndicator.ForDevice(Maglumi, Settings, null, Health(), Now).Light);
        var error = StatusIndicator.ForDevice(Maglumi, Settings, Row(false, "Error") with { Detail = "port in use" }, Health(), Now);
        Assert.Equal(Light.Red, error.Light);
        Assert.Contains("port in use", error.Headline);
    }

    [Fact]
    public void A_missing_lab_ip_or_ip_conflict_is_red_and_wins_over_a_stale_connected_flag()
    {
        var conflict = StatusIndicator.ForDevice(Maglumi, Settings, Row(true, "Connected", lastMessage: Now),
            Health(GatewayHealthStatus.Error, "Another device on the lab network also uses 192.168.10.5 (IP conflict)."), Now);
        Assert.Equal(Light.Red, conflict.Light);
        Assert.Contains(conflict.Rows, r => r.Value == "IP conflict with another device");
        Assert.Equal("Fix the lab IP.", conflict.Action);
    }

    [Fact]
    public void An_old_self_check_is_ignored_rather_than_shown_as_current()
    {
        var i = StatusIndicator.ForDevice(Maglumi, Settings, Row(false, "Listening"), Health(reachable: false, age: TimeSpan.FromMinutes(10)), Now);
        Assert.Equal(Light.Amber, i.Light);
        Assert.Contains(i.Rows, r => r.Label.StartsWith("Lab IP") && r.Value == "Checking…");
    }

    [Fact]
    public void Unconfigured_and_driverless_devices_are_grey()
    {
        Assert.Equal(Light.Grey, StatusIndicator.ForDevice(Maglumi, new DeviceConnection { Port = 2001 }, null, null, Now).Light);
        var st200 = DeviceCatalog.All.Single(d => d.Id == "ST200");
        Assert.Equal(Light.Grey, StatusIndicator.ForDevice(st200, Settings, null, null, Now).Light);
    }

    [Fact]
    public void Sync_dot_is_red_when_off_or_refused_and_green_when_working()
    {
        Assert.Equal(Light.Red, StatusIndicator.Sync(Health(syncOn: false)).Light);
        Assert.Equal(Light.Red, StatusIndicator.Sync(Health(hpmStatus: GatewayHealthStatus.Error)).Light);
        Assert.Equal(Light.Green, StatusIndicator.Sync(Health()).Light);
        Assert.Equal(Light.Grey, StatusIndicator.Sync(null).Light);
        Assert.Equal(Light.Grey, StatusIndicator.SyncFresh(Health(age: TimeSpan.FromMinutes(10)), Now).Light);
    }

    [Fact]
    public void The_health_snapshot_round_trips_through_json()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(Health(reachable: true), StatusIndicator.Json);
        var back = StatusIndicator.ParseHealth(json)!;
        Assert.True(back.Devices.Single().Reachable);
        Assert.Null(StatusIndicator.ParseHealth("not json"));
        Assert.Null(StatusIndicator.ParseHealth(null));
    }
}
