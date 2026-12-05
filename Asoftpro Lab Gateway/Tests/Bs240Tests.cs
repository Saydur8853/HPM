using System.Text;
using Asoftpro.LabGateway;
using Xunit;

public class Bs240Tests
{
    // Field layout and values from the local wire capture; no patient demographics.
    public const string CapturedMessage = "H|\\^&|||Mindry^^|||||||PR|1394-97|20261205174725\r"
        + "O|10|2^^|123|^Alanine Aminotransferase^^|R|20261203175052|20261203174942\r"
        + "R|84|^Alanine Aminotransferase^^F|17.755694^^^^|U/L|^|N||F|17.755694^^^^|0|20261203181528||Mindry^\rL|10|N\r";

    [Fact] public async Task DirectStxWithoutEnqAcceptsCapturedLayoutAndSubsequentMessages()
    {
        var saved = new List<string>(); var replies = new List<byte>();
        var session = new Bs240Session((raw, _) => { saved.Add(raw); return Task.CompletedTask; },
            (bytes, _) => { Assert.NotEmpty(saved); replies.AddRange(bytes); return Task.CompletedTask; }, (_, _) => Task.CompletedTask);
        var first = AstmTests.Frame('1', CapturedMessage, 3);
        foreach (var b in first) await session.FeedAsync(new[] { b });
        await session.FeedAsync(first); // Exact retry must ACK without a second persist.
        Assert.Single(saved); Assert.False(session.InTransmission);
        await session.FeedAsync(AstmTests.Frame('1', CapturedMessage.Replace("|123|", "|456|"), 3));
        Assert.Equal(2, saved.Count); Assert.Equal(new byte[] { 6, 6, 6 }, replies);
        var result = Assert.Single(Bs240Session.Parse(saved[0]).Results);
        Assert.Equal("123", result.SampleId); Assert.Equal("Alanine Aminotransferase", result.TestCode);
        Assert.Equal("Alanine Aminotransferase", result.TestName); Assert.Equal("17.755694", result.Value);
        Assert.Equal("20261203181528", result.CompletedAt);
        Assert.Equal("F", result.SourceStatus);
    }

    [Fact] public void CapturedQcLabelsAndInvalidFieldsNeverBecomePatientResults()
    {
        var qc = Bs240Session.Parse(CapturedMessage.Replace("|123|", "|M QC LEVEL 2|"));
        Assert.Equal("QC", qc.Status); Assert.Empty(qc.Results);
        foreach (var raw in new[] { CapturedMessage.Replace("|2^^|123|", "|||"),
            CapturedMessage.Replace("|17.755694^^^^|U/L", "||U/L"), CapturedMessage.Replace("\rL|10|N\r", "\r"),
            CapturedMessage.Replace("|PR|1394-97", "|XX|1394-97") })
        { var parsed = Bs240Session.Parse(raw); Assert.Equal("Rejected", parsed.Status); Assert.Empty(parsed.Results); }
    }

    [Fact] public async Task DirectStartStillRejectsCorruptChecksumAndDoesNotAckFailedCommit()
    {
        var saved = 0; var replies = new List<byte>();
        var session = new Bs240Session((_, _) => { saved++; throw new IOException("DB unavailable"); },
            (bytes, _) => { replies.AddRange(bytes); return Task.CompletedTask; }, (_, _) => Task.CompletedTask);
        var frame = AstmTests.Frame('1', CapturedMessage, 3); var bad = frame.ToArray(); bad[^4] = (byte)'Z';
        await session.FeedAsync(bad); Assert.Equal(0, saved); Assert.Equal(new byte[] { 21 }, replies);
        await Assert.ThrowsAsync<IOException>(() => session.FeedAsync(frame));
        Assert.Equal(new byte[] { 21 }, replies);
    }

    // Synthetic ASTM fixture; actual BS-240 identifiers still need analyzer verification.
    private const string Message = "H|\\^&\rP|1\rO|1|SAMPLE-240\rR|1|^^^ALT|98.2|U/L|0^40|H||F||||20261205163200\rL|1|N\r";

