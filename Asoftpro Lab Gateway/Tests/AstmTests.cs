using System.Text;
using Asoftpro.LabGateway;
using Xunit;

public class AstmTests
{
    private const string Sample = "H|\\^&||PSWD|Maglumi User|||||Lis||P|E1394-97|20140613\rP|1\rO|1|146||^^^TSH\\^^^FT4\\^^^FT3\rR|1|^^^TSH|1.22|uIU/mL|0.4 to 4.5|N||||||20131228162937\rR|2|^^^FT4|11.06|pg/mL|7.2 to 17.2|N||||||20131228161701\rR|3|^^^FT3|1.743|pg/mL|1.21 to 4.18|N||||||20131228162319\rL|1|N\r";

    [Fact] public void SuppliedSamplePreservesValuesAndAnalyzerTime()
    {
        var message = AstmParser.Parse(Sample);
        Assert.Equal("Received", message.Status); Assert.Equal(3, message.Results.Count);
        var tsh = message.Results[0];
        Assert.Equal("146", tsh.SampleId); Assert.Equal("TSH", tsh.TestCode);
        Assert.Equal("1.22", tsh.Value); Assert.Equal("uIU/mL", tsh.Unit);
        Assert.Equal("20131228162937", tsh.CompletedAt);
    }

    [Fact] public void MultipleOrdersKeepTheirOwnSamples()
    {
        var message = AstmParser.Parse("H|\\^&\rP|1\rO|1|A\rR|1|^^^TSH|<0.01|x\rO|2|B\rR|1|^^^FT4|>100|y\rL|1|N\r");
        Assert.Equal(new[] { "A", "B" }, message.Results.Select(r => r.SampleId));
        Assert.Equal(new[] { "<0.01", ">100" }, message.Results.Select(r => r.Value));
    }

    [Theory]
    [InlineData("H|\\^&\rR|1|^^^TSH|1.22|uIU/mL\rL|1|N\r")]
    [InlineData("H|\\^&\rO|1|146\rR|1|^^^TSH|1.22|uIU/mL\r")]
    [InlineData("H|\\^&\rO|1|146\rR|1|^^^TSH||uIU/mL\rL|1|N\r")]
    [InlineData("H|\\^&\rO|1|146\rP|2\rR|1|^^^TSH|1|x\rL|1|N\r")]
    public void AmbiguousOrIncompleteMessagesAreQuarantined(string raw)
    { var m = AstmParser.Parse(raw); Assert.Equal("Rejected", m.Status); Assert.Empty(m.Results); }

    [Fact] public void QueriesAreIdentifiedWithoutCreatingResults()
    {
        var m = AstmParser.Parse("H|\\^&\rQ|1|^146||ALL||||||||O\rL|1|N\r");
        Assert.Equal("Query", m.Status); Assert.Empty(m.Results);
    }

    [Fact] public async Task LegacyProtocolHandlesEveryByteInSeparateTcpRead()
    {
        var saved = new List<string>(); var replies = new List<byte>();
        var session = new AstmSession(false, (s, _) => { saved.Add(s); return Task.CompletedTask; }, (b, _) => { replies.Add(b); return Task.CompletedTask; });
        var bytes = new byte[] { 5, 2 }.Concat(Encoding.ASCII.GetBytes(Sample)).Concat(new byte[] { 3, 4 });
        foreach (var b in bytes) await session.FeedAsync(new byte[] { b });
        Assert.Equal(Sample, Assert.Single(saved)); Assert.Equal(new byte[] { 6, 6, 6, 6 }, replies);
    }

    [Fact] public async Task MissingEtxDoesNotSavePartialMessage()
    {
        var saved = new List<string>();
        var session = new AstmSession(false, (s, _) => { saved.Add(s); return Task.CompletedTask; }, (_, _) => Task.CompletedTask);
        await session.FeedAsync(new byte[] { 5, 2 }); await session.FeedAsync(Encoding.ASCII.GetBytes(Sample));
        Assert.Empty(saved);
    }

    [Fact] public async Task DoesNotAcknowledgeResultWhenDatabaseCommitFails()
    {
        var replies = new List<byte>();
        var session = new AstmSession(false, (_, _) => throw new IOException("DB unavailable"), (b, _) => { replies.Add(b); return Task.CompletedTask; });
        await session.FeedAsync(new byte[] { 5, 2 }); await session.FeedAsync(Encoding.ASCII.GetBytes(Sample));
        await Assert.ThrowsAsync<IOException>(() => session.FeedAsync(new byte[] { 3 }));
        Assert.Equal(new byte[] { 6, 6 }, replies);
    }

    [Fact] public async Task StandardChecksumSupportsSplitFramesAndLostAckRetransmission()
    {
        var saved = new List<string>(); var replies = new List<byte>();
        var session = new AstmSession(true, (s, _) => { saved.Add(s); return Task.CompletedTask; }, (b, _) => { replies.Add(b); return Task.CompletedTask; });
        await session.FeedAsync(new byte[] { 5 });
        var first = Frame('1', Sample[..100], 23); var last = Frame('2', Sample[100..], 3);
        foreach (var b in first) await session.FeedAsync(new byte[] { b });
        await session.FeedAsync(first); // repeated after lost ACK
        foreach (var b in last) await session.FeedAsync(new byte[] { b });
        await session.FeedAsync(last);
        Assert.Equal(Sample, Assert.Single(saved)); Assert.All(replies, b => Assert.Equal((byte)6, b));
    }

