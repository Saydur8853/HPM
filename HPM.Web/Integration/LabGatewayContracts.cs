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

/// <summary>
/// One picture from a DICOM machine (ultrasound, X-ray ...), turned into a JPEG on the lab PC and sent to HPM.
/// HPM matches it to a bill by the Patient ID or Accession Number typed on the machine (bill number B00000123
/// or the patient PID); one it cannot match waits on the imaging report page for someone to attach it.
/// </summary>
public sealed class GatewayImageRequest
{
    public const int MaxImageBytes = 6 * 1024 * 1024;
    public const int MaxBytes = MaxImageBytes / 3 * 4 + 16384;
    public Guid EventId { get; set; }
    [Required, StringLength(40)] public string DeviceId { get; set; } = "";
    [StringLength(64)] public string DeviceName { get; set; } = "";
    [StringLength(64)] public string PatientId { get; set; } = "";
    [StringLength(100)] public string PatientName { get; set; } = "";
    [StringLength(64)] public string AccessionNumber { get; set; } = "";
    [StringLength(16)] public string Modality { get; set; } = "";
    [StringLength(100)] public string StudyDescription { get; set; } = "";
    [StringLength(64)] public string StudyInstanceUid { get; set; } = "";
    [StringLength(64)] public string SopInstanceUid { get; set; } = "";
    /// <summary>Study/acquisition date and time as the machine wrote them (yyyyMMdd and HHmmss).</summary>
    [StringLength(8)] public string StudyDate { get; set; } = "";
    [StringLength(16)] public string StudyTime { get; set; } = "";
    public int Width { get; set; }
    public int Height { get; set; }
    /// <summary>The JPEG, base64.</summary>
    [Required] public string JpegBase64 { get; set; } = "";

    public bool IsValid() => EventId != Guid.Empty && Width is >= 0 and <= 20000 && Height is >= 0 and <= 20000
        && JpegBase64.Length is > 0 and <= MaxImageBytes / 3 * 4 + 4
        && Validator.TryValidateObject(this, new ValidationContext(this), null, true);
}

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

/// <summary>
/// What the lab PC's gateway checks about itself once a minute (network, analyzers, database, HPM Sync) and sends
/// to HPM, so the App Owner sees the lab's state without visiting it. The gateway runs the checks on its own.
/// </summary>
public sealed class GatewayHealthReport
{
    public const int MaxBytes = 65536;
    [Required, StringLength(20)] public string Version { get; set; } = "";
    [StringLength(100)] public string MachineName { get; set; } = "";
    public DateTimeOffset GeneratedAt { get; set; }
    public DateTimeOffset? RunningSince { get; set; }
    [Required, StringLength(10)] public string Overall { get; set; } = GatewayHealthStatus.Ok;
    public List<GatewayHealthCheck> Checks { get; set; } = [];
    public List<GatewayHealthDevice> Devices { get; set; } = [];
    public GatewayHealthSync Sync { get; set; } = new();
    public List<GatewayHealthProblem> RecentProblems { get; set; } = [];

    public bool IsValid() =>
        Valid(this) && GatewayHealthStatus.IsKnown(Overall) && Sync is not null && Valid(Sync)
        && Checks is { Count: <= 40 } && Checks.All(x => x is not null && Valid(x) && GatewayHealthStatus.IsKnown(x.Status))
        && Devices is { Count: <= 12 } && Devices.All(x => x is not null && Valid(x))
        && RecentProblems is { Count: <= 30 } && RecentProblems.All(x => x is not null && Valid(x));

    private static bool Valid(object value) => Validator.TryValidateObject(value, new ValidationContext(value), null, true);
}

public static class GatewayHealthStatus
{
    public const string Ok = "OK", Warning = "Warning", Error = "Error";
    public static bool IsKnown(string? status) => status is Ok or Warning or Error;
    public static int Rank(string? status) => status switch { Error => 2, Warning => 1, _ => 0 };
    public static string Worst(IEnumerable<string> statuses) => statuses.Aggregate(Ok, (a, b) => Rank(b) > Rank(a) ? b : a);
}

