using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.ServiceProcess;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Asoftpro.LabGateway;

public sealed record PostgresTarget(bool Managed, int Port, string AdminUser, string? ServiceName);

public static class PostgresDiscovery
{
    public static async Task<PostgresTarget> DiscoverAsync(GatewayConfig? saved = null)
    {
        var registered = ReadRegisteredInstances();
        if (WindowsInstaller.ServiceExists(WindowsInstaller.PostgresService))
        {
            var port = saved?.DatabaseService == WindowsInstaller.PostgresService ? saved.DatabasePort
                : registered.FirstOrDefault(p => p.ServiceName == WindowsInstaller.PostgresService)?.Port ?? ReadManagedPort();
            return new(true, port, "postgres", WindowsInstaller.PostgresService);
        }
        if (saved != null)
        {
            // Preserve the chosen cluster during repair rather than accidentally selecting another one.
            if (await IsPostgresAsync(saved.DatabasePort) || (saved.DatabaseService != null && WindowsInstaller.ServiceExists(saved.DatabaseService)))
                return new(false, saved.DatabasePort, registered.FirstOrDefault(p => p.Port == saved.DatabasePort)?.AdminUser ?? "postgres", saved.DatabaseService);
            throw new InvalidOperationException("Your configured PostgreSQL server is unavailable. Start its Windows service and try again; setup will not move your database to another server.");
        }
        foreach (var target in registered.OrderBy(p => IsRunning(p.ServiceName) ? 0 : 1).ThenBy(p => p.Port))
        {
            if (await IsPostgresAsync(target.Port)) return target;
            if (target.ServiceName != null && WindowsInstaller.ServiceExists(target.ServiceName))
            {
                using var service = new ServiceController(target.ServiceName);
                if (service.Status != ServiceControllerStatus.Running) return target;
                throw new InvalidOperationException("An installed PostgreSQL service was found but is not responding. Check that service before continuing.");
            }
        }
        if (await IsPostgresAsync(5432)) return new(false, 5432, "postgres", null);
        var occupied = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Select(p => p.Port).ToHashSet();
        var free = Enumerable.Range(5432, 68).FirstOrDefault(p => !occupied.Contains(p));
        if (free == 0) throw new InvalidOperationException("No local PostgreSQL setup port is available. Contact your administrator.");
        return new(true, free, "postgres", WindowsInstaller.PostgresService);
    }

    public static async Task<bool> IsPostgresAsync(int port)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        using var client = new TcpClient();
        try
        {
            await client.ConnectAsync(IPAddress.Loopback, port, timeout.Token);
            await using var stream = client.GetStream();
            // PostgreSQL SSLRequest, followed by a single S/N byte; no credentials or server error text.
            await stream.WriteAsync(new byte[] { 0, 0, 0, 8, 4, 210, 22, 47 }, timeout.Token);
            var response = new byte[1];
            return await stream.ReadAsync(response, timeout.Token) == 1 && response[0] is (byte)'S' or (byte)'N';
        }
        catch (Exception e) when (e is SocketException or IOException or OperationCanceledException) { return false; }
    }

    private static List<PostgresTarget> ReadRegisteredInstances()
    {
        var found = new List<PostgresTarget>();
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var installs = machine.OpenSubKey(@"SOFTWARE\PostgreSQL\Installations");
            if (installs == null) continue;
            foreach (var name in installs.GetSubKeyNames())
            {
                using var instance = installs.OpenSubKey(name);
                if (!int.TryParse(instance?.GetValue("Port")?.ToString(), out var port) || port is < 1024 or > 65535) continue;
                var service = instance?.GetValue("Service ID")?.ToString();
                var admin = instance?.GetValue("Super User")?.ToString();
                found.Add(new(false, port, string.IsNullOrWhiteSpace(admin) ? "postgres" : admin, string.IsNullOrWhiteSpace(service) ? null : service));
            }
        }
        return found.DistinctBy(p => (p.Port, p.ServiceName)).ToList();
    }
    private static bool IsRunning(string? name)
    {
        if (name == null) return false;
        try { using var service = new ServiceController(name); return service.Status == ServiceControllerStatus.Running; } catch { return false; }
    }
    private static int ReadManagedPort()
    {
        var path = Path.Combine(GatewayConfig.Root, "PostgreSQL", "data", "postgresql.conf");
        if (File.Exists(path))
        {
            var match = Regex.Match(File.ReadAllText(path), @"(?m)^\s*port\s*=\s*(\d+)");
            if (match.Success && int.TryParse(match.Groups[1].Value, out var port) && port is >= 1024 and <= 65535) return port;
        }
        return 5432;
    }
}
