using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Globalization;

namespace HPM.Web.Data.Entities;

public sealed class LabSpecimen
{
    public long ID { get; set; }
    /// <summary>Printed tube number: one running number, 1000000001, 1000000002 … (never reused). Older tubes keep
    /// yyMMdd + daily serial (2612080001) or, before that, 100000000000 + ID.</summary>
    [Required, StringLength(12)] public string Barcode { get; set; } = "";
    public long MemoID { get; set; }
    [Required, StringLength(11)] public string PatientID { get; set; } = "";
    [Required, StringLength(100)] public string SpecimenType { get; set; } = "";
    [Required, StringLength(30)] public string Status { get; set; } = "Pending";
    public long? ParentID { get; set; }
    public long? ReplacesID { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime? CollectedAt { get; set; }
    public int? CollectedBy { get; set; }
    public DateTime? ReceivedAt { get; set; }
    public int? ReceivedBy { get; set; }
    public List<LabSpecimenTest> Tests { get; set; } = [];
}

public sealed class LabSpecimenTest
{
    public long ID { get; set; }
    public long SpecimenID { get; set; }
    public LabSpecimen? Specimen { get; set; }
    public long MemoItemID { get; set; }
    public int ServiceID { get; set; }
    public int Occurrence { get; set; } = 1;
    /// <summary>For a test taken in several samples (OGTT: fasting, 1 h, 2 h): which sample this tube holds, from 1.</summary>
    public int SampleNo { get; set; } = 1;
}

/// <summary>
/// One sample of a test that is taken in several samples, each in its own tube: OGTT is Fasting, 1 h and 2 h in
/// Tube Gray; HOMA-IR is Insulin in Tube Red and Glucose in Tube Gray from the same draw. A test without samples
/// shares a tube by its auto material, as before.
/// </summary>
public sealed class LabTestSample
{
    public int ID { get; set; }
    public int ServiceID { get; set; }
    public int SortOrder { get; set; }
    [Required, StringLength(60)] public string Label { get; set; } = "";
    /// <summary>The tube or pot (a Material service).</summary>
    public int? MaterialID { get; set; }
    /// <summary>Blood is drawn again for this sample (a new needle). False: same draw as the sample before it.</summary>
    public bool NewDraw { get; set; } = true;
}

/// <summary>A specimen the lab takes from a patient (Whole Blood, Serum, Urine …), offered as a quick choice.</summary>
public sealed class LabSpecimenType
{
    public int ID { get; set; }
    [Required, StringLength(100)] public string Name { get; set; } = "";
    public int SortOrder { get; set; }
}

public sealed class LabSpecimenEvent
{
    public long ID { get; set; }
    public long SpecimenID { get; set; }
    [Required, StringLength(30)] public string Action { get; set; } = "";
    [StringLength(300)] public string Reason { get; set; } = "";
    public int UserID { get; set; }
    public DateTime At { get; set; } = DateTime.Now;
}

public sealed class LabReportSetting
{
    public int ServiceID { get; set; }
    [Required, StringLength(50)] public string Department { get; set; } = "";
    /// <summary>Report layout review: null (not tracked), "Draft" (needs pathologist review) or "Reviewed".</summary>
    [StringLength(20)] public string? LayoutStatus { get; set; }
    /// <summary>Why the layout needs a look (e.g. kit-dependent cut-off).</summary>
    [StringLength(300)] public string? LayoutNote { get; set; }
    public int? LayoutReviewedBy { get; set; }
    public DateTime? LayoutReviewedAt { get; set; }
}

public static class LabTubeCode
{
    public const int MaxDailySerial = 9999;
    private const long LegacyOffset = 100000000000;

    /// <summary>Number used before dated tube numbers: 100000000000 + tube ID (12 digits). Old tubes keep it.</summary>
    public static string Legacy(long id) => id is > 0 and < 900000000000
        ? (LegacyOffset + id).ToString(CultureInfo.InvariantCulture) : "";

    public const long RunningBase = 1_000_000_000;
    public const long MaxRunningSerial = 8_999_999_999;

    /// <summary>
    /// Running tube number, 10 digits: 1000000001 is the first tube, 1000000002 the next, across days. The counter
    /// only moves forward, so a deleted tube's number is never given again and a gap always means a deleted tube.
    /// </summary>
    public static string Running(long serial) => serial is >= 1 and <= MaxRunningSerial
        ? (RunningBase + serial).ToString(CultureInfo.InvariantCulture)
        : throw new InvalidOperationException("Tube numbers are used up.");

    /// <summary>"yyMMdd" part of a dated tube number (tubes made before running numbers).</summary>
    public static string DayPrefix(DateTime day) => day.ToString("yyMMdd", CultureInfo.InvariantCulture);

    /// <summary>yyMMdd + 4-digit serial of the day: 2612080001 = first tube of 08 Dec 2026.</summary>
    public static string Dated(DateTime day, int serial) => serial is >= 1 and <= MaxDailySerial
        ? DayPrefix(day) + serial.ToString("0000", CultureInfo.InvariantCulture)
        : throw new InvalidOperationException($"Tube number capacity for {day:dd MMM yyyy} has been reached ({MaxDailySerial}).");

    /// <summary>
    /// True when the text has the shape of a tube barcode (10-digit dated or 12-digit legacy). Whether the tube
    /// exists is decided by looking up <see cref="LabSpecimen.Barcode"/>.
    /// </summary>
    public static bool IsTubeCode(string? code) => Hpm.LabIntegration.LabSampleCode.IsTubeBarcode(code);
}
