namespace HPM.Web.Data.Entities;

/// <summary>
/// The printed copy of one test report on a diagnostic bill: when it reached the delivery counter from the lab
/// (scanned there) and when it was handed to the patient (Delivered pressed), and by whom.
/// </summary>
public sealed class ReportDelivery
{
    public long ID { get; set; }
    public long MemoID { get; set; }
    public int ServiceID { get; set; }
    public DateTime? AtCounterAt { get; set; }
    public int? AtCounterBy { get; set; }
    public DateTime? DeliveredAt { get; set; }
    public int? DeliveredBy { get; set; }
}
