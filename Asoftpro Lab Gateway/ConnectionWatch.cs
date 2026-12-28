using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Text.RegularExpressions;

namespace Asoftpro.LabGateway;

/// <summary>Whether this PC has a lab IP on an adapter that is up (cable in, switch on).</summary>
public static class LabNetwork
{
    public static bool HasAddress(string bindAddress)
    {
        if (!IPAddress.TryParse(bindAddress, out var ip)) return false;
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces().Any(n => n.OperationalStatus == OperationalStatus.Up
                && n.GetIPProperties().UnicastAddresses.Any(a => a.Address.Equals(ip)));
        }
        catch (NetworkInformationException) { return true; } // Unknown: keep listening rather than drop a working listener.
    }

    /// <summary>Completes when the lab IP is back: checked every 3 seconds and at once on a network change.</summary>
    public static async Task WaitForAddressAsync(string bindAddress, Func<Task> heartbeat, CancellationToken ct)
    {
        using var wake = new SemaphoreSlim(0, 1);
        void Changed(object? s, EventArgs e) { try { if (wake.CurrentCount == 0) wake.Release(); } catch (ObjectDisposedException) { } }
        NetworkChange.NetworkAddressChanged += Changed;
        try
        {
            while (!HasAddress(bindAddress))
            {
                await heartbeat();
                await wake.WaitAsync(TimeSpan.FromSeconds(3), ct);
            }
        }
        finally { NetworkChange.NetworkAddressChanged -= Changed; }
    }

    /// <summary>Cancels <paramref name="lost"/> when the lab IP disappears (cable out, adapter down, IP removed).</summary>
    public static async Task WatchAddressAsync(string bindAddress, CancellationTokenSource lost, CancellationToken ct)
    {
        using var wake = new SemaphoreSlim(0, 1);
        void Changed(object? s, EventArgs e) { try { if (wake.CurrentCount == 0) wake.Release(); } catch (ObjectDisposedException) { } }
        NetworkChange.NetworkAddressChanged += Changed;
        NetworkChange.NetworkAvailabilityChanged += Changed;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                try { await wake.WaitAsync(TimeSpan.FromSeconds(3), ct); }
                catch (OperationCanceledException) { return; }
                if (!HasAddress(bindAddress)) { try { lost.Cancel(); } catch (ObjectDisposedException) { } return; }
            }
        }
        finally
        {
            NetworkChange.NetworkAddressChanged -= Changed;
            NetworkChange.NetworkAvailabilityChanged -= Changed;
        }
    }
}

/// <summary>
/// What the receiver remembers about one analyzer's link across listener restarts: when it was lost, the last
/// outage, and whether it keeps dropping. Pure, so the rules can be tested without sockets.
/// </summary>
public sealed class LinkTracker
{
    public static readonly TimeSpan FlapWindow = TimeSpan.FromMinutes(10);
    public const int FlapThreshold = 4;
    /// <summary>Shorter gaps are a normal reconnect and are not reported as an outage.</summary>
    public static readonly TimeSpan ReportableOutage = TimeSpan.FromSeconds(60);

    private readonly Queue<DateTimeOffset> connects = new();
    public DateTimeOffset? DisconnectedAt { get; private set; }
    public DateTimeOffset? LastOutageFrom { get; private set; }
    public DateTimeOffset? LastOutageTo { get; private set; }
    public DateTimeOffset? FlappingUntil { get; private set; }
    public int FlapCount { get; private set; }

    public LinkTracker(DateTimeOffset startedAt) => DisconnectedAt = startedAt;

    public void Lost(DateTimeOffset at) => DisconnectedAt ??= at;

    /// <summary>
    /// Records a new analyzer connection. Returns the outage it ended when long enough to report, and whether the
    /// link just started flapping (the first connection that crosses the threshold).
    /// </summary>
    public (DateTimeOffset From, DateTimeOffset To)? Connected(DateTimeOffset at, out bool startedFlapping)
    {
        connects.Enqueue(at);
        while (connects.Count > 0 && at - connects.Peek() > FlapWindow) connects.Dequeue();
        var wasFlapping = FlappingUntil is { } until && until > at;
        if (connects.Count >= FlapThreshold) { FlappingUntil = at + FlapWindow; FlapCount = connects.Count; }
        startedFlapping = !wasFlapping && FlappingUntil is { } now && now > at;

        (DateTimeOffset, DateTimeOffset)? outage = null;
        if (DisconnectedAt is { } from && at - from >= ReportableOutage)
        {
            (LastOutageFrom, LastOutageTo) = (from, at);
            outage = (from, at);
        }
        DisconnectedAt = null;
        return outage;
    }

    public static string Span(DateTimeOffset from, DateTimeOffset to)
    {
        var minutes = Math.Max(1, (int)Math.Round((to - from).TotalMinutes));
        var f = from.ToLocalTime(); var t = to.ToLocalTime();
        var text = f.Date == t.Date ? $"{f:HH:mm}–{t:HH:mm}" : $"{f:dd MMM HH:mm}–{t:dd MMM HH:mm}";
        return $"{text} ({(minutes >= 120 ? $"{minutes / 60} h" : $"{minutes} min")})";
    }
}

/// <summary>Keeps the lab PC awake on AC power and stops Windows from switching the lab adapter off to save power.</summary>
public static class PowerSettings
{
    private static (DateTimeOffset At, int? Minutes) cached = (DateTimeOffset.MinValue, null);

    /// <summary>Minutes before sleep on AC power (0 = never), or null when Windows does not say. Read at most every 10 minutes.</summary>
    public static int? AcSleepMinutes()
    {
        if (DateTimeOffset.UtcNow - cached.At < TimeSpan.FromMinutes(10)) return cached.Minutes;
        int? minutes = null;
        try
        {
            using var process = Process.Start(new ProcessStartInfo("powercfg.exe", "/query SCHEME_CURRENT SUB_SLEEP STANDBYIDLE")
            { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true });
            if (process != null)
            {
                var output = process.StandardOutput.ReadToEnd();
                process.WaitForExit(5000);
                minutes = ParseAcSeconds(output) is { } seconds ? seconds / 60 : null;
            }
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException) { }
        cached = (DateTimeOffset.UtcNow, minutes);
        return minutes;
    }

    /// <summary>The "Current AC Power Setting Index" of powercfg's output, in seconds.</summary>
    public static int? ParseAcSeconds(string powercfgOutput)
    {
        var match = Regex.Match(powercfgOutput, @"Current AC Power Setting Index:\s*0x([0-9a-fA-F]+)");
        return match.Success && int.TryParse(match.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var seconds) ? seconds : null;
    }

    /// <summary>PowerShell that turns off "allow the computer to turn off this device" on the adapter holding the lab IP.</summary>
    public static string AdapterScript(string bindAddress) => IPAddress.TryParse(bindAddress, out var ip)
        ? $"$a = Get-NetIPAddress -IPAddress '{ip}' -ErrorAction Stop | Get-NetAdapter -ErrorAction Stop; " +
          "Set-NetAdapterPowerManagement -Name $a.Name -AllowComputerToTurnOffDevice Disabled -NoRestart -ErrorAction Stop"
        : throw new ArgumentException("Invalid lab IP.");
}