    [Fact] public async Task AstmHandshakeFragmentationChecksumRetryAndParsing()
    {
        var saved = new List<string>(); var replies = new List<byte>(); var staged = 0;
        var session = new Bs240Session((raw, _) => { saved.Add(raw); return Task.CompletedTask; },
            (bytes, _) => { replies.AddRange(bytes); return Task.CompletedTask; },
            (_, _) => { staged++; return Task.CompletedTask; });
        await session.FeedAsync(new byte[] { 13, 10 });
        await session.FeedAsync(new byte[] { 5 });
        Assert.True(session.InTransmission); Assert.Equal(new byte[] { 6 }, replies);
        var first = AstmTests.Frame('1', Message[..20], 23);
        foreach (var b in first) await session.FeedAsync(new[] { b });
        await session.FeedAsync(first); // Lost ACK: do not stage the frame twice.
        Assert.Equal(1, staged); Assert.Empty(saved);
        var last = AstmTests.Frame('2', Message[20..], 3);
        var bad = last.ToArray(); bad[^4] = (byte)'Z';
        await session.FeedAsync(bad); Assert.Equal((byte)21, replies[^1]); Assert.Empty(saved);
        foreach (var b in last) await session.FeedAsync(new[] { b });
        await session.FeedAsync(last);
        await session.FeedAsync(new byte[] { 4 });
        Assert.False(session.InTransmission);
        Assert.Equal(Message, Assert.Single(saved));
        var result = Assert.Single(Bs240Session.Parse(saved[0]).Results);
        Assert.Equal("SAMPLE-240", result.SampleId); Assert.Equal("ALT", result.TestCode);
        Assert.Equal("98.2", result.Value); Assert.Equal("U/L", result.Unit);
    }

    [Fact] public async Task Hl7StillWorksWithFragmentedAndCoalescedMessages()
    {
        var saved = new List<string>(); var replies = new List<byte[]>();
        var session = new Bs240Session((raw, _) => { saved.Add(raw); return Task.CompletedTask; },
            (bytes, _) => { Assert.Equal(saved.Count, replies.Count + 1); replies.Add(bytes); return Task.CompletedTask; },
            (_, _) => throw new Exception("HL7 must not stage ASTM frames."));
        foreach (var b in MllpSession.Frame(MindrayTests.BsMessage)) await session.FeedAsync(new[] { b });
        await session.FeedAsync(MllpSession.Frame(MindrayTests.BsMessage).Concat(MllpSession.Frame(MindrayTests.BsMessage)).ToArray());
        Assert.Equal(3, saved.Count); Assert.False(session.InTransmission);
        Assert.All(replies, bytes => Assert.Contains("MSA|AA|1|", Encoding.ASCII.GetString(bytes)));
        Assert.Equal(2, Bs240Session.Parse(saved[0]).Results.Count);
    }

    [Fact] public async Task AstmDoesNotAckWhenPersistenceFails()
    {
        var replies = new List<byte>();
        var session = new Bs240Session((_, _) => throw new IOException("DB unavailable"),
            (bytes, _) => { replies.AddRange(bytes); return Task.CompletedTask; }, (_, _) => Task.CompletedTask);
        await session.FeedAsync(new byte[] { 5 });
        await Assert.ThrowsAsync<IOException>(() => session.FeedAsync(AstmTests.Frame('1', Message, 3)));
        Assert.Equal(new byte[] { 6 }, replies);
    }

    [Fact] public async Task UnknownProtocolIsReportedAndIncompleteMessagesAreNotSaved()
    {
        var saved = 0;
        var session = new Bs240Session((_, _) => { saved++; return Task.CompletedTask; },
            (_, _) => Task.CompletedTask, (_, _) => Task.CompletedTask);
        await Assert.ThrowsAsync<InvalidDataException>(() => session.FeedAsync(new byte[] { 65 }));
        await session.FeedAsync(new byte[] { 5 });
        await session.FeedAsync(AstmTests.Frame('1', "H|\\^&\rO|1|SAMPLE-240\r", 23));
        await session.FeedAsync(new byte[] { 4 });
        Assert.Equal(0, saved);
        Assert.Empty(Bs240Session.Parse("H|\\^&\rR|1|^^^ALT|98.2|U/L\rL|1|N\r").Results);
    }
}
