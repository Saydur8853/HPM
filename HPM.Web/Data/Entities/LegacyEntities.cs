using System.ComponentModel.DataAnnotations;

namespace HPM.Web.Data.Entities;

public sealed class Registration
{
    public long ID { get; set; }
    [Required, StringLength(11)] public string PatientID { get; set; } = string.Empty;
    [Required, StringLength(100)] public string Name { get; set; } = string.Empty;
    public DateTime? DateOfBirth { get; set; }
    [Required, StringLength(10)] public string Sex { get; set; } = string.Empty;
    [StringLength(10)] public string? BloodGroup { get; set; }
    [StringLength(20)] public string? Weight { get; set; }
    public string? PhotoData { get; set; }
    [StringLength(100)] public string? FatherName { get; set; }
    [StringLength(100)] public string? MotherName { get; set; }
    [StringLength(50)] public string? CareOf { get; set; }
    [StringLength(200)] public string? PermanentVillage { get; set; }
    [StringLength(100)] public string? PermanentPO { get; set; }
    [StringLength(100)] public string? PermanentPS { get; set; }
    [StringLength(50)] public string? PermanentDistrict { get; set; }
    [StringLength(200)] public string? PresentVillage { get; set; }
    [StringLength(100)] public string? PresentPO { get; set; }
    [StringLength(100)] public string? PresentPS { get; set; }
    [StringLength(50)] public string? PresentDistrict { get; set; }
    [StringLength(50)] public string? Contact { get; set; }
    [StringLength(50)] public string? Email { get; set; }
    [StringLength(50)] public string? Occupation { get; set; }
    public int EnteredBy { get; set; } = 1;
    public DateTime TransDate { get; set; } = DateTime.Now;
    // A deleted patient keeps its row and Patient ID so the gap in the running serial stays explained.
    // A global query filter hides these rows; the deleted-ID list reads them with IgnoreQueryFilters.
    public bool IsDeleted { get; set; }
    public DateTime? DeletedAt { get; set; }
    [StringLength(100)] public string? DeletedBy { get; set; }
    [StringLength(300)] public string? DeleteReason { get; set; }
}

/// <summary>A running number that only moves forward, so a number once issued is never handed out again.</summary>
public sealed class NumberCounter
{
    [Required, StringLength(50)] public string Name { get; set; } = string.Empty;
    public long LastValue { get; set; }
}

public sealed class DoctorAppointment
{
    public int ID { get; set; }
    [Range(1, int.MaxValue)] public int DoctorID { get; set; }
    public int ApptSLNO { get; set; }
    public DateTime ApptDate { get; set; } = DateTime.Today;
    [Required, StringLength(100)] public string Name { get; set; } = string.Empty;
    [StringLength(50)] public string? Age { get; set; }
    [StringLength(50)] public string? Sex { get; set; }
    [StringLength(20)] public string? Weight { get; set; }
    [StringLength(20)] public string? ContactNo { get; set; }
    [StringLength(500)] public string? Address { get; set; }
    [StringLength(11)] public string? PatientID { get; set; }
    [Required, StringLength(30)] public string Status { get; set; } = "Booked";
    public int EnteredBy { get; set; } = 1;
    public DateTime TransDate { get; set; } = DateTime.Now;
    /// <summary>What the patient is coming for: New, FollowUp or Report (see VisitPurposes). Null on older bookings (new).</summary>
    [StringLength(20)] public string? VisitPurpose { get; set; }
}

public sealed class OPDTicket
{
    public long ID { get; set; }
    public DateTime TransDate { get; set; } = DateTime.Now;
    [StringLength(50)] public string? RegNo { get; set; }
    [StringLength(50)] public string? TicketRate { get; set; }
    [Required, StringLength(50)] public string Name { get; set; } = string.Empty;
    [StringLength(50)] public string? Age { get; set; }
    [StringLength(50)] public string? Sex { get; set; }
    public int OPD { get; set; }
    public decimal Vat { get; set; }
    [Range(1, int.MaxValue)] public int DoctorID { get; set; }
    [Range(1, int.MaxValue)] public int DeptID { get; set; }
    [StringLength(50)] public string? Room { get; set; }
    [StringLength(200)] public string? Comments { get; set; }
    [Range(0, double.MaxValue)] public decimal Total { get; set; }
    public bool Posted { get; set; } = true;
    public int EnteredBy { get; set; } = 1;
    /// <summary>How the fee was paid: Cash, bKash, Nagad or Card. Null on older tickets, which were all cash.</summary>
    [StringLength(40)] public string? PaymentMethod { get; set; }
    /// <summary>Transaction ID of a bKash / Nagad / card payment, when given.</summary>
    [StringLength(100)] public string? PaymentRef { get; set; }
}

