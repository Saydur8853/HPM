namespace HPM.Web.Data.Entities;

/// <summary>
/// The printed copy of one test report on a diagnostic bill: when the lab sent it (scanned in the lab by a lab technician,
/// biochemist or doctor), when it reached the delivery counter (scanned there) and when it was handed to the patient,
/// and by whom.
/// </summary>
public sealed class ReportDelivery
{
    public long ID { get; set; }
    public long MemoID { get; set; }
    public int ServiceID { get; set; }
    public DateTime? SentAt { get; set; }
    public int? SentBy { get; set; }
    public DateTime? AtCounterAt { get; set; }
    public int? AtCounterBy { get; set; }
    public DateTime? DeliveredAt { get; set; }
    public int? DeliveredBy { get; set; }
}
