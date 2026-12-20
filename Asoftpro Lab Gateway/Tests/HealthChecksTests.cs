using System.Net;
using Asoftpro.LabGateway;
using Hpm.LabIntegration;
using Xunit;

public class HealthChecksTests
{
    private const string Bind = "192.168.10.5";
    private static readonly LabDevice Maglumi = DeviceCatalog.All.Single(d => d.Id == "MAGLUMI800");
    private static readonly DeviceConnection Settings = new() { BindAddress = Bind, DeviceAddress = "192.168.10.3", Port = 2001 };
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private static AdapterInfo Adapter(string name, bool up, string ip, bool duplicate = false) =>
        new(name, up, [new AdapterAddress(IPAddress.Parse(ip), duplicate)]);

    private static DeviceState State(bool connected, string status = "TCP connected", TimeSpan? beatAge = null) =>
        new(status, connected, Now - (beatAge ?? TimeSpan.FromSeconds(5)), Now.AddMinutes(-3), null, "");

    [Fact]
    public void A_missing_lab_ip_is_an_error_that_names_the_adapters_that_are_up()
    {
        var check = HealthChecks.LabAddress(Bind, [Adapter("Wi-Fi", true, "192.168.101.15")]);
        Assert.Equal(GatewayHealthStatus.Error, check.Status);
        Assert.Contains("does not have 192.168.10.5", check.Detail);
        Assert.Contains("Wi-Fi 192.168.101.15", check.Detail);
        Assert.Contains("LAN cable", check.Action);
    }

    [Fact]
    public void A_down_adapter_and_an_ip_conflict_are_errors_and_a_working_one_is_ok()
    {
        Assert.Contains("down", HealthChecks.LabAddress(Bind, [Adapter("Ethernet", false, Bind)]).Detail);
        var conflict = HealthChecks.LabAddress(Bind, [Adapter("Ethernet", true, Bind, duplicate: true)]);
        Assert.Equal(GatewayHealthStatus.Error, conflict.Status);
        Assert.Contains("IP conflict", conflict.Detail);
        var ok = HealthChecks.LabAddress(Bind, [Adapter("Wi-Fi", true, "192.168.101.15"), Adapter("Ethernet", true, Bind)]);
        Assert.Equal(GatewayHealthStatus.Ok, ok.Status);
        Assert.Contains("Ethernet", ok.Detail);
    }

    [Fact]
    public void An_analyzer_check_tells_apart_no_lab_ip_a_stopped_receiver_an_off_analyzer_and_a_missing_lis_setting()
    {
        Assert.Contains("lacks the lab IP", HealthChecks.Analyzer(Maglumi, Settings, State(false), false, null, Now).Detail);

        var stopped = HealthChecks.Analyzer(Maglumi, Settings, State(false, beatAge: TimeSpan.FromMinutes(5)), true, true, Now);
        Assert.Equal(GatewayHealthStatus.Error, stopped.Status);
        Assert.Contains("receiver", stopped.Detail);

        var listenerError = HealthChecks.Analyzer(Maglumi, Settings, State(false, "Error"), true, true, Now);
        Assert.Equal(GatewayHealthStatus.Error, listenerError.Status);

        var off = HealthChecks.Analyzer(Maglumi, Settings, State(false), true, false, Now);
        Assert.Equal(GatewayHealthStatus.Warning, off.Status);
        Assert.Contains("does not answer", off.Detail);

        var noLis = HealthChecks.Analyzer(Maglumi, Settings, State(false), true, true, Now);
        Assert.Equal(GatewayHealthStatus.Warning, noLis.Status);
        Assert.Contains("192.168.10.5, port 2001", noLis.Action);

        Assert.Equal(GatewayHealthStatus.Ok, HealthChecks.Analyzer(Maglumi, Settings, State(true), true, null, Now).Status);
    }

