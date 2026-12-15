using System.ComponentModel.DataAnnotations;

namespace HPM.Web.Data.Entities;

/// <summary>
/// A cash counter's collection summary sent to Accounts (e.g. Diagnostic billing). The figures are a snapshot
/// of the receipts the counter cut between PeriodFrom and PeriodTo; Accounts receives it (counted cash) or
/// returns it to the counter. A returned summary frees its period, so it can be sent again.
/// </summary>
public sealed class CashCounterHandover
{
    public long ID { get; set; }
    [Required, StringLength(30)] public string Module { get; set; } = CashCounterHandoverStatus.ModuleDiagnostic;
    public DateTime BusinessDate { get; set; }
    public int CashierID { get; set; }
    [StringLength(100)] public string? CashierName { get; set; }
    public DateTime PeriodFrom { get; set; }
    public DateTime PeriodTo { get; set; }

    public int ReceiptCount { get; set; }
    public decimal GrossTotal { get; set; }
    public decimal Discount { get; set; }
    public decimal BillCollected { get; set; }
    public decimal DueCollected { get; set; }
    public decimal Refunded { get; set; }
    public decimal NetCollected { get; set; }
    public decimal CashAmount { get; set; }
    public decimal NonCashAmount { get; set; }
    public decimal DueOutstanding { get; set; }
    /// <summary>Non-cash money by method, "bKash=6000;Card=2500".</summary>
    [StringLength(400)] public string? MethodBreakdown { get; set; }

    [Required, StringLength(20)] public string Status { get; set; } = CashCounterHandoverStatus.Sent;
    public DateTime SentAt { get; set; }
    [StringLength(500)] public string? SendNote { get; set; }

    public int? ReceivedBy { get; set; }
    [StringLength(100)] public string? ReceivedByName { get; set; }
    public DateTime? ReceivedAt { get; set; }
    public decimal? ReceivedAmount { get; set; }
    [StringLength(500)] public string? ReceiveNote { get; set; }

    public int? ReturnedBy { get; set; }
    [StringLength(100)] public string? ReturnedByName { get; set; }
    public DateTime? ReturnedAt { get; set; }
    [StringLength(500)] public string? ReturnReason { get; set; }

    /// <summary>Counted cash minus the cash that was sent (negative = short).</summary>
    public decimal? Variance => ReceivedAmount is decimal r ? r - CashAmount : null;
}

public static class CashCounterHandoverStatus
{
    public const string ModuleDiagnostic = "Diagnostic";
    public const string Sent = "Sent";
    public const string Received = "Received";
    public const string Returned = "Returned";
}
