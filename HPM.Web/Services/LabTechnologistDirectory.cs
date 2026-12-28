using System.Text.Json;
using HPM.Web.Data;
using HPM.Web.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace HPM.Web.Services;

/// <summary>
/// Manage Technologists: the Lab_Technologist table. Older installs kept only names in
/// App_Data/lab-technologists.json; those are copied into the table once, when it is still empty.
/// </summary>
public static class LabTechnologistDirectory
{
    public const string DefaultDesignation = "Medical Technologist (Lab)";
    public const int MaxSignatureBytes = 512 * 1024;

    public static string LegacyFilePath(string contentRoot) => Path.Combine(contentRoot, "App_Data", "lab-technologists.json");

    public static string? SignatureDataUrl(LabTechnologist? t) =>
        t?.Signature is { Length: > 0 } bytes ? $"data:image/png;base64,{Convert.ToBase64String(bytes)}" : null;

    public static string? Clip(string? value, int max)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        return text.Length > max ? text[..max] : text;
    }

    /// <summary>Names in the old file: a string array, or objects with a Name.</summary>
    public static List<string> ParseLegacyNames(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return [];
        var names = new List<string>();
        foreach (var element in doc.RootElement.EnumerateArray())
        {
            var name = element.ValueKind switch
            {
                JsonValueKind.String => element.GetString(),
                JsonValueKind.Object when element.TryGetProperty("Name", out var n) && n.ValueKind == JsonValueKind.String => n.GetString(),
                _ => null
            };
            if (Clip(name, 100) is { } clean && !names.Contains(clean, StringComparer.OrdinalIgnoreCase)) names.Add(clean);
        }
        return names;
    }

    /// <summary>Copies the old file's names into an empty table. Safe to call on every start.</summary>
    public static async Task ImportLegacyFileAsync(HpmDbContext db, string contentRoot, CancellationToken ct = default)
    {
        var path = LegacyFilePath(contentRoot);
        if (!File.Exists(path) || await db.LabTechnologists.AnyAsync(ct)) return;
        List<string> names;
        try { names = ParseLegacyNames(await File.ReadAllTextAsync(path, ct)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return; }
        if (names.Count == 0) return;
        db.LabTechnologists.AddRange(names.Select(x => new LabTechnologist { Name = x, Is_Active = true }));
        await db.SaveChangesAsync(ct);
    }
}