    [Fact]
    public void Sync_off_is_an_error_refused_or_long_waiting_results_are_warnings()
    {
        var off = HealthChecks.Sync(new HpmSyncSettings { Enabled = false }, new GatewayHealthSync { Pending = 1 }, null, Now);
        Assert.Equal(GatewayHealthStatus.Error, off.Status);
        Assert.Contains("stay on this PC", off.Detail);

        var on = new HpmSyncSettings { Enabled = true };
        Assert.Equal(GatewayHealthStatus.Warning, HealthChecks.Sync(on, new GatewayHealthSync { Blocked = 2 }, "HTTP 400", Now).Status);
        Assert.Equal(GatewayHealthStatus.Warning, HealthChecks.Sync(on, new GatewayHealthSync { Pending = 3, OldestPendingAt = Now.AddMinutes(-30) }, null, Now).Status);
        Assert.Equal(GatewayHealthStatus.Ok, HealthChecks.Sync(on, new GatewayHealthSync { Pending = 1, OldestPendingAt = Now.AddMinutes(-1), Sent = 9 }, null, Now).Status);
    }

    [Fact]
    public void Hpm_check_is_fine_before_the_first_report_and_explains_a_refused_token()
    {
        Assert.Equal(GatewayHealthStatus.Ok, HealthChecks.Hpm("gh.asoftpro.com", null, null).Status);
        Assert.Equal(GatewayHealthStatus.Ok, HealthChecks.Hpm("gh.asoftpro.com", HttpStatusCode.OK, null).Status);
        var refused = HealthChecks.Hpm("gh.asoftpro.com", HttpStatusCode.Unauthorized, null);
        Assert.Equal(GatewayHealthStatus.Error, refused.Status);
        Assert.Contains("token", refused.Detail);
        Assert.Contains("no internet", HealthChecks.Hpm("gh.asoftpro.com", null, "no internet").Detail);
    }

    [Fact]
    public void Clipping_keeps_a_report_with_long_windows_messages_within_hpm_limits()
    {
        var report = new GatewayHealthReport
        {
            Version = "0.3.0", GeneratedAt = Now, Overall = GatewayHealthStatus.Error,
            Checks = Enumerable.Range(0, 50).Select(i => new GatewayHealthCheck { Key = $"k{i}", Title = new string('t', 500), Detail = new string('d', 5000), Status = GatewayHealthStatus.Error }).ToList(),
            RecentProblems = Enumerable.Range(0, 40).Select(_ => new GatewayHealthProblem { Message = new string('m', 1000), Detail = new string('x', 4000) }).ToList()
        };
        Assert.False(report.IsValid());
        HealthChecks.Clip(report);
        Assert.True(report.IsValid());
        Assert.Equal(40, report.Checks.Count);
        Assert.Equal(30, report.RecentProblems.Count);
    }

    [Fact]
    public void The_log_keeps_the_latest_thirty_warnings_and_errors_for_the_report()
    {
        var root = Path.Combine(Path.GetTempPath(), "AsoftproHealthLogTests", Guid.NewGuid().ToString("N"));
        try
        {
            var now = DateTimeOffset.UtcNow;
            var log = new GatewayLog(root, clock: () => now = now.AddMinutes(2));
            log.Write("Info", "MAGLUMI800", "Connection", "TCP_CONNECTED", "Connected");
            for (var i = 0; i < 35; i++) log.Write("Error", "BC760", "Receiver", "LISTENER_FAILED", $"Failure {i}");
            log.Write("Warning", "MAGLUMI800", "Connection", "INCOMPLETE_BEFORE_RECONNECT", "Partial message");
            var problems = log.RecentProblems();
            Assert.Equal(GatewayLog.ProblemsKept, problems.Count);
            Assert.DoesNotContain(problems, x => x.Level == "Info");
            Assert.Equal("INCOMPLETE_BEFORE_RECONNECT", problems[^1].Code);
            Assert.Equal("Failure 6", problems[0].Message);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}
