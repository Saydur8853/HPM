using System.Text.RegularExpressions;

namespace Asoftpro.LabGateway;

public static class Bs240AstmParser
{
    // Confirmed against the local BS-240 TCP capture: O-3 barcode, R-2 name,
    // R-3 first component value, R-11 timestamp. The fourth identifier component
    // is F in this profile; treating it as the test code maps every test to F.
    public static ParsedMessage Parse(string raw)
    {
        var records = raw.Replace("\r\n", "\r").Split('\r', StringSplitOptions.RemoveEmptyEntries);
        var header = records.FirstOrDefault()?.Split('|') ?? [];
        if (Field(header, 12) != "1394-97") return AstmParser.Parse(raw);
        if (Field(header, 0) != "H" || !records[^1].StartsWith("L|", StringComparison.Ordinal))
            return Reject("A complete BS-240 H...L message is required.");
        if (records.Any(r => r.StartsWith("Q|", StringComparison.Ordinal)))
            return new([], "Query", "BS-240 asked which tests a tube needs (host query); the gateway answers from HPM.");
        if (Field(header, 11) != "PR") return Reject("Unsupported BS-240 ASTM message type; retained for review.");
        var sample = "";
        var results = new List<ParsedResult>();
        var index = 0;
        foreach (var record in records)
        {
            index++;
            var fields = record.Split('|');
            if (fields[0] == "P") sample = "";
            if (fields[0] == "O")
            {
                sample = Field(fields, 3).Split('^')[0].Trim();
                if (sample.Length == 0) sample = Field(fields, 2).Split('^')[0].Trim();
                // The captured control was entered as a routine sample named M QC LEVEL 2.
                // Quarantine the entire message rather than create patient rows for it.
                if (Regex.IsMatch(sample, @"(^|[^A-Z0-9])QC([^A-Z0-9]|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                    return new([], "QC", "BS-240 QC-labelled sample retained separately; no patient results created.");
            }
            if (fields[0] != "R") continue;
            var identifier = Field(fields, 2).Split('^');
            var name = Field(identifier, 1).Trim();
            var code = Field(identifier, 0).Trim();
            if (code.Length == 0) code = name; // Channel is blank on the actual analyzer configuration.
            var value = Field(fields, 3).Split('^')[0].Trim();
            if (sample.Length == 0 || code.Length == 0 || value.Length == 0 || sample.Length > 100 || code.Length > 100 || value.Length > 4000)
                return Reject("BS-240 sample ID, test identifier or result is missing/oversized; no partial results saved.");
            results.Add(new(sample, code, value, Field(fields, 4), Field(fields, 5), Field(fields, 6), Field(fields, 11), index)
                { TestName = name, SourceStatus = Field(fields, 8) });
        }
        return results.Count == 0 ? Reject("BS-240 message contains no result records.")
            : new(results, "Received", "BS-240 ASTM results stored; pending matching and verification. Blank channels use analyzer test names as codes.");
    }

    private static string Field(string[] fields, int index) => index < fields.Length ? fields[index] : "";
    private static ParsedMessage Reject(string detail) => new([], "Rejected", detail);
}