    [Fact] public async Task BadChecksumIsNakedAndCorrectRetransmissionSucceeds()
    {
        var saved = new List<string>(); var replies = new List<byte>();
        var session = new AstmSession(true, (s, _) => { saved.Add(s); return Task.CompletedTask; }, (b, _) => { replies.Add(b); return Task.CompletedTask; });
        await session.FeedAsync(new byte[] { 5 });
        var good = Frame('1', Sample, 3); var bad = good.ToArray(); bad[^4] = (byte)(bad[^4] == '0' ? '1' : '0');
        await session.FeedAsync(bad); Assert.Empty(saved); Assert.Equal((byte)21, replies[^1]);
        await session.FeedAsync(good); Assert.Single(saved); Assert.Equal((byte)6, replies[^1]);
    }

    [Fact] public async Task StandardOneRecordPerEtxFrameIsAssembledIntoOneMessage()
    {
        var saved = new List<string>(); var staged = new List<byte[]>();
        var session = new AstmSession(true, (s, _) => { saved.Add(s); return Task.CompletedTask; }, (_, _) => Task.CompletedTask,
            (b, _) => { staged.Add(b); return Task.CompletedTask; });
        await session.FeedAsync(new byte[] { 5 });
        var records = Sample.Split('\r', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < records.Length; i++)
            await session.FeedAsync(Frame((char)('0' + ((i + 1) % 8)), records[i] + "\r", 3));
        Assert.Equal(Sample, Assert.Single(saved)); Assert.Equal(records.Length - 1, staged.Count);
    }

    [Fact] public async Task IntermediateFrameIsNotAcknowledgedWhenDurableStagingFails()
    {
        var replies = new List<byte>();
        var session = new AstmSession(true, (_, _) => Task.CompletedTask, (b, _) => { replies.Add(b); return Task.CompletedTask; },
            (_, _) => throw new IOException("disk unavailable"));
        await session.FeedAsync(new byte[] { 5 });
        await Assert.ThrowsAsync<IOException>(() => session.FeedAsync(Frame('1', "H|\\^&\r", 3)));
        Assert.Equal(new byte[] { 6 }, replies);
    }

    [Fact] public async Task OversizedFramesAreRejected()
    {
        var session = new AstmSession(false, (_, _) => Task.CompletedTask, (_, _) => Task.CompletedTask);
        await session.FeedAsync(new byte[] { 5, 2 });
        await Assert.ThrowsAsync<InvalidDataException>(() => session.FeedAsync(Enumerable.Repeat((byte)'A', 1024 * 1024 + 1).ToArray()));
    }

    [Fact] public void ConfigRejectsWildcardBindAndSqlIdentifierInjection()
    {
        var c = new GatewayConfig { Password = "long-test-password", BindAddress = "0.0.0.0", DeviceAddress = "192.168.50.11" };
        Assert.Throws<ArgumentException>(c.Validate);
        c.BindAddress = "192.168.50.10"; c.Database = "db;DROP DATABASE postgres";
        Assert.Throws<ArgumentException>(c.Validate);
        c.Database = "lab_test"; c.Validate();
    }

    [Fact] public void DeferredDeviceSetupAcceptsNoEndpointsButStillValidatesDatabase()
    {
        var config = new GatewayConfig { Password = "long-test-password" };
        config.Validate(); Assert.False(config.HasDeviceConfiguration);
        config.DatabasePort = 0; Assert.Throws<ArgumentException>(config.Validate);
        config.DatabasePort = 5432; config.Password = "short"; Assert.Throws<ArgumentException>(config.Validate);
    }

    [Fact] public void PartiallyConfiguredDeviceIsRejectedAndExistingEndpointsRemainEnabled()
    {
        var config = new GatewayConfig { Password = "long-test-password", BindAddress = "192.168.50.10" };
        Assert.True(config.HasDeviceConfiguration); Assert.Throws<ArgumentException>(config.Validate);
        config.DeviceAddress = "192.168.50.11"; config.Validate();
        var roundtrip = System.Text.Json.JsonSerializer.Deserialize<GatewayConfig>(System.Text.Json.JsonSerializer.Serialize(config))!;
        Assert.True(roundtrip.HasDeviceConfiguration); roundtrip.Validate();
    }

    public static byte[] Frame(char number, string text, byte end)
    {
        var payload = Encoding.ASCII.GetBytes(number + text);
        var checksum = (payload.Sum(b => (int)b) + end) & 255;
        return new byte[] { 2 }.Concat(payload).Append(end).Concat(Encoding.ASCII.GetBytes(checksum.ToString("X2"))).Concat(new byte[] { 13, 10 }).ToArray();
    }
}
