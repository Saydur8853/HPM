using System.Text;
using System.Text.Json;
using Asoftpro.LabGateway;
using Xunit;

public class MindrayTests
{
    [Fact] public async Task BcChecksumMatchesPublishedRecordExamplesAndRejectsStandardChecksum()
    {
        var replies = new List<byte>(); var staged = new List<byte[]>();
        var session = new AstmSession(true, (_, _) => Task.CompletedTask, (b, _) => { replies.Add(b); return Task.CompletedTask; },
            (b, _) => { staged.Add(b); return Task.CompletedTask; }, mindrayChecksum: true);
        await session.FeedAsync(new byte[] { 5 });
        // Manual PDF page 94: Take Mode frame with published checksum BC (not D3).
        await session.FeedAsync(Encoding.ASCII.GetBytes("\x02" + "1H|\\^&|1\r\x17" + "A9\r\n")); // Wrong checksum.
        Assert.Equal((byte)21, replies[^1]);
        var header = Encoding.ASCII.GetBytes("1H|\\^&|1\r");
        var first = new byte[] { 2 }.Concat(header).Append((byte)23).Concat(Encoding.ASCII.GetBytes((header.Sum(b => (int)b) & 255).ToString("X2") + "\r\n")).ToArray();
        await session.FeedAsync(first);
        // Published example has number 4; drive intervening frame numbers before feeding it.
        foreach (var number in new[] { 2, 3 })
        {
            var body = Encoding.ASCII.GetBytes(number + "P|1\r");
            await session.FeedAsync(new byte[] { 2 }.Concat(body).Append((byte)23).Concat(Encoding.ASCII.GetBytes((body.Sum(b => (int)b) & 255).ToString("X2") + "\r\n")).ToArray());
        }
        var published = Encoding.ASCII.GetBytes("\x02" + "4R|1|^Take Mode^^08001|A||^|^^^^^^\r\x17" + "BC\r\n");
        await session.FeedAsync(published); Assert.Equal((byte)6, replies[^1]); Assert.Equal(4, staged.Count);
        await session.FeedAsync(published); Assert.Equal(4, staged.Count); // Lost ACK retry.
    }

    public const string BcMessage = "H|\\^&|1||Mindray^LabXpert^||||||Automated Count^00001|P|LIS2-A2|20140909170247\rP|1|||patientID2001|Michael^Jordan\rO|1|40139349110||||20140805085635\rR|1|^Take Mode^^08001|A||^|^^^^^^\rR|2|^Analyzer^^09001|2#||^|^^^^^^\rR|3|^WBC^^6690-2|15.22|10&S&9/L|4.00^12.00|H^^A^^^^\rR|4|^RBC Histogram. Left Line^^15051|29||^|^^^^^^\rL|1|N\r";
    public static string BcTubeMessage => BcMessage.Replace("patientID2001", "2612110001").Replace("O|1|40139349110", "O|1|2");
    public const string BsMessage = "MSH|^~\\&|Mindray|BS-240|||20120508094822||ORU^R01|1|P|2.3.1||||0||ASCII|||\rPID|1|1001|||Mike\rOBR|1|12345678|10|^|Y|20120405193926|20120405193914\rOBX|1|NM|2|TBil|100|umol/L|-|N|||F||100|20120405194245|||0|\rOBX|2|NM|5|ALT|98.2|U/L|-|H|||F||98.2|20120405194403|||0|\r";

