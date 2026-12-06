namespace HPM.Web.Data.Entities;

/// <summary>
/// An administrator's change to one role's access to one page. Only differences from the
/// built-in default are stored: no row means the page's own default rule applies.
/// </summary>
public sealed class RolePageAccess
{
    public string RoleName { get; set; } = string.Empty;
    /// <summary>The page component's type name, e.g. "Patients" or "IpdBedOccupancy".</summary>
    public string PageKey { get; set; } = string.Empty;
    public bool IsAllowed { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public string? UpdatedBy { get; set; }
}