public sealed class CashMemoDInvestigation
{
    public long ID { get; set; }
    [Required, StringLength(100)] public string PatientName { get; set; } = string.Empty;
    [StringLength(1)] public string PatientType { get; set; } = "1";
    [StringLength(10)] public string? Bed { get; set; }
    [StringLength(50)] public string? Age { get; set; }
    [StringLength(10)] public string? Sex { get; set; }
    [StringLength(200)] public string? Contact { get; set; }
    [Range(0, 9999999999999999d)] public decimal Total { get; set; }
    [Range(0, 9999999999999999d)] public decimal Discount { get; set; }
    [StringLength(50)] public string? DiscountBy { get; set; }
    /// <summary>Bill-level discount % as entered (the Taka result is in Discount). Null when none or for old bills.</summary>
    [Range(0, 100)] public decimal? BillDiscountPercent { get; set; }
    [Range(0, 9999999999999999d)] public decimal Paid { get; set; }
    [StringLength(50)] public string? RegNo { get; set; }
    public DateTime TransDate { get; set; } = DateTime.Now;
    [StringLength(11)] public string? PatientID { get; set; }
    public int? DoctorID { get; set; }
    /// <summary>
    /// Referring doctor typed by hand when they are not in the doctors list (e.g. from another hospital).
    /// Used only when DoctorID is empty; such a referral earns no commission.
    /// </summary>
    [StringLength(100)] public string? ReferredByName { get; set; }
    public int? ModuleID { get; set; }
    public int EnteredBy { get; set; } = 1;
    public long? EncounterID { get; set; }
    [StringLength(200)] public string? Remarks { get; set; }
    [StringLength(40)] public string? PaymentMethod { get; set; }
    [StringLength(100)] public string? PaymentRef { get; set; }
    /// <summary>
    /// Bill paid with more than one method at the counter (e.g. Card + Cash): the parts as JSON, see
    /// <see cref="HPM.Web.Data.DiagnosticPaymentSplit"/>. Null: all of it by PaymentMethod.
    /// </summary>
    [StringLength(400)] public string? PaymentSplit { get; set; }
    public List<CashMemoSubDInvestigation> Items { get; set; } = [];
}

public sealed class CashMemoSubDInvestigation
{
    public long ID { get; set; }
    public long MemoID { get; set; }
    public int SLNo { get; set; }
    public int TestID { get; set; }
    [Range(0, 9999999999999999d)] public decimal Rate { get; set; }
    [Range(1, int.MaxValue)] public int Quantity { get; set; } = 1;
    /// <summary>Discount % given on this test itself when it was added to the bill (null = none).</summary>
    [Range(0, 100)] public decimal? DiscountPercent { get; set; }
    /// <summary>All discount carried by this line: its own % plus its share of the bill-level discount.</summary>
    [Range(0, 9999999999999999d)] public decimal DiscountAmount { get; set; }
    public int? PackageId { get; set; }
    public string? PackageName { get; set; }
    /// <summary>Doctor who performs this imaging / procedure line (ECG, Echo, USG, MRI, endoscopy…); earns the operating fee.</summary>
    public int? OperatingDoctorID { get; set; }
    public CashMemoDInvestigation? Memo { get; set; }
}

public sealed class CashMemoOT
{
    public long ID { get; set; }
    [Required, StringLength(100)] public string PatientName { get; set; } = string.Empty;
    [StringLength(1)] public string PatientType { get; set; } = "1";
    [StringLength(10)] public string? Bed { get; set; }
    [StringLength(50)] public string? Age { get; set; }
    [StringLength(10)] public string? Sex { get; set; }
    [StringLength(200)] public string? Contact { get; set; }
    [StringLength(11)] public string? PatientID { get; set; }
    [StringLength(50)] public string? RegNo { get; set; }
    public int? DoctorID { get; set; }
    public int? OT { get; set; }
    [Range(0, 9999999999999999d)] public decimal Total { get; set; }
    [Range(0, 9999999999999999d)] public decimal Discount { get; set; }
    [StringLength(50)] public string? DiscountBy { get; set; }
    public int EnteredBy { get; set; } = 1;
    public DateTime TransDate { get; set; } = DateTime.Now;
    public List<CashMemoSubOT> Items { get; set; } = [];
}

public sealed class CashMemoSubOT
{
    public long ID { get; set; }
    public long MemoID { get; set; }
    public int SLNO { get; set; }
    public int ServiceID { get; set; }
    [Range(0, 9999999999999999d)] public decimal Rate { get; set; }
    [Range(1, int.MaxValue)] public int Quantity { get; set; } = 1;
    public int? DoctorID { get; set; }
    public CashMemoOT? Memo { get; set; }
}

