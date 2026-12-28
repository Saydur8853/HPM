using System.Globalization;
using System.Text;

namespace Asoftpro.LabGateway;

public sealed record ParsedResult(string SampleId, string TestCode, string Value, string Unit, string ReferenceRange, string Flag, string CompletedAt, int RecordIndex)
{
    public string TestName { get; init; } = "";
    public string SourceStatus { get; init; } = "";
    public string InpOutpId { get; init; } = "";
    public string? HpmSampleId { get; init; }
}
public sealed record ParsedMessage(IReadOnlyList<ParsedResult> Results, string Status, string Detail);

public static class AstmParser
{
    public static ParsedMessage Parse(string message)
    {
        var records = message.Replace("\r\n", "\r").Replace('\n', '\r').Split('\r', StringSplitOptions.RemoveEmptyEntries);
        if (records.Length < 2 || !records[0].StartsWith("H|", StringComparison.Ordinal) || !records[^1].StartsWith("L|", StringComparison.Ordinal))
            return new([], "Rejected", "A complete H...L message is required.");
        string? sample = null;
        var results = new List<ParsedResult>();
        var query = false;
        var index = 0;
        foreach (var record in records)
        {
            index++;
            var f = record.Split('|');
            if (f[0] == "Q") query = true;
            if (f[0] == "P") sample = null;
            if (f[0] == "O")
            {
                sample = f.Length > 2 ? f[2].Split('^')[0].Trim() : null;
                if (string.IsNullOrEmpty(sample)) return new([], "Rejected", "Order record has no sample ID.");
            }
            if (f[0] != "R") continue;
            if (string.IsNullOrWhiteSpace(sample)) return new([], "Rejected", "Result has no preceding sample/order record.");
            if (f.Length < 5) return new([], "Rejected", "Result record is incomplete.");
            var components = f[2].Split('^');
            var code = components.Length >= 4 ? components[3] : f[2];
            if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(f[3]))
                return new([], "Rejected", "Result test code or value is missing.");
            if (sample.Length > 100 || code.Length > 100 || f[3].Length > 4000)
                return new([], "Rejected", "Result exceeds configured field limits.");
            results.Add(new(sample, code, f[3], Field(f, 4), Field(f, 5), Field(f, 6), Field(f, 12), index)
                { SourceStatus = Field(f, 8).Trim() });
        }
        if (query) return new([], "Query", "Order query: the analyzer read a tube and asked which tests to run.");
        return results.Count > 0 ? new(results, "Received", "Pending sample matching and verification; not published.")
            : new([], "Rejected", "Message contains no result records.");
    }
    private static string Field(string[] values, int i) => values.Length > i ? values[i] : "";
}

// Stateful decoder: TCP reads are arbitrary fragments, not ASTM message boundaries.
public sealed class AstmSession
{
    public const byte ENQ = 5, ACK = 6, NAK = 21, STX = 2, ETX = 3, EOT = 4, ETB = 23, CR = 13, LF = 10;
    private const int Limit = 1024 * 1024;
    private readonly bool standard;
    private readonly bool mindray;
    private readonly bool allowDirectStart;
    private readonly Action<string>? reportFault;
    private readonly Func<string, CancellationToken, Task> persist;
    private readonly Func<byte, CancellationToken, Task> reply;
    private readonly Func<byte[], CancellationToken, Task> stageFrame;
    private readonly List<byte> frame = [];
    private readonly StringBuilder message = new();
    private bool active, inFrame, awaitingTrailer;
    private bool legacyComplete;
    private byte terminator;
    private int trailerCount;
    private readonly byte[] trailer = new byte[4];
    private byte? lastNumber;
    private byte[]? lastFrame;
    private byte lastTerminator;
    public bool InTransmission => active && !(allowDirectStart && legacyComplete);
    /// <summary>No transmission open at all: the sender ended with EOT (or never started).</summary>
    public bool Idle => !active;

    public AstmSession(bool standardChecksum, Func<string, CancellationToken, Task> persistMessage, Func<byte, CancellationToken, Task> sendReply,
        Func<byte[], CancellationToken, Task>? persistFrame = null, bool mindrayChecksum = false, bool allowDirectStart = false, Action<string>? reportFault = null)
        => (standard, persist, reply, stageFrame, mindray, this.allowDirectStart, this.reportFault) = (standardChecksum, persistMessage, sendReply, persistFrame ?? ((_, _) => Task.CompletedTask), mindrayChecksum, allowDirectStart, reportFault);

