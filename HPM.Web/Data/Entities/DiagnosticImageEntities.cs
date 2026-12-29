using System.ComponentModel.DataAnnotations;

namespace HPM.Web.Data.Entities;

/// <summary>
/// One picture of an imaging test (ultrasound, X-ray, ECG ...): uploaded by hand on the imaging report page,
/// or sent by the lab PC gateway from a DICOM machine. The bytes sit in <see cref="DiagnosticImageData"/>
/// so lists never load them. An image the gateway could not match to a bill has no MemoID/TestID yet:
/// it waits on the imaging page until someone attaches it.
/// </summary>
public sealed class DiagnosticImage
{
    public long ID { get; set; }
    public long? MemoID { get; set; }
    public int? TestID { get; set; }
    /// <summary>Upload or DICOM.</summary>
    [Required, StringLength(10)] public string Source { get; set; } = DiagnosticImageSources.Upload;
    [Required, StringLength(200)] public string FileName { get; set; } = "";
    [Required, StringLength(40)] public string ContentType { get; set; } = "image/jpeg";
    public int ByteSize { get; set; }
    public int? Width { get; set; }
    public int? Height { get; set; }
    [StringLength(200)] public string? Caption { get; set; }
    /// <summary>Printed under the written report when true.</summary>
    public bool ShowOnReport { get; set; } = true;
    public int SortOrder { get; set; }
    // What the DICOM machine said, kept so an unmatched image can be recognised and attached by hand.
    public Guid? GatewayID { get; set; }
    public Guid? EventID { get; set; }
    [StringLength(64)] public string? SopInstanceUid { get; set; }
    [StringLength(64)] public string? StudyInstanceUid { get; set; }
    [StringLength(16)] public string? Modality { get; set; }
    [StringLength(64)] public string? DeviceName { get; set; }
    [StringLength(64)] public string? DevicePatientId { get; set; }
    [StringLength(64)] public string? DeviceAccession { get; set; }
    [StringLength(100)] public string? DevicePatientName { get; set; }
    [StringLength(100)] public string? StudyDescription { get; set; }
    public DateTime? AcquiredAt { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    [StringLength(100)] public string CreatedBy { get; set; } = "";
    public bool IsDeleted { get; set; }
    public DateTime? DeletedAt { get; set; }
    [StringLength(100)] public string? DeletedBy { get; set; }
}

public sealed class DiagnosticImageData
{
    public long ImageID { get; set; }
    public byte[] Bytes { get; set; } = [];
}

public static class DiagnosticImageSources
{
    public const string Upload = "Upload";
    public const string Dicom = "DICOM";
}
