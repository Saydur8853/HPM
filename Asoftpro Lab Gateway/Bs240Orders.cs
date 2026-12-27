using System.Globalization;
using System.Text;

namespace Asoftpro.LabGateway;

/// <summary>
/// A BS-240 host query (Mindray LIS manual, ASTM part, record "Q"), sent when it reads a tube barcode with LIS
/// bidirectional communication on: H|\^&amp;|||…|||||||RQ|1394-97|…, Q|1|^&lt;barcode&gt;||||||||||O, L|1|N.
/// </summary>
/// <param name="SampleId">The tube barcode (Q-3, second component); empty when the analyzer asked by sample number or time range.</param>
/// <param name="Cancel">Q-13 is A: the analyzer withdrew its question, so nothing is sent back.</param>
public sealed record Bs240Query(string SampleId, bool Cancel)
{
    public const int MaxBarcode = 29;

    public static Bs240Query? TryParse(string message)
    {
        var records = message.Replace("\r\n", "\r").Replace('\n', '\r').Split('\r', StringSplitOptions.RemoveEmptyEntries);
        var q = records.FirstOrDefault(r => r.StartsWith("Q|", StringComparison.Ordinal));
        if (q == null) return null;
        var f = q.Split('|');
        var ids = Field(f, 2).Split('^');
        var barcode = (ids.Length > 1 ? ids[1] : "").Trim();
        // The reply carries the barcode back: printable ASCII only, none of the ASTM delimiters.
        if (barcode.Length > MaxBarcode || barcode.Any(c => c is < ' ' or > '~' or '|' or '\\' or '^' or '&')) barcode = "";
        return new(barcode, Field(f, 12).Trim() == "A");
    }

    private static string Field(string[] fields, int index) => index < fields.Length ? fields[index] : "";
}

public static class Bs240OrderReply
{
    /// <summary>
    /// The BS-240 here has no channel numbers set: it names a test by its full assay name, such as
    /// "Creatinine (Sarcosine Oxidase Method)", and HPM maps those names. They are sent back the same way.
    /// </summary>
    public const int MaxCode = 60;

    public static bool UsableCode(string code) => code.Length is > 0 and <= MaxCode
        && code.All(c => c is >= ' ' and <= '~' and not '|' and not '\\' and not '^' and not '&');

    /// <summary>
    /// "Return inquired sample information" (SA): no patient details go to the analyzer, only the tube barcode in O-4
    /// and its tests in O-5 as no^name^dilution^repeat, repeated with \. O-26 is Q, a query response. Every field is
    /// written, as the manual asks, even when it is empty.
    /// </summary>
    public static IReadOnlyList<string> Build(string barcode, IReadOnlyList<string> tests, DateTime now)
    {
        var stamp = now.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
        var order = new string[31];
        Array.Fill(order, "");
        order[0] = "O"; order[1] = "1"; order[3] = barcode;
        order[4] = string.Join("\\", tests.Select(t => "^" + t + "^^"));
        order[5] = "R"; order[6] = stamp; order[25] = "Q";
        return [Header("SA", stamp), "P|1" + new string('|', 33), string.Join('|', order), "L|1|N"];
    }

    /// <summary>Nothing for this tube: a query answer (QA) ended with I, "no information available from the last query".</summary>
    public static IReadOnlyList<string> NotFound(DateTime now) =>
        [Header("QA", now.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture)), "L|1|I"];

    private static string Header(string type, string stamp) => $"H|\\^&|||Asoftpro^^|||||||{type}|1394-97|{stamp}";
}

/// <summary>Standard ASTM E1381 frames, as the BS-240 sends and checks them.</summary>
public static class AstmFrames
{
    public const int MaxText = 240;

    /// <summary>
    /// One record per frame, as in the manual's "sent separately" examples; a record over 240 characters continues in
    /// the next frame (ETB). Frame numbers run 1…7, 0, 1…; the checksum covers the frame number to ETB/ETX.
    /// </summary>
    public static IReadOnlyList<byte[]> Build(IReadOnlyList<string> records)
    {
        var frames = new List<byte[]>();
        var number = 1;
        foreach (var record in records)
        {
            var text = record + "\r";
            for (var at = 0; at < text.Length; at += MaxText)
            {
                var last = at + MaxText >= text.Length;
                frames.Add(Frame(number % 8, text.Substring(at, last ? text.Length - at : MaxText), last ? AstmSession.ETX : AstmSession.ETB));
                number++;
            }
        }
        return frames;
    }

    public static byte[] Frame(int number, string text, byte end)
    {
        var body = Encoding.Latin1.GetBytes((char)('0' + number) + text);
        var sum = (body.Sum(b => b) + end) & 0xFF;
        return [AstmSession.STX, .. body, end, .. Encoding.ASCII.GetBytes(sum.ToString("X2", CultureInfo.InvariantCulture)), 13, 10];
    }
}

/// <summary>Which test codes each analyzer can take back in an order.</summary>
public static class OrderCodes
{
    public const string Bs240 = "BS240";

    public static bool Usable(string deviceId, string code) =>
        deviceId == Bs240 ? Bs240OrderReply.UsableCode(code) : MaglumiOrderReply.UsableCode(code);
}
