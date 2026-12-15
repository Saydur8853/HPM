using System.Text.Json;

namespace HPM.Web.Services;

/// <summary>One technologist in Manage Technologists: the name saved with results, and what the report prints under it.</summary>
public sealed class LabTechnologist
{
    public string Name { get; set; } = "";
    public string? Designation { get; set; }
    public string? Department { get; set; }
    public string? Others { get; set; }
    /// <summary>Scanned signature image, base64 (PNG/JPG).</summary>
    public string? Signature { get; set; }

    public string? SignatureDataUrl => string.IsNullOrWhiteSpace(Signature) ? null : $"data:image/png;base64,{Signature}";
}

/// <summary>
/// The technologist list in App_Data/lab-technologists.json. Older files hold only names (a string array);
/// those are read as technologists with no other details.
/// </summary>
public static class LabTechnologistDirectory
{
    public const string DefaultDesignation = "Medical Technologist (Lab)";
    public const int MaxSignatureBytes = 512 * 1024;

    public static string FilePath(string contentRoot) => Path.Combine(contentRoot, "App_Data", "lab-technologists.json");

    private static string? Clip(string? value, int max)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        return text.Length > max ? text[..max] : text;
    }

    public static List<LabTechnologist> Normalize(IEnumerable<LabTechnologist?> items) => items
        .Where(x => x != null && !string.IsNullOrWhiteSpace(x.Name))
        .Select(x => new LabTechnologist
        {
            Name = Clip(x!.Name, 100)!,
            Designation = Clip(x.Designation, 100),
            Department = Clip(x.Department, 100),
            Others = Clip(x.Others, 200),
            Signature = string.IsNullOrWhiteSpace(x.Signature) ? null : x.Signature.Trim()
        })
        .GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
        .Select(g => g.Last())
        .OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
        .ToList();

    /// <summary>The saved list; empty when there is no file yet, null when the file exists but cannot be read.</summary>
    public static async Task<List<LabTechnologist>?> ReadAsync(string path)
    {
        if (!File.Exists(path)) return [];
        try { return Parse(await File.ReadAllTextAsync(path)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { return null; }
    }

    public static List<LabTechnologist> Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) throw new JsonException("The technologist list is not an array.");
        var items = new List<LabTechnologist?>();
        foreach (var element in doc.RootElement.EnumerateArray())
        {
            if (element.ValueKind == JsonValueKind.String) items.Add(new LabTechnologist { Name = element.GetString() ?? "" });
            else if (element.ValueKind == JsonValueKind.Object) items.Add(element.Deserialize<LabTechnologist>());
        }
        return Normalize(items);
    }

    public static async Task WriteAsync(string path, List<LabTechnologist> items)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(items.Select(x => new { x.Name, x.Designation, x.Department, x.Others, x.Signature }),
            new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temp, path, overwrite: true);
    }
}
