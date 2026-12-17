namespace HPM.Web.Services;

/// <summary>Reasons offered when a patient profile is deleted. The user picks one and may add their own words.</summary>
public static class PatientDeleteReasons
{
    public const string Other = "Other";

    public static readonly string[] Presets =
    [
        "Wrong entry",
        "Duplicate registration",
        "Patient / customer request",
        "Management request",
        "Test or training entry",
        "Patient details could not be verified",
        Other
    ];

    /// <summary>The text stored with the deleted patient, or null when the choice is incomplete.</summary>
    public static string? Compose(string? preset, string? note)
    {
        var choice = preset?.Trim() ?? "";
        var detail = note?.Trim() ?? "";
        if (!Presets.Contains(choice)) return null;
        if (choice == Other) return detail.Length == 0 ? null : Clip(detail);
        return Clip(detail.Length == 0 ? choice : $"{choice}: {detail}");
    }

    private static string Clip(string text) => text.Length <= 300 ? text : text[..300];
}
