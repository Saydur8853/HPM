using System.ComponentModel.DataAnnotations;

namespace HPM.Web.Data.Entities;

/// <summary>
/// A printed discount card (DC70000001…). A campaign's cards share its validity, discount and use limit; a card is
/// linked to one patient when it is scanned at registration. The discount is shown to the person billing, who enters it.
/// </summary>
public sealed class DiscountCard
{
    public int ID { get; set; }
    [Required, StringLength(12)] public string CardNo { get; set; } = "";
    [Required, StringLength(150)] public string CampaignName { get; set; } = "";
    public DateTime ValidFrom { get; set; }
    public DateTime ValidTo { get; set; }
    /// <summary>"Percent" or "Amount".</summary>
    [Required, StringLength(10)] public string DiscountType { get; set; } = DiscountCardTypes.Percent;
    public decimal DiscountValue { get; set; }
    /// <summary>How many times the card may be used; null = unlimited.</summary>
    public int? UseLimit { get; set; }
    /// <summary>The holder: the patient the card was linked to.</summary>
    [StringLength(11)] public string? PatientID { get; set; }
    public DateTime? LinkedAt { get; set; }
    public int? LinkedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public int CreatedBy { get; set; }
    /// <summary>The card this one was duplicated from.</summary>
    public int? CopiedFromID { get; set; }
}

/// <summary>One entry in a card's history: linked to a patient, or used.</summary>
public sealed class DiscountCardUse
{
    public long ID { get; set; }
    public int CardID { get; set; }
    /// <summary>"Linked" or "Used".</summary>
    [Required, StringLength(20)] public string Action { get; set; } = DiscountCardActions.Used;
    [StringLength(11)] public string? PatientID { get; set; }
    public int UserID { get; set; }
    public DateTime At { get; set; } = DateTime.Now;
}

public static class DiscountCardTypes
{
    public const string Percent = "Percent";
    public const string Amount = "Amount";
}

public static class DiscountCardActions
{
    public const string Linked = "Linked";
    public const string Used = "Used";
}
