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

/// <summary>The latest status a lab PC's gateway reported about itself (network, analyzers, HPM Sync): one row per lab PC.</summary>
public sealed class LabGatewayHealth
{
    public Guid GatewayID { get; set; }
    /// <summary>When HPM received the report (UTC).</summary>
    public DateTime ReportedAt { get; set; }
    [Required, StringLength(20)] public string Version { get; set; } = "";
    [StringLength(100)] public string? MachineName { get; set; }
    [Required, StringLength(10)] public string Overall { get; set; } = "";
    /// <summary>The report as the gateway sent it (Hpm.LabIntegration.GatewayHealthReport).</summary>
    [Required] public string ReportJson { get; set; } = "";
    [StringLength(45)] public string? RemoteAddress { get; set; }
}

public sealed class LabGatewayMapping
{
    public int ID { get; set; }
    public Guid GatewayID { get; set; }
    [Required, StringLength(40)] public string DeviceID { get; set; } = "";
    [Required, StringLength(100)] public string TestCode { get; set; } = "";
    public int ParameterID { get; set; }
    public int ServiceID { get; set; }
    /// <summary>Unit the analyzer sends.</summary>
    [StringLength(50)] public string ExpectedUnit { get; set; } = "";
    /// <summary>Analyzer value × factor = report value (e.g. 1000 for 10^3/uL → /Cmm, 0.01 for % → l/l).</summary>
    public decimal ValueFactor { get; set; } = 1;
    /// <summary>Report number format: 0, 0.0, 0.00, 00 (two digits), #,##0 or #,##,##0. Empty = as sent.</summary>
    [StringLength(20)] public string? ValueFormat { get; set; }
    /// <summary>Report parameter unit after conversion. Empty = no conversion (report unit equals analyzer unit).</summary>
    [StringLength(50)] public string? ReportUnit { get; set; }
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
