namespace HPM.Web.Data.Entities;

/// <summary>
/// What a doctor earns on an imaging / procedure category (ECG, Echo, USG, MRI, endoscopy, X-ray…):
/// the referring doctor's commission (Role "Referral") or the performing doctor's fee (Role "Operating").
/// A percent of the line amount, or a fixed amount per test. DoctorID 0 is the rate for every doctor.
/// </summary>
public sealed class ProcedureDoctorFee
{
    public int ID { get; set; }
    public int DoctorID { get; set; }
    public int CategoryID { get; set; }
    public string Role { get; set; } = ProcedureFeeRoles.Operating;
    public decimal FeePercent { get; set; }
    public decimal FeeAmount { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.Now;
    public int? UpdatedBy { get; set; }
}

public static class ProcedureFeeRoles
{
    public const string Referral = "Referral";
    public const string Operating = "Operating";
}
