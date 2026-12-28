using System.ComponentModel.DataAnnotations;

namespace HPM.Web.Data.Entities;

public static class EncounterStatuses
{
    public const string Waiting = "Waiting";
    public const string InConsultation = "InConsultation";
    public const string Completed = "Completed";
    public const string Cancelled = "Cancelled";
    public const string NoShow = "NoShow";

    public static readonly string[] All = [Waiting, InConsultation, Completed, Cancelled, NoShow];
}

/// <summary>
/// Why the patient came to the doctor: a new problem, a follow-up of an earlier visit, or to show reports.
/// Set on the appointment by reception, or taken from the OPD ticket's type; the doctor's list groups by it.
/// </summary>
public static class VisitPurposes
{
    public const string New = "New";
    public const string FollowUp = "FollowUp";
    public const string Report = "Report";

    public static readonly string[] All = [New, FollowUp, Report];

    /// <summary>Any stored value, or none, as one of the three (old rows have none and count as new).</summary>
    public static string Normalize(string? value) =>
        string.Equals(value, FollowUp, StringComparison.OrdinalIgnoreCase) ? FollowUp
        : string.Equals(value, Report, StringComparison.OrdinalIgnoreCase) ? Report
        : New;

    public static string Label(string? value) => Normalize(value) switch
    {
        FollowUp => "Follow-up",
        Report => "Report",
        _ => "New"
    };

    /// <summary>Reads an OPD ticket type's name: "Follow-up", "Old patient" or "Revisit" is a follow-up, "Report" a report visit, any other new.</summary>
    public static string FromTicketTypeName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return New;
        var n = name.Trim();
        if (n.Contains("report", StringComparison.OrdinalIgnoreCase) || n.Contains("রিপোর্ট", StringComparison.Ordinal)) return Report;
        if (n.Contains("follow", StringComparison.OrdinalIgnoreCase) || n.Contains("old", StringComparison.OrdinalIgnoreCase)
            || n.Contains("revisit", StringComparison.OrdinalIgnoreCase) || n.Contains("ফলো", StringComparison.Ordinal)
            || n.Contains("পুরাতন", StringComparison.Ordinal) || n.Contains("পুরনো", StringComparison.Ordinal)) return FollowUp;
        return New;
    }
}

public sealed class PatientEncounter
{
    public long ID { get; set; }
    [StringLength(11)] public string? PatientID { get; set; }
    [Required, StringLength(100)] public string PatientName { get; set; } = string.Empty;
    [StringLength(20)] public string? Age { get; set; }
    [StringLength(10)] public string? Sex { get; set; }
    public int DoctorID { get; set; }
    public int? DepartmentID { get; set; }
    public int? AppointmentID { get; set; }
    public long? TicketID { get; set; }
    [Required, StringLength(20)] public string VisitType { get; set; } = "OPD";
    /// <summary>New, FollowUp or Report (see <see cref="VisitPurposes"/>); null on older visits, which count as new.</summary>
    [StringLength(20)] public string? VisitPurpose { get; set; }
    [Required, StringLength(30)] public string Status { get; set; } = EncounterStatuses.Waiting;
    public int QueueNo { get; set; }
    public DateTime VisitDate { get; set; } = DateTime.Today;
    public DateTime CheckedInAt { get; set; } = DateTime.Now;
    public DateTime? StartedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    [StringLength(20)] public string? BloodPressure { get; set; }
    [StringLength(20)] public string? Pulse { get; set; }
    [StringLength(20)] public string? Temperature { get; set; }
    [StringLength(20)] public string? OxygenSaturation { get; set; }
    public decimal? HeightCm { get; set; }
    public decimal? WeightKg { get; set; }
    [StringLength(500)] public string? Allergies { get; set; }
    [StringLength(1000)] public string? ChiefComplaint { get; set; }
    [StringLength(2000)] public string? ClinicalNotes { get; set; }
    [StringLength(1000)] public string? Diagnosis { get; set; }
    [StringLength(1000)] public string? Advice { get; set; }
    [Required, StringLength(20)] public string Priority { get; set; } = "Normal";
    public bool FollowUpRequired { get; set; }
    public DateTime? FollowUpDate { get; set; }
    [StringLength(500)] public string? FollowUpReason { get; set; }
    public DateTime? FollowUpCompletedAt { get; set; }
    public DateTime? DraftSavedAt { get; set; }
    public int CreatedBy { get; set; }
    public int? StartedBy { get; set; }
    public int? CompletedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime UpdatedAt { get; set; } = DateTime.Now;
}
