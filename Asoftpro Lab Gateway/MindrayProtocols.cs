using System.Text;
using Hpm.LabIntegration;

namespace Asoftpro.LabGateway;

public static class MindrayAstmParser
{
    /// <summary>
    /// The HPM tube barcode is taken from whichever field holds one: the order's Sample ID or the patient's Inp./outp. ID.
    /// Two different barcodes (or a legacy SMP code beside a barcode) are held for correction, never guessed.
    /// requireTubeBarcode (the connection's barcode setting): a message with no tube barcode in either field is held too;
    /// otherwise it is sent under its Sample ID and waits in HPM for matching.
    /// </summary>
    public static ParsedMessage Parse(string raw, bool requireTubeBarcode = false)
    {
        var records = raw.Split('\r', StringSplitOptions.RemoveEmptyEntries);
        if (records.Length < 2 || !records[0].StartsWith("H|\\^&|") || !records[^1].StartsWith("L|"))
            return new([], "Rejected", "A complete Mindray H...L message with standard delimiters is required.");
        var header = records[0].Split('|');
        var type = Field(header, 10).Split('^');
        if (type.LastOrDefault() is "00003" or "00004" || Field(header, 10).Contains("QCR", StringComparison.OrdinalIgnoreCase))
            return new([], "QC", "QC transmission retained separately from patient results.");
        if (records.Any(r => r.StartsWith("Q|"))) return new([], "Query", "Order download is not enabled.");
        // QC can also be transmitted as a common sample. The QC-level marker remains present.
        if (records.Where(r => r.StartsWith("R|")).Any(r => Field(r.Split('|'), 2).Split('^').LastOrDefault() == "05001"))
            return new([], "QC", "QC sample retained; no patient results created.");
        if (type.LastOrDefault() != "00001") return new([], "Rejected", "Unsupported Mindray message type; retained for review.");
        var results = new List<ParsedResult>();
        var sampleByBarcode = new Dictionary<string, string>(StringComparer.Ordinal);
        var sample = ""; var inpOutpId = ""; var time = ""; var index = 0;
        foreach (var record in records)
        {
            index++; var f = record.Split('|');
            if (f[0] == "P")
            {
                sample = "";
                // labXpert ASTM P record, fifth field: patient ID shown as Inp./outp. ID.
                inpOutpId = Decode(Field(f, 4)).Trim();
            }
            if (f[0] == "O") { sample = Decode(Field(f, 2)).Split('^')[0]; time = Field(f, 6); }
            if (f[0] != "R") continue;
            var identifier = Field(f, 2).Split('^');
            var code = Field(identifier, 3); var name = Decode(Field(identifier, 1));
            if (IsMetadata(code, name)) continue;
            if (sample.Length == 0 || code.Length == 0 || Field(f, 3).Length == 0)
                return new([], "Rejected", "Sample ID, test code or result is missing; no partial results saved.");
            var sampleIsTube = LabSampleCode.IsTubeBarcode(sample);
            var inpOutpIsTube = LabSampleCode.IsTubeBarcode(inpOutpId);
            if (inpOutpIsTube && sample != inpOutpId && (sampleIsTube || LabSampleCode.TryParse(sample, out _, out _)))
                return new([], "Rejected", "Sample ID and Inp./outp. ID identify different possible HPM specimens. Resolve the conflicting IDs on the analyzer before resending.");
            var tube = inpOutpIsTube ? inpOutpId : sampleIsTube ? sample : null;
            if (requireTubeBarcode && tube == null)
                return new([], "Rejected", "Sample ID or Inp./outp. ID must contain the complete HPM tube barcode for this connection. Check the raw message and resend the corrected sample.");
            if (tube != null && !sampleByBarcode.TryAdd(tube, sample) && sampleByBarcode[tube] != sample)
                return new([], "Rejected", "Different analyzer samples share the same HPM tube barcode in this message. Check each tube before resending.");
            results.Add(new(sample, code, Decode(Field(f, 3)), Decode(Field(f, 4)), Field(f, 5), Field(f, 6), time, index)
            {
                TestName = name, SourceStatus = Field(f, 8).Trim(), InpOutpId = inpOutpId,
                // Only a barcode found in Inp./outp. ID needs its own match ID; otherwise HPM matches the Sample ID itself.
                HpmSampleId = inpOutpIsTube ? inpOutpId : null
            });
        }
        return new(results, results.Count > 0 ? "Received" : "No results", "Mindray ASTM message retained; results await matching and verification.");
    }
    internal static string Field(string[] fields, int index) => index < fields.Length ? fields[index] : "";
    private static string Decode(string s) => s.Replace("&S&", "^").Replace("&F&", "|").Replace("&R&", "\\").Replace("&E&", "&");
    private static bool IsMetadata(string code, string name) => code.StartsWith("080") || code.StartsWith("090") || code.StartsWith("010") || code.StartsWith("050")
        || name.Contains("graph", StringComparison.OrdinalIgnoreCase) || name.Contains("histogram", StringComparison.OrdinalIgnoreCase)
        || (code.Length == 5 && int.TryParse(code, out var number) && number is >= 15000 and <= 15999);
}

