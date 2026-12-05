using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Asoftpro.LabGateway;

public sealed class SetupLog(IProgress<string> sink, params string[] initialSecrets) : IProgress<string>
{
    private readonly object gate = new();
    private readonly HashSet<string> secrets = Expand(initialSecrets).ToHashSet(StringComparer.Ordinal);

    public void AddSecret(string secret)
    {
        lock (gate) foreach (var value in Expand([secret])) secrets.Add(value);
    }

    public string Sanitize(string text)
    {
        lock (gate)
            foreach (var value in secrets.OrderByDescending(s => s.Length)) text = text.Replace(value, "[hidden]", StringComparison.Ordinal);
        text = Regex.Replace(text, @"(?i)\b(password|superpassword|servicepassword|pwd)\s*=\s*(?:'[^']*'|""[^""]*""|[^;\r\n]+)", "$1=[hidden]");
        text = Regex.Replace(text, @"(?i)\bPASSWORD\s+(?:'(?:''|[^'])*'|""[^""]*""|\S+)", "PASSWORD [hidden]");
        return text;
    }
    public void Report(string value)
    {
        var safe = Sanitize(value);
        sink.Report(safe);
        GatewayDiagnostics.Write("Info", "Gateway", "Setup", "SETUP_OUTPUT", safe);
    }
    private static IEnumerable<string> Expand(IEnumerable<string> values) => values.Where(s => !string.IsNullOrEmpty(s))
        .SelectMany(s => new[] { s, s.Replace("'", "''"), Uri.EscapeDataString(s) }
            .Concat(s.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))).Where(s => s.Length > 0);
}

public static class SetupCommandRunner
{
    public static async Task RunAsync(string executable, IEnumerable<string> arguments, TimeSpan timeout,
        bool allowFailure = false, SetupLog? log = null, string? workingDirectory = null)
    {
        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = workingDirectory ?? GatewayConfig.Root
        };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        static string Display(string s) => s.Any(char.IsWhiteSpace) || s.Contains('"') ? "\"" + s.Replace("\"", "\\\"") + "\"" : s;
        log?.Report("$ " + Display(Path.GetFileName(executable)) + " " + string.Join(" ", info.ArgumentList.Select(Display)));
        using var process = Process.Start(info) ?? throw new InvalidOperationException("Could not launch setup component.");
        using var deadline = new CancellationTokenSource(timeout);
        async Task ReadLinesAsync(StreamReader reader)
        {
            while (await reader.ReadLineAsync(deadline.Token) is { } line)
                if (!string.IsNullOrWhiteSpace(line)) log?.Report("  " + line);
        }
        var stdout = ReadLinesAsync(process.StandardOutput); var stderr = ReadLinesAsync(process.StandardError);
        try
        {
            await process.WaitForExitAsync(deadline.Token);
            await Task.WhenAll(stdout, stderr);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(true); } catch { }
            try { await Task.WhenAll(stdout, stderr); } catch (Exception error) when (error is OperationCanceledException or IOException) { }
            log?.Report("[timed out] " + Path.GetFileName(executable));
            throw new InvalidOperationException("Setup component timed out. Check Windows Services before retrying.");
        }
        log?.Report($"[exit {process.ExitCode}] {Path.GetFileName(executable)}");
        if (process.ExitCode != 0 && !allowFailure)
            throw new InvalidOperationException($"Setup component {Path.GetFileName(executable)} failed (exit {process.ExitCode}). See the setup log.");
    }
}