public sealed class DoctorsProfile
{
    public int ID { get; set; }
    public string? Name { get; set; }
    public string? Title { get; set; }
    public string? Degree { get; set; }
    public string? Attachment { get; set; } = "Temporary";
    public int? POSerial { get; set; }
    public int? AreaCode { get; set; }
    public decimal? Balance { get; set; }
    public decimal? OpeningBalance { get; set; }
    public string? Contact { get; set; }
    public string? Email { get; set; }
    public string? Room { get; set; }
    public int? Department { get; set; }
    public int? EnteredBy { get; set; }
    public DateTime? TransDate { get; set; }
    public string? Address { get; set; }
    public int? ReferralCategoryID { get; set; }
    public bool IsActive { get; set; } = true;
    public int? Priority { get; set; }
    [StringLength(100)] public string? ConsultationTime { get; set; }
    [StringLength(100)] public string? OffDay { get; set; } = "Friday";
    [Range(0, 1000000)] public decimal? ConsultationFee { get; set; }
    [Range(0, 1000000)] public decimal? OpdConsultationFee { get; set; }
    public string? PhotoData { get; set; }
}

public sealed class Department
{
    public int ID { get; set; }
    public string Name { get; set; } = string.Empty;
    public int? DepartmentCategoryID { get; set; }
    public bool IsActive { get; set; } = true;
}

public sealed class TicketType
{
    public int ID { get; set; }
    public string Name { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public bool IsActive { get; set; } = true;
}

public sealed class ServiceCategory
{
    public int ID { get; set; }
    public string Name { get; set; } = string.Empty;
    public int? SubID { get; set; }
    public int? ModuleID { get; set; }
    public decimal? ServiceCharge { get; set; }
    public bool? IsPercentage { get; set; }
    public int? GroupSubID { get; set; }
    public int? InvestigationSLNO { get; set; }
    public string? DiagnosticType { get; set; }
    /// <summary>Accounts: department whose income these services are.</summary>
    public int? CostCenterID { get; set; }
}

public sealed class Service
{
    public int ID { get; set; }
    public string? Sku { get; set; }
    public string? Name { get; set; }
    public decimal? SaleRate { get; set; }
    public decimal? BuyRate { get; set; }
    public int? ReOrderLevel { get; set; }
    public bool? IsVATApp { get; set; }
    public int? CategoryID { get; set; }
    public int? TypeID { get; set; }
    public int? GenericID { get; set; }
    public int? SupplierID { get; set; }
    public int? InvestigationModuleID { get; set; }
    public string? DiagnosticType { get; set; }
    /// <summary>Old turnaround in hours; used only while DeliveryDays and DeliveryTime are both empty.</summary>
    public int? DeliveryHours { get; set; }
    /// <summary>Report ready this many days after the bill (0 = the same day).</summary>
    public int? DeliveryDays { get; set; }
    /// <summary>Time of day the report is ready on that day (e.g. 17:00). Empty: the bill's own time.</summary>
    public TimeSpan? DeliveryTime { get; set; }
    public string? DiscountType { get; set; }
    public decimal? DiscountValue { get; set; }
    public DateTime? DiscountStart { get; set; }
    public DateTime? DiscountEnd { get; set; }
    /// <summary>A pathology test whose sample is blood: adding it to an OPD bill adds the auto needle.</summary>
    public bool NeedsBlood { get; set; }
    /// <summary>The one service (a Material) that OPD diagnostic bills add once when a blood test is on the bill.</summary>
    public bool IsAutoNeedle { get; set; }
    /// <summary>A material (a tube, a urine pot) that a new OPD diagnostic bill adds once when this test is on it.</summary>
    public int? AutoMaterialID { get; set; }
    /// <summary>This test takes its auto material for itself (Urine for C/S: a sterile pot), not shared with other tests on the bill.</summary>
    public bool OwnAutoMaterial { get; set; }
    /// <summary>Tests with the same auto material share a tube only when their tube group matches too (Hormone tests
    /// take a Tube Red of their own, apart from the biochemistry Tube Red). Empty: the material's common tube.</summary>
    [StringLength(40)] public string? TubeGroup { get; set; }
    /// <summary>For a tube or pot (a Material): the specimen taken into it, e.g. Whole Blood for Tube Purple (EDTA).</summary>
    [StringLength(100)] public string? SpecimenType { get; set; }
    /// <summary>Short name on tube labels (CBC, S.Creat …). Empty: a short form is made from the name.</summary>
    [StringLength(40)] public string? LabelName { get; set; }
    /// <summary>How a combined test's price is made up (CBC 400 + ESR 200), printed under it on the bill; see TestPriceBreakdown.</summary>
    [StringLength(400)] public string? PriceBreakdown { get; set; }
}

/// <summary>Doctor categories (Permanent, Visiting, ...) managed on the Doctors Directory; a doctor keeps the name in Attachment.</summary>
public sealed class DoctorCategory
{
    public int ID { get; set; }
    public string Name { get; set; } = string.Empty;
    public int SortOrder { get; set; }
    public bool IsActive { get; set; } = true;
}
