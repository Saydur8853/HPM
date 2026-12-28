namespace Asoftpro.LabGateway;

// Select once per TCP connection, using the protocol's opening control byte.
// ASTM 1394 uses standard checksums, independently of the MAGLUMI framing setting.
public sealed class Bs240Session
{
    private readonly AstmSession astm;
    private readonly MllpSession hl7;
    private bool? useAstm;

    public Bs240Session(Func<string, CancellationToken, Task> persist,
        Func<byte[], CancellationToken, Task> reply,
        Func<byte[], CancellationToken, Task> stageFrame, Action<string>? reportFault = null)
    {
        astm = new AstmSession(true, persist, (b, ct) => reply(new[] { b }, ct), stageFrame, allowDirectStart: true, reportFault: reportFault);
        hl7 = new MllpSession(persist, reply);
    }

    public bool InTransmission => useAstm == true ? astm.InTransmission : hl7.InTransmission;
    /// <summary>The analyzer ended its transmission with EOT, so the line is free for the host's answer.</summary>
    public bool Idle => useAstm == true ? astm.Idle : !hl7.InTransmission;

    public async Task FeedAsync(ReadOnlyMemory<byte> chunk, CancellationToken ct = default)
    {
        if (useAstm == null)
        {
            var offset = 0;
            while (offset < chunk.Length && chunk.Span[offset] is 13 or 10) offset++;
            if (offset == chunk.Length) return;
            useAstm = chunk.Span[offset] switch
            {
                AstmSession.ENQ or AstmSession.STX => true,
                11 => false,
                _ => throw new InvalidDataException("BS-240 expects ASTM 1394 (ENQ/STX) or HL7/MLLP (0B). Check the analyzer protocol setting.")
            };
            chunk = chunk[offset..];
        }
        if (useAstm == true) await astm.FeedAsync(chunk, ct);
        else await hl7.FeedAsync(chunk, ct);
    }

    public static ParsedMessage Parse(string raw) => raw.StartsWith("H|", StringComparison.Ordinal)
        ? Bs240AstmParser.Parse(raw) : Hl7Parser.Parse(raw, "BS240");
}
