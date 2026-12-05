using System.Text;
using Asoftpro.LabGateway;
using Xunit;

public class GatewayLogTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "AsoftproGatewayLogTests", Guid.NewGuid().ToString("N"));

    [Fact] public void LogsPersistAcrossInstancesAndFiltersFindCausesAndNextSteps()
    {
        var log = new GatewayLog(root);
        Assert.True(log.Write("Error", "BC760", "Protocol", "FRAME_REJECTED", "Bad checksum", "Invalid checksum", "Check analyzer framing"));
        Assert.True(log.Write("Info", "BS240", "Connection", "TCP_CONNECTED", "Connected"));
        var reopened = new GatewayLog(root);
        var entry = Assert.Single(reopened.ReadLatest("BC760", "Error", "framing"));
        Assert.Equal("FRAME_REJECTED", entry.Code); Assert.Equal("Check analyzer framing", entry.Action);
        Assert.Empty(reopened.ReadLatest("MAGLUMI800"));
        Assert.Equal(2, reopened.ReadLatest().Count);
    }

    [Fact] public void RepeatedErrorsAreLimitedButDifferentDevicesAndLaterOccurrencesAreRetained()
    {
        var now = DateTimeOffset.UtcNow;
        var log = new GatewayLog(root, clock: () => now);
        for (var i = 0; i < 100; i++) Assert.True(log.Write("Error", "BS240", "Protocol", "TIMEOUT", "Incomplete frame"));
        log.Write("Error", "BC760", "Protocol", "TIMEOUT", "Incomplete frame");
        Assert.Equal(2, log.ReadLatest().Count);
        now = now.AddSeconds(61);
        log.Write("Error", "BS240", "Protocol", "TIMEOUT", "Incomplete frame");
        Assert.Equal(3, log.ReadLatest().Count);
    }

    [Fact] public void SecretsAreRemovedBeforeWritingAndLongDetailsAreBounded()
    {
        var log = new GatewayLog(root);
        log.AddSecrets("TopSecret-'123", "token-123456789");
        log.Write("Error", "Gateway", "Setup", "FAILED", "Password=TopSecret-'123; Database=lab", "token-123456789 " + new string('x', 10000));
        var text = string.Join("", Directory.GetFiles(root).Select(File.ReadAllText));
        Assert.DoesNotContain("TopSecret", text); Assert.DoesNotContain("token-123456789", text);
        Assert.Contains("hidden", text); Assert.True(Assert.Single(log.ReadLatest()).Detail.Length <= 4000);
    }

    [Fact] public void RotationAndRetentionBoundDiskUseAndIgnoreUnrelatedFiles()
    {
        Directory.CreateDirectory(root);
        var old = Path.Combine(root, "gateway-old.jsonl"); File.WriteAllText(old, "{}");
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-31));
        var unrelated = Path.Combine(root, "keep.txt"); File.WriteAllText(unrelated, "keep");
        var log = new GatewayLog(root, maxFileBytes: 300, maxTotalBytes: 1600);
        for (var i = 0; i < 20; i++) log.Write("Warning", "BS240", "Protocol", "RETRY", "Attempt " + i, new string('x', 150));
        Assert.False(File.Exists(old)); Assert.True(File.Exists(unrelated));
        Assert.True(Directory.GetFiles(root, "gateway-*.jsonl").Sum(f => new FileInfo(f).Length) <= 1600);
        Assert.Contains(log.ReadLatest(), e => e.Message == "Attempt 19");
    }

    [Fact] public async Task ConcurrentWritesDoNotLoseEntriesAndPartialLastLinesAreIgnored()
    {
        var log = new GatewayLog(root);
        await Task.WhenAll(Enumerable.Range(0, 100).Select(i => Task.Run(() => log.Write("Info", "Gateway", "Test", "EVENT", "Event " + i))));
        File.WriteAllText(Path.Combine(root, "gateway-partial.jsonl"), "{\"Time\":");
        Assert.Equal(100, new GatewayLog(root).ReadLatest().Count);
        Assert.Equal(5, log.ReadLatest(take: 5).Count);
    }

    [Fact] public void FailedLogStorageDoesNotThrowOrBreakCallerAndReportsFailure()
    {
        Directory.CreateDirectory(root);
        var blocked = Path.Combine(root, "not-a-directory"); File.WriteAllText(blocked, "file");
        var log = new GatewayLog(blocked);
        Assert.False(log.Write("Error", "Gateway", "Database", "OFFLINE", "PostgreSQL unavailable"));
        Assert.NotNull(log.LastFailure);
    }

    [Fact] public async Task ProtocolFaultIsReportedBeforeNakWithoutLoggingResultPayload()
    {
        var details = new List<string>(); var replies = new List<byte>();
        var session = new AstmSession(true, (_, _) => Task.CompletedTask,
            (b, _) => { Assert.NotEmpty(details); replies.Add(b); return Task.CompletedTask; }, reportFault: details.Add);
        await session.FeedAsync(new byte[] { 2 }); // Missing ENQ on a standard session.
        Assert.Contains("missing ENQ", Assert.Single(details)); Assert.Equal(new byte[] { 21 }, replies);
    }

    public void Dispose()
    {
        // This fixture only deletes its own unique temporary directory.
        var testRoot = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "AsoftproGatewayLogTests")) + Path.DirectorySeparatorChar;
        var target = Path.GetFullPath(root);
        if (!target.StartsWith(testRoot, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Unexpected log fixture directory.");
        if (Directory.Exists(target)) Directory.Delete(target, true);
    }
}