    [Fact] public void BcAstmUsesMindrayCodeAndKeepsFlagsWithoutMetadataResults()
    {
        var parsed = MindrayAstmParser.Parse(BcMessage);
        var result = Assert.Single(parsed.Results);
        Assert.Equal("Received", parsed.Status); Assert.Equal("40139349110", result.SampleId);
        Assert.Equal("6690-2", result.TestCode); Assert.Equal("WBC", result.TestName);
        Assert.Equal("15.22", result.Value); Assert.Equal("10^9/L", result.Unit);
        Assert.Equal("H^^A^^^^", result.Flag); Assert.Equal("20140805085635", result.CompletedAt);
    }
    [Fact] public void BcQcInBothFormatsNeverCreatesPatientResults()
    {
        var qc = MindrayAstmParser.Parse(BcMessage.Replace("Automated Count^00001", "LJ QCR^00003"));
        Assert.Equal("QC", qc.Status); Assert.Empty(qc.Results);
        qc = MindrayAstmParser.Parse(BcMessage.Replace("^Take Mode^^08001|A", "^Qc Level^^05001|H"));
        Assert.Equal("QC", qc.Status); Assert.Empty(qc.Results);
    }
    [Fact] public void BcMissingSampleRejectsWholeMessage()
    { var p = MindrayAstmParser.Parse(BcMessage.Replace("O|1|40139349110", "O|1|")); Assert.Equal("Rejected", p.Status); Assert.Empty(p.Results); }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BcKeepsBothIdentifiersAndAlwaysUsesTheInpOutpBarcode(bool requireTube)
    {
        var result = Assert.Single(MindrayAstmParser.Parse(BcTubeMessage, requireTube).Results);
        Assert.Equal("2", result.SampleId);
        Assert.Equal("2612110001", result.InpOutpId);
        Assert.Equal("2612110001", result.HpmSampleId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BcUsesTheSampleIdWhenItHoldsTheTubeBarcode(bool requireTube)
    {
        var message = BcTubeMessage.Replace("O|1|2|", "O|1|2612110001|").Replace("2612110001|Michael", "|Michael");
        var parsed = MindrayAstmParser.Parse(message, requireTube);
        var result = Assert.Single(parsed.Results);
        Assert.Equal("Received", parsed.Status);
        Assert.Equal("2612110001", result.SampleId);
        Assert.Null(result.HpmSampleId);
    }

    [Fact]
    public void BcAcceptsTheSameTubeBarcodeInBothFields()
    {
        var message = BcTubeMessage.Replace("O|1|2|", "O|1|2612110001|");
        var result = Assert.Single(MindrayAstmParser.Parse(message, requireTubeBarcode: true).Results);
        Assert.Equal("2612110001", result.SampleId);
        Assert.Equal("2612110001", result.HpmSampleId);
    }

    [Fact]
    public void BcWithoutAnyTubeBarcodeIsSentAsIsUnlessATubeIsRequired()
    {
        var message = BcTubeMessage.Replace("2612110001|Michael", "|Michael");
        var result = Assert.Single(MindrayAstmParser.Parse(message).Results);
        Assert.Equal("2", result.SampleId);
        Assert.Null(result.HpmSampleId);
        Assert.Equal("Rejected", MindrayAstmParser.Parse(message, requireTubeBarcode: true).Status);
    }

    [Theory]
    [InlineData("2", "", "must contain")]
    [InlineData("2", "patient123", "must contain")]
    [InlineData("2612110002", "2612110001", "different possible")]
    [InlineData("SMP-25-12", "2612110001", "different possible")]
    public void BcHoldsMissingAndConflictingBarcodes(string sample, string inpOutpId, string expected)
    {
        var message = BcTubeMessage.Replace("O|1|2|", $"O|1|{sample}|").Replace("2612110001|Michael", $"{inpOutpId}|Michael");
        var parsed = MindrayAstmParser.Parse(message, requireTubeBarcode: true);
        Assert.Equal("Rejected", parsed.Status);
        Assert.Empty(parsed.Results);
        Assert.Contains(expected, parsed.Detail);
    }

    [Fact]
    public void BcDoesNotBorrowAnInpOutpIdFromThePreviousPatient()
    {
        var message = BcTubeMessage.Replace("L|1|N", "P|2\rO|1|3\rR|1|^WBC^^6690-2|14\rL|1|N");
        var parsed = MindrayAstmParser.Parse(message, requireTubeBarcode: true);
        Assert.Equal("Rejected", parsed.Status);
        Assert.Empty(parsed.Results);
    }

    [Fact]
    public void BcDoesNotSendTwoAnalyzerSamplesUnderOneInpOutpBarcode()
    {
        var message = BcTubeMessage.Replace("L|1|N", "O|2|3\rR|1|^WBC^^6690-2|14\rL|1|N");
        var parsed = MindrayAstmParser.Parse(message, requireTubeBarcode: true);
        Assert.Equal("Rejected", parsed.Status);
        Assert.Empty(parsed.Results);
        Assert.Contains("share the same", parsed.Detail);
    }

    [Fact] public void BsChemistryUsesBarcodeAndChannelNumber()
    {
        var p = Hl7Parser.Parse(BsMessage, "BS240"); Assert.Equal(2, p.Results.Count);
        Assert.Equal("12345678", p.Results[0].SampleId); Assert.Equal("2", p.Results[0].TestCode);
        Assert.Equal("TBil", p.Results[0].TestName); Assert.Equal("F", p.Results[0].SourceStatus);
        Assert.Equal("20120405194245", p.Results[0].CompletedAt);
        var ack = Encoding.ASCII.GetString(Hl7Parser.Acknowledge(BsMessage, p));
        Assert.Contains("|ACK^R01|1|P|2.3.1", ack); Assert.Contains("MSA|AA|1|", ack);
        Assert.StartsWith("\v", ack); Assert.EndsWith("\x1c\r", ack);
    }
    [Theory] [InlineData("1", "Calibration")] [InlineData("2", "QC")]
    public void BsNonPatientMessagesDoNotCreateResults(string type, string status)
    { var p = Hl7Parser.Parse(BsMessage.Replace("||||0||ASCII", "||||" + type + "||ASCII"), "BS240"); Assert.Equal(status, p.Status); Assert.Empty(p.Results); }
    [Fact] public void BsUnknownOrIncompleteResultsAreRejectedWithoutPartialRows()
    {
        foreach (var raw in new[] { BsMessage.Replace("ORU^R01", "QRY^Q02"), BsMessage.Replace("|5|ALT|98.2", "|5|ALT|"), BsMessage.Replace("|2.3.1|", "|2.5|"), BsMessage.Replace("|12345678|10|", "|||" ) })
        { var p = Hl7Parser.Parse(raw, "BS240"); Assert.Empty(p.Results); Assert.Contains("MSA|AR|1|", Encoding.ASCII.GetString(Hl7Parser.Acknowledge(raw, p))); }
    }
    [Fact] public async Task MllpHandlesFragmentationAndMultipleMessagesAndCommitsBeforeAck()
    {
        var saved = 0; var replies = 0;
        var session = new MllpSession((raw, _) => { Assert.Equal(BsMessage, raw); saved++; return Task.CompletedTask; },
            (_, _) => { Assert.Equal(saved, ++replies); return Task.CompletedTask; });
        foreach (var b in MllpSession.Frame(BsMessage).Concat(MllpSession.Frame(BsMessage))) await session.FeedAsync(new byte[] { b });
        Assert.Equal(2, replies); Assert.False(session.InTransmission);
    }
    [Fact] public async Task MllpDoesNotAcknowledgeDatabaseFailureOrBrokenFraming()
    {
        var replies = 0;
        var session = new MllpSession((_, _) => throw new IOException("DB unavailable"), (_, _) => { replies++; return Task.CompletedTask; });
        await Assert.ThrowsAsync<IOException>(() => session.FeedAsync(MllpSession.Frame(BsMessage)));
        Assert.Equal(0, replies);
        session = new MllpSession((_, _) => Task.CompletedTask, (_, _) => Task.CompletedTask);
        await Assert.ThrowsAsync<InvalidDataException>(() => session.FeedAsync(new byte[] { 11, 65, 28, 65 }));
    }
    [Fact] public void PerDeviceSettingsPreserveLegacyConfigAndRefusePortCollision()
    {
        var config = JsonSerializer.Deserialize<GatewayConfig>("{\"Password\":\"long-test-password\",\"BindAddress\":\"192.168.10.5\",\"DeviceAddress\":\"192.168.10.6\"}")!;
        config.SetDevice("BC760", new() { BindAddress = "192.168.10.5", DeviceAddress = "192.168.10.7", Port = 5001 });
        config.SetDevice("BS240", new() { BindAddress = "192.168.10.5", DeviceAddress = "192.168.10.8", Port = 7118 });
        config.Validate(); Assert.Equal(3, config.Connections.Count(c => c.Settings.Enabled));
        var copy = JsonSerializer.Deserialize<GatewayConfig>(JsonSerializer.Serialize(config))!; copy.Validate();
        Assert.Equal("192.168.10.6", copy.GetDevice("MAGLUMI800").DeviceAddress);
        copy.GetDevice("BS240").Port = 5001; Assert.Throws<ArgumentException>(copy.Validate);
    }
}