public static class Hl7Parser
{
    internal static string F(string[] f, int i) => i < f.Length ? f[i] : "";
    public static ParsedMessage Parse(string raw, string deviceId)
    {
        var records = raw.Split('\r', StringSplitOptions.RemoveEmptyEntries);
        var h = records.FirstOrDefault()?.Split('|') ?? [];
        if (F(h, 0) != "MSH" || F(h, 1) != "^~\\&" || F(h, 9).Length == 0 || F(h, 11) != "2.3.1")
            return new([], "Rejected", "Expected HL7 2.3.1 header, standard delimiters and message control ID.");
        if (F(h, 8) != "ORU^R01") return new([], "Unsupported", "Only result upload ORU^R01 is enabled; order downloads are disabled.");
        if (deviceId != "BS240") return new([], "Rejected", "Unsupported HL7 device.");
        if (F(h, 15) is "1" or "2") return new([], F(h, 15) == "1" ? "Calibration" : "QC", "Non-patient message retained; no patient results created.");
        if (F(h, 15) is not ("" or "0")) return new([], "Rejected", "Unknown chemistry result type.");
        var results = new List<ParsedResult>(); var sample = ""; var time = ""; var index = 0;
        foreach (var record in records)
        {
            index++; var f = record.Split('|');
            if (f[0] == "PID") sample = "";
            if (f[0] == "OBR") { sample = F(f, 2).Length > 0 ? F(f, 2) : F(f, 3); time = F(f, 7); }
            if (f[0] != "OBX") continue;
            if (sample.Length == 0 || F(f, 3).Length == 0 || F(f, 5).Length == 0 || F(f, 2) is not ("NM" or "ST")
                || F(f, 11) is not ("F" or "C" or "P"))
                return new([], "Rejected", "Missing sample/test/value, unsupported value type or result status; no partial results saved.");
            results.Add(new(Unescape(sample.Split('^')[0]), F(f, 3), Unescape(F(f, 5)), Unescape(F(f, 6)), Unescape(F(f, 7)), F(f, 8),
                F(f, 14).Length > 0 ? F(f, 14) : time, index) { TestName = Unescape(F(f, 4)), SourceStatus = F(f, 11) });
        }
        return new(results, results.Count > 0 ? "Received" : "Rejected", results.Count > 0
            ? "Chemistry results stored; pending matching and verification." : "No result observations found.");
    }
    private static string Unescape(string s) => s.Replace("\\F\\", "|").Replace("\\S\\", "^").Replace("\\R\\", "~").Replace("\\T\\", "&").Replace("\\E\\", "\\");

    public static byte[] Acknowledge(string raw, ParsedMessage parsed)
    {
        var h = raw.Split('\r')[0].Split('|');
        if (F(h, 0) != "MSH" || F(h, 1) != "^~\\&" || string.IsNullOrEmpty(F(h, 9)))
            throw new InvalidDataException("Cannot acknowledge an invalid HL7 header.");
        var code = parsed.Status is "Rejected" or "Unsupported" ? "AR" : "AA";
        // Mirror sender/receiver, version, processing ID and the chemistry result-type field.
        var response = $"MSH|^~\\&|{F(h, 4)}|{F(h, 5)}|{F(h, 2)}|{F(h, 3)}|{DateTime.Now:yyyyMMddHHmmss}||ACK^R01|{F(h, 9)}|{F(h, 10)}|{F(h, 11)}||||{F(h, 15)}||ASCII|||\rMSA|{code}|{F(h, 9)}|{(code == "AA" ? "Message accepted" : "Unsupported or invalid result")}|||{(code == "AA" ? "0" : "207")}\r";
        return MllpSession.Frame(response);
    }
}

public sealed class MllpSession(Func<string, CancellationToken, Task> persist, Func<byte[], CancellationToken, Task> reply)
{
    private readonly List<byte> buffer = new();
    private bool active, end;
    public bool InTransmission => active;
    public static byte[] Frame(string raw) => new byte[] { 11 }.Concat(Encoding.Latin1.GetBytes(raw)).Concat(new byte[] { 28, 13 }).ToArray();
    public async Task FeedAsync(ReadOnlyMemory<byte> chunk, CancellationToken ct = default)
    {
        foreach (var b in chunk.ToArray())
        {
            if (!active)
            {
                if (b == 11) { active = true; buffer.Clear(); }
                else if (b is not 13 and not 10) throw new InvalidDataException("Expected MLLP start block.");
                continue;
            }
            if (end)
            {
                if (b != 13) throw new InvalidDataException("Expected MLLP end carriage return.");
                var raw = Encoding.Latin1.GetString(buffer.ToArray());
                var parsed = Hl7Parser.Parse(raw, "BS240");
                await persist(raw, ct); // Database commit must precede application acknowledgment.
                await reply(Hl7Parser.Acknowledge(raw, parsed), ct);
                active = end = false; buffer.Clear(); continue;
            }
            if (b == 28) { end = true; continue; }
            if (b < 32 && b != 13) throw new InvalidDataException("Unexpected control byte in HL7 message.");
            buffer.Add(b);
            if (buffer.Count > 1024 * 1024) throw new InvalidDataException("HL7 message exceeds 1 MiB.");
        }
    }
}
