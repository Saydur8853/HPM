using System.ComponentModel.DataAnnotations;

namespace HPM.Web.Data.Entities;

public sealed class LabGatewayClient
{
    public Guid ID { get; set; }
    [Required, StringLength(100)] public string Name { get; set; } = "";
    [Required, StringLength(64)] public string TokenHash { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? LastSeenAt { get; set; }
}

public sealed class LabGatewayMapping
{
    public int ID { get; set; }
    public Guid GatewayID { get; set; }
    [Required, StringLength(40)] public string DeviceID { get; set; } = "";
    [Required, StringLength(100)] public string TestCode { get; set; } = "";
    public int ParameterID { get; set; }
    public int ServiceID { get; set; }
    [StringLength(50)] public string ExpectedUnit { get; set; } = "";
}

public sealed class LabGatewayIncomingResult
{
    public long ID { get; set; }
    public Guid GatewayID { get; set; }
    public Guid EventID { get; set; }
    [Required, StringLength(64)] public string PayloadHash { get; set; } = "";
    [Required, StringLength(40)] public string DeviceID { get; set; } = "";
    [Required, StringLength(100)] public string SampleID { get; set; } = "";
    [Required, StringLength(100)] public string TestCode { get; set; } = "";
    [Required, StringLength(4000)] public string Value { get; set; } = "";
    [StringLength(50)] public string Unit { get; set; } = "";
    [StringLength(200)] public string ReferenceRange { get; set; } = "";
    [StringLength(30)] public string Flag { get; set; } = "";
    [StringLength(100)] public string CompletedAtRaw { get; set; } = "";
    [StringLength(30)] public string SourceStatus { get; set; } = "";
    [Required, StringLength(30)] public string Status { get; set; } = "Received";
    [StringLength(300)] public string Detail { get; set; } = "Awaiting review and import.";
    public DateTime ReceivedAt { get; set; } = DateTime.UtcNow;
    public DateTime? ReviewedAt { get; set; }
    public int? ReviewedBy { get; set; }
    public long? MemoID { get; set; }
    public int? ServiceID { get; set; }
    public long? SpecimenID { get; set; }
}