/// <summary>One check: the receiver, its database, the lab network, an analyzer, the internet, HPM Sync.</summary>
public sealed class GatewayHealthCheck
{
    [Required, StringLength(60)] public string Key { get; set; } = "";
    [Required, StringLength(10)] public string Status { get; set; } = GatewayHealthStatus.Ok;
    [Required, StringLength(120)] public string Title { get; set; } = "";
    [StringLength(600)] public string Detail { get; set; } = "";
    /// <summary>What a person must do; empty when nothing.</summary>
    [StringLength(600)] public string Action { get; set; } = "";
    /// <summary>What the gateway fixed on its own during this check; empty when nothing.</summary>
    [StringLength(300)] public string AutoFixed { get; set; } = "";
}

public sealed class GatewayHealthDevice
{
    [Required, StringLength(40)] public string DeviceId { get; set; } = "";
    [StringLength(100)] public string Name { get; set; } = "";
    [StringLength(60)] public string Listener { get; set; } = "";
    [StringLength(45)] public string DeviceAddress { get; set; } = "";
    [StringLength(40)] public string ConnectionStatus { get; set; } = "";
    public bool Connected { get; set; }
    public bool? Reachable { get; set; }
    public DateTimeOffset? LastReceivedAt { get; set; }
    public DateTimeOffset? LastSavedAt { get; set; }
    [StringLength(600)] public string Detail { get; set; } = "";
}

public sealed class GatewayHealthSync
{
    public bool Enabled { get; set; }
    public int Pending { get; set; }
    public int Blocked { get; set; }
    public int Sent { get; set; }
    public DateTimeOffset? OldestPendingAt { get; set; }
    public DateTimeOffset? LastSentAt { get; set; }
    [StringLength(600)] public string Detail { get; set; } = "";
}

public sealed class GatewayHealthProblem
{
    public DateTimeOffset Time { get; set; }
    [StringLength(10)] public string Level { get; set; } = "";
    [StringLength(40)] public string Device { get; set; } = "";
    [StringLength(60)] public string Code { get; set; } = "";
    [StringLength(300)] public string Message { get; set; } = "";
    [StringLength(600)] public string Detail { get; set; } = "";
}

/// <summary>The analyzer read a tube barcode and asks which tests to run on it (MAGLUMI host query).</summary>
public sealed class GatewayOrderQuery
{
    [Required, StringLength(40)] public string DeviceId { get; set; } = "";
    [Required, StringLength(100)] public string SampleId { get; set; } = "";
    public bool IsValid() => Validator.TryValidateObject(this, new ValidationContext(this), null, true);
}

/// <summary>The gateway's request for the tubes waiting on one analyzer, so it can answer while HPM is unreachable.</summary>
public sealed class GatewayWorklistQuery
{
    [Required, StringLength(40)] public string DeviceId { get; set; } = "";
    public bool IsValid() => Validator.TryValidateObject(this, new ValidationContext(this), null, true);
}

public static class GatewayOrderStatus
{
    /// <summary>Assays holds the analyzer test codes to run.</summary>
    public const string Orders = "Orders";
    /// <summary>A known HPM tube with nothing for this analyzer now (not received, done, cancelled …): Detail says why.</summary>
    public const string NoOrders = "NoOrders";
    /// <summary>Not an HPM tube barcode, or no such tube.</summary>
    public const string Unknown = "Unknown";
}

/// <summary>HPM's answer for one tube: the analyzer's own test codes (as in its result records), never guessed.</summary>
public sealed class GatewayOrderAnswer
{
    public string SampleId { get; set; } = "";
    public string Status { get; set; } = GatewayOrderStatus.Unknown;
    public List<string> Assays { get; set; } = [];
    public string Detail { get; set; } = "";
}

public sealed class GatewayWorklist
{
    public DateTimeOffset GeneratedAt { get; set; }
    public List<GatewayOrderAnswer> Items { get; set; } = [];
}
