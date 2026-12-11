using System.ComponentModel.DataAnnotations;
using System.Text.RegularExpressions;

namespace Hpm.LabIntegration;

public sealed class GatewayResultRequest
{
    public Guid EventId { get; set; }
    [Required, StringLength(40)] public string DeviceId { get; set; } = "";
    [Required, StringLength(100)] public string SampleId { get; set; } = "";
    [Required, StringLength(100)] public string TestCode { get; set; } = "";
    [Required, StringLength(4000)] public string Value { get; set; } = "";
    [StringLength(50)] public string Unit { get; set; } = "";
    [StringLength(200)] public string ReferenceRange { get; set; } = "";
    [StringLength(30)] public string Flag { get; set; } = "";
    [StringLength(100)] public string CompletedAtRaw { get; set; } = "";
    [StringLength(30)] public string SourceStatus { get; set; } = "";

    public bool IsValid() => EventId != Guid.Empty && Validator.TryValidateObject(this, new ValidationContext(this), null, true);
}

public sealed record GatewayReceipt(Guid EventId, string Status);

public static class LabSampleCode
{
    public static bool IsTubeBarcode(string? code) =>
        code is { Length: 10 or 12 } && code[0] is >= '1' and <= '9' && code.All(c => c is >= '0' and <= '9');

    public static bool TryParse(string? value, out long memoId, out int serviceId)
    {
        memoId = 0; serviceId = 0;
        var match = Regex.Match(value ?? "", @"\ASMP-([1-9][0-9]{0,18})-([1-9][0-9]{0,9})\z", RegexOptions.CultureInvariant);
        return match.Success && long.TryParse(match.Groups[1].Value, out memoId)
            && int.TryParse(match.Groups[2].Value, out serviceId);
    }
}
