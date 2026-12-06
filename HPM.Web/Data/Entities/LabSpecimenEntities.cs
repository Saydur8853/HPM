using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Globalization;

namespace HPM.Web.Data.Entities;

public sealed class LabSpecimen
{
    public long ID { get; set; }
    [NotMapped] public string Barcode => LabTubeCode.Encode(ID);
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
}

public static class LabTubeCode
{
    private const long Offset = 100000000000;
    public static string Encode(long id) => id is > 0 and < 900000000000
        ? (Offset + id).ToString(CultureInfo.InvariantCulture) : "";
    public static bool TryParse(string? code, out long id)
    {
        id = 0;
        if (code?.Length != 12 || code.Any(c => c < '0' || c > '9')
            || !long.TryParse(code, NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value <= Offset) return false;
        id = value - Offset;
        return true;
    }
}
