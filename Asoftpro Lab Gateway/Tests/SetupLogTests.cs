using System.Collections.Concurrent;
using Asoftpro.LabGateway;
using Xunit;

public class SetupLogTests
{
    private sealed class Recorder : IProgress<string>
    {
        public ConcurrentQueue<string> Lines { get; } = new();
        public void Report(string value) => Lines.Enqueue(value);
        public string Text => string.Join("\n", Lines);
    }

    [Fact] public void SecretsAndSqlEscapedPasswordsNeverReachTheDisplay()
    {
        var sink = new Recorder(); var password = "Secret-'value\\123";
        var log = new SetupLog(sink, password);
        log.AddSecret("Generated-Admin-456");
        log.Report("password=" + password);
        log.Report("SQL> CREATE ROLE lab LOGIN PASSWORD '" + password.Replace("'", "''") + "' NOSUPERUSER");
        log.Report("Generated-Admin-456 " + Uri.EscapeDataString(password));
        Assert.DoesNotContain(password, sink.Text); Assert.DoesNotContain(password.Replace("'", "''"), sink.Text);
        Assert.DoesNotContain("Generated-Admin-456", sink.Text); Assert.DoesNotContain(Uri.EscapeDataString(password), sink.Text);
        Assert.Contains("CREATE ROLE lab", sink.Text); Assert.Contains("[hidden]", sink.Text);
    }

    [Fact] public void PasswordAssignmentsAreMaskedEvenWithoutRegisteredSecrets()
    {
        var sink = new Recorder(); var log = new SetupLog(sink);
        log.Report("Host=localhost;Password=secret-value;Database=lab");
        log.Report("superpassword=another-value\nservicepassword=third-value");
        log.Report("CREATE ROLE lab PASSWORD 'sql-value' LOGIN");
        foreach (var value in new[] { "secret-value", "another-value", "third-value", "sql-value" }) Assert.DoesNotContain(value, sink.Text);
        Assert.Contains("Database=lab", sink.Text);
    }

    [Fact] public async Task CommandOutputAndExitCodeAreCapturedWithoutExposingSecrets()
    {
        var sink = new Recorder(); var log = new SetupLog(sink, "Synthetic-Secret123");
        await SetupCommandRunner.RunAsync("cmd.exe", ["/d", "/c", "echo password=Synthetic-Secret123 & echo warning 1>&2 & exit /b 7"],
            TimeSpan.FromSeconds(10), allowFailure: true, log: log, workingDirectory: Path.GetTempPath());
        Assert.Contains("$ cmd.exe", sink.Text); Assert.Contains("warning", sink.Text); Assert.Contains("[exit 7]", sink.Text);
        Assert.DoesNotContain("Synthetic-Secret123", sink.Text);
    }

    [Fact] public async Task CommandFailureIsReported()
    {
        var sink = new Recorder();
        await Assert.ThrowsAsync<InvalidOperationException>(() => SetupCommandRunner.RunAsync("cmd.exe", ["/d", "/c", "exit /b 9"],
            TimeSpan.FromSeconds(10), log: new SetupLog(sink), workingDirectory: Path.GetTempPath()));
        Assert.Contains("[exit 9]", sink.Text);
    }

    [Fact] public async Task OutputIsDeliveredBeforeTheCommandFinishes()
    {
        var firstLine = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sink = new CallbackProgress(line => { if (line.Trim() == "first") firstLine.TrySetResult(); });
        var running = SetupCommandRunner.RunAsync("cmd.exe", ["/d", "/c", "echo first & ping -n 3 127.0.0.1 >nul & echo last"],
            TimeSpan.FromSeconds(10), log: new SetupLog(sink), workingDirectory: Path.GetTempPath());
        await firstLine.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(running.IsCompleted); await running;
    }
    private sealed class CallbackProgress(Action<string> callback) : IProgress<string>
    { public void Report(string value) => callback(value); }
}