    public async Task FeedAsync(ReadOnlyMemory<byte> chunk, CancellationToken ct = default)
    {
        // Copy avoids retaining a Span across awaits.
        foreach (var b in chunk.ToArray())
        {
            if (awaitingTrailer)
            {
                trailer[trailerCount++] = b;
                if (trailerCount == 4) await CompleteStandardFrame(ct);
                continue;
            }
            if (inFrame)
            {
                if (b == ETX || (standard && b == ETB))
                {
                    inFrame = false;
                    if (standard) { terminator = b; awaitingTrailer = true; trailerCount = 0; }
                    else
                    {
                        message.Append(Encoding.Latin1.GetString(frame.ToArray()));
                        await persist(message.ToString(), ct); // ACK only after durable DB commit.
                        message.Clear(); legacyComplete = true;
                        await reply(ACK, ct);
                    }
                }
                else
                {
                    if (b < 32 && b is not CR and not LF and not 9)
                        throw new InvalidDataException("Unexpected control byte inside ASTM frame.");
                    frame.Add(b);
                    if (mindray && frame.Count > 63994) throw new InvalidDataException("Mindray ASTM frame exceeds 64,000 bytes.");
                    if (frame.Count + message.Length > Limit) throw new InvalidDataException("ASTM message exceeds 1 MiB.");
                }
                continue;
            }
            if (b == ENQ)
            {
                Reset(); active = true; await reply(ACK, ct);
            }
            else if (b == STX)
            {
                if (!active && standard && allowDirectStart) active = true;
                if (!active || (legacyComplete && !standard)) { await RejectAsync("Unexpected STX: missing ENQ or previous transmission not ended.", ct); continue; }
                frame.Clear(); inFrame = true;
                if (!standard) await reply(ACK, ct); // Documented MAGLUMI legacy exchange.
            }
            else if (b == EOT)
            {
                Reset();
                if (!standard) await reply(ACK, ct);
            }
            else if (b == ACK && !standard) { } // A late ACK to the gateway's own order reply.
            else if (b is not CR and not LF) await RejectAsync("Unexpected control/data byte outside an ASTM frame. Check protocol and framing.", ct);
        }
    }

    private async Task CompleteStandardFrame(CancellationToken ct)
    {
        awaitingTrailer = false;
        var bytes = frame.ToArray();
        // BC-700 series section 3.3.5 and its R-record examples exclude ETB/ETX from the checksum.
        var sum = (bytes.Sum(b => (int)b) + (mindray ? 0 : terminator)) & 255;
        var hex = Encoding.ASCII.GetString(trailer, 0, 2);
        if (bytes.Length == 0 || bytes[0] < '0' || bytes[0] > '7' || trailer[2] != CR || trailer[3] != LF ||
            !byte.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var expected) || expected != sum)
        { await RejectAsync("Invalid ASTM frame number, checksum or CR/LF trailer.", ct); return; }
        var number = bytes[0];
        var content = Encoding.Latin1.GetString(bytes, 1, bytes.Length - 1);
        if (lastNumber == number)
        {
            // A lost ACK causes exact frame retransmission. Do not append it twice.
            if (lastFrame != null && terminator == lastTerminator && bytes.SequenceEqual(lastFrame))
            { await reply(ACK, ct); return; }
            else if (!(allowDirectStart && legacyComplete && number == '1' && content.StartsWith("H|", StringComparison.Ordinal)))
            { await RejectAsync("Retransmitted frame number has different content.", ct); return; }
        }
        if (allowDirectStart && legacyComplete && number == '1' && content.StartsWith("H|", StringComparison.Ordinal))
        { Reset(); active = true; }
        var expectedNumber = lastNumber == null ? (byte)'1' : (byte)('0' + ((lastNumber.Value - '0' + 1) % 8));
        if (number != expectedNumber) { await RejectAsync("Out-of-sequence ASTM frame number.", ct); return; }
        if (legacyComplete) { await RejectAsync("Unexpected frame after complete message; expected a new transmission.", ct); return; }
        if (message.Length + content.Length > Limit) throw new InvalidDataException("ASTM message exceeds 1 MiB.");
        var combined = message + content;
        var lastRecord = combined.TrimEnd('\r', '\n').Split('\r', '\n').LastOrDefault();
        // Standard senders may use one ETX frame per record; ETX alone is not a complete H...L message.
        if (terminator == ETX && lastRecord?.StartsWith("L|", StringComparison.Ordinal) == true)
        {
            await persist(combined, ct);
            message.Clear(); legacyComplete = true;
        }
        else
        {
            // Intermediate frames must reach durable storage before their ACK is sent.
            await stageFrame(bytes.Concat(new[] { terminator }).ToArray(), ct);
            message.Append(content);
        }
        lastNumber = number; lastFrame = bytes; lastTerminator = terminator;
        await reply(ACK, ct);
    }

    private void Reset()
    {
        active = inFrame = awaitingTrailer = legacyComplete = false;
        frame.Clear(); message.Clear(); lastNumber = null; lastFrame = null; trailerCount = 0;
    }

    private async Task RejectAsync(string detail, CancellationToken ct)
    {
        reportFault?.Invoke(detail);
        await reply(NAK, ct);
    }
}
