using System.ComponentModel.DataAnnotations;

namespace HPM.Web.Data.Entities;

public sealed class DiagnosticOrder
{
    public long ID { get; set; }
    public long EncounterID { get; set; }
    [StringLength(11)] public string? PatientID { get; set; }
    [Required, StringLength(100)] public string PatientName { get; set; } = string.Empty;
    public int DoctorID { get; set; }
    [Required, StringLength(20)] public string Status { get; set; } = "Pending";
    [StringLength(500)] public string? ClinicalNotes { get; set; }
    public long? BilledMemoID { get; set; }
    public int OrderedBy { get; set; }
    public DateTime OrderedAt { get; set; } = DateTime.Now;
    public List<DiagnosticOrderItem> Items { get; set; } = [];
}

public sealed class DiagnosticOrderItem
{
    public long ID { get; set; }
    public long OrderID { get; set; }
    public int ServiceID { get; set; }
    public DiagnosticOrder? Order { get; set; }
}

public sealed class LabTestParameter
{
    public int ID { get; set; }
    public int ServiceID { get; set; }
    [Required, StringLength(100)] public string ParameterName { get; set; } = string.Empty;
    [StringLength(50)] public string? Unit { get; set; }
    [StringLength(200)] public string? ReferenceRange { get; set; }
    public int SortOrder { get; set; }
    /// <summary>Section title on the report (e.g. "Red Blood Cells"); never holds a result.</summary>
    public bool IsHeading { get; set; }
    /// <summary>Printed as "Nil" when no result arrives (e.g. ESR); not required for verification.</summary>
    public bool IsOptional { get; set; }
}

public sealed class LabSampleCollection
{
    public long ID { get; set; }
    public long MemoID { get; set; }
    public int ServiceID { get; set; }
    [StringLength(100)] public string? SpecimenType { get; set; } = "Blood";
    public DateTime? CollectedAt { get; set; }
    public int? CollectedBy { get; set; }
    public DateTime? ReceivedAt { get; set; }
    public int? ReceivedBy { get; set; }
    public DateTime? ProcessingStartedAt { get; set; }
    public int? ProcessingStartedBy { get; set; }
    public DateTime? CompletedAt { get; set; }
    public int? CompletedBy { get; set; }
    public DateTime? ScheduledAt { get; set; }
    [StringLength(100)] public string? Workstation { get; set; }
    [StringLength(30)] public string Status { get; set; } = "Pending";
    [StringLength(200)] public string? Remarks { get; set; }
    [StringLength(100)] public string? Technologist { get; set; }
    /// <summary>Check By signs by hand: the report prints no digital signature for the technologist.</summary>
    public bool HandSignCheck { get; set; }
    /// <summary>Finalize By signs by hand: the report prints no digital signature for the consultant.</summary>
    public bool HandSignFinal { get; set; }
    /// <summary>The user who put someone else's name in Check By (null when they put their own).</summary>
    public int? CheckByProxyUserId { get; set; }
    /// <summary>The user who put someone else's name in Finalize By (null when they put their own).</summary>
    public int? FinalizeByProxyUserId { get; set; }
}

public sealed class LabTestResult
{
    public long ID { get; set; }
    public int? ParameterID { get; set; }
    public long? SpecimenID { get; set; }
    public long? MemoItemID { get; set; }
    public int? Occurrence { get; set; }
    public long MemoID { get; set; }
    public int ServiceID { get; set; }
    [Required, StringLength(100)] public string ParameterName { get; set; } = string.Empty;
    [StringLength(4000)] public string ResultValue { get; set; } = string.Empty;
    [StringLength(50)] public string? Unit { get; set; }
    [StringLength(200)] public string? ReferenceRange { get; set; }
    [StringLength(30)] public string? Flag { get; set; } = "Normal";
    [StringLength(200)] public string? Interpretation { get; set; }
    public DateTime? ReportedAt { get; set; }
    public int? ReportedBy { get; set; }
    public bool IsVerified { get; set; }
    [Required, StringLength(20)] public string Status { get; set; } = "Active";
    public int? CancelledBy { get; set; }
    public DateTime? CancelledAt { get; set; }
    [StringLength(500)] public string? CancellationReason { get; set; }
    // The analyzer's original value and flag, kept unchanged; ResultValue/Flag hold what the report prints.
    [StringLength(4000)] public string? MachineValue { get; set; }
    [StringLength(30)] public string? MachineFlag { get; set; }
    public long? MachineSourceResultId { get; set; }
    public LabGatewayIncomingResult? MachineSourceResult { get; set; }
    public int? EditedBy { get; set; }
    public DateTime? EditedAt { get; set; }
    public bool IsEditedFromMachine => MachineValue != null && !string.Equals(ResultValue?.Trim(), MachineValue.Trim(), StringComparison.Ordinal);
}
