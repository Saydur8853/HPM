using System.ComponentModel.DataAnnotations;

namespace HPM.Web.Data.Entities;

/// <summary>
/// A discount campaign: its name, validity, discounts and use limit, set once. Its cards are made under it with only who
/// each card is for (name, phone, sex); every card keeps a copy of the campaign's terms, and a change to the campaign is
/// copied to all its cards.
/// </summary>
public sealed class DiscountCampaign
{
    public int ID { get; set; }
    [Required, StringLength(150)] public string Name { get; set; } = "";
    public DateTime ValidFrom { get; set; }
    public DateTime ValidTo { get; set; }
    /// <summary>One discount per group of service categories, in order (as on the cards).</summary>
    public List<DiscountCampaignRate> Rates { get; set; } = [];
    /// <summary>How many times each card may be used; null = unlimited.</summary>
    public int? UseLimit { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public int CreatedBy { get; set; }
}

/// <summary>One discount of a campaign; its cards get the same discount.</summary>
public sealed class DiscountCampaignRate
{
    public int ID { get; set; }
    public int CampaignID { get; set; }
    [Required, StringLength(60)] public string Label { get; set; } = "";
    /// <summary>Service category IDs as ",9,10,15,"; empty for all other services.</summary>
    [Required, StringLength(500)] public string CategoryIDs { get; set; } = "";
    [Required, StringLength(10)] public string DiscountType { get; set; } = DiscountCardTypes.Percent;
    public decimal DiscountValue { get; set; }
    public int SortOrder { get; set; }

    public IReadOnlyList<int> Categories => CategoryIDs.Split(',', StringSplitOptions.RemoveEmptyEntries)
        .Select(x => int.TryParse(x, out var id) ? id : 0).Where(x => x > 0).ToList();
}

/// <summary>
/// A printed discount card (DC70000001…). A campaign's cards share its validity, discounts and use limit. A card may be
/// made out to someone (holder name, phone, sex); when it is scanned it is linked to one or more patients (a family can
/// share a card). The discounts are shown to the person billing, who enters them.
/// </summary>
public sealed class DiscountCard
{
    public int ID { get; set; }
    [Required, StringLength(12)] public string CardNo { get; set; } = "";
    /// <summary>The campaign the card was made under (cards made before campaigns were kept on their own have one too).</summary>
    public int? CampaignID { get; set; }
    [Required, StringLength(150)] public string CampaignName { get; set; } = "";
    public DateTime ValidFrom { get; set; }
    public DateTime ValidTo { get; set; }
    /// <summary>One discount per group of service categories (Imaging 10%, Pathology 20% …), in order.</summary>
    public List<DiscountCardRate> Rates { get; set; } = [];
    /// <summary>How many times the card may be used; null = unlimited.</summary>
    public int? UseLimit { get; set; }
    /// <summary>A deactivated card cannot be linked or used until it is activated again.</summary>
    public bool IsActive { get; set; } = true;
    /// <summary>Who the card was made out to, typed when it was created (optional). Prefills registration when scanned.</summary>
    [StringLength(100)] public string? HolderName { get; set; }
    [StringLength(20)] public string? HolderPhone { get; set; }
    /// <summary>Male, Female or Other.</summary>
    [StringLength(10)] public string? HolderSex { get; set; }
    /// <summary>The first patient the card was linked to. Every linked patient is in <see cref="DiscountCardHolder"/>.</summary>
    [StringLength(11)] public string? PatientID { get; set; }
    public DateTime? LinkedAt { get; set; }
    public int? LinkedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public int CreatedBy { get; set; }
    /// <summary>The card this one was duplicated from.</summary>
    public int? CopiedFromID { get; set; }
}

/// <summary>
/// One discount on a card: for the services of the listed categories, or, with no categories, for every service the
/// card's other discounts do not cover.
/// </summary>
public sealed class DiscountCardRate
{
    public int ID { get; set; }
    public int CardID { get; set; }
    /// <summary>The name shown on the card: Imaging, Pathology, All services …</summary>
    [Required, StringLength(60)] public string Label { get; set; } = "";
    /// <summary>Service category IDs as ",9,10,15,"; empty for all other services.</summary>
    [Required, StringLength(500)] public string CategoryIDs { get; set; } = "";
    /// <summary>"Percent" or "Amount".</summary>
    [Required, StringLength(10)] public string DiscountType { get; set; } = DiscountCardTypes.Percent;
    public decimal DiscountValue { get; set; }
    public int SortOrder { get; set; }

    public IReadOnlyList<int> Categories => CategoryIDs.Split(',', StringSplitOptions.RemoveEmptyEntries)
        .Select(x => int.TryParse(x, out var id) ? id : 0).Where(x => x > 0).ToList();

    public static string JoinCategories(IEnumerable<int> ids)
    {
        var list = ids.Distinct().OrderBy(x => x).ToList();
        return list.Count == 0 ? "" : "," + string.Join(",", list) + ",";
    }
}

/// <summary>A patient the card is linked to; a family can share one card.</summary>
public sealed class DiscountCardHolder
{
    public long ID { get; set; }
    public int CardID { get; set; }
    [Required, StringLength(11)] public string PatientID { get; set; } = "";
    public DateTime LinkedAt { get; set; } = DateTime.Now;
    public int LinkedBy { get; set; }
}

/// <summary>One entry in a card's history: linked to a patient, unlinked from one, or used.</summary>
public sealed class DiscountCardUse
{
    public long ID { get; set; }
    public int CardID { get; set; }
    /// <summary>"Linked", "Unlinked" or "Used".</summary>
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
    public const string Unlinked = "Unlinked";
    public const string Used = "Used";
}
