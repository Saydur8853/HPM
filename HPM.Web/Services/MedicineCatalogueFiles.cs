using System.IO.Compression;

namespace HPM.Web.Services;

public static class MedicineCatalogueFiles
{
    public const int MaxRows = 5000;
    public const int MaxFileBytes = 5 * 1024 * 1024;
    public static readonly HashSet<int> NumericColumns = [4, 5, 6, 9, 10];
    public static readonly string[] Headers =
        ["Name", "Type", "Generic", "Supplier", "BuyRate", "SaleRate", "ReOrderLevel", "VatApplicable", "SKU", "MedicineID", "AvailableStockReadOnly"];

    public static bool IsStockInputColumn(string normalizedHeader) => normalizedHeader is
        "stock" or "openingstock" or "balance" or "quantity" or "stockquantity" or "availableqty" or "availablestock";

    public sealed record Download(byte[] Content, string Extension, string ContentType, int PartCount);

    // Every generated workbook can be read back within the upload limits. A ZIP contains
    // independently importable workbooks, never a truncated catalogue or hidden extra data sheets.
    public static Download Export(IReadOnlyList<XlsxWorkbookBuilder.SheetSpec> sheets)
    {
        var parts = new List<byte[]>();
        var main = sheets[0];
        void AddPart(IReadOnlyList<IReadOnlyList<string>> rows)
        {
            var workbook = XlsxWorkbookBuilder.Build([main with { Rows = rows }, .. sheets.Skip(1)]);
            if (workbook.Length <= MaxFileBytes) { parts.Add(workbook); return; }
            if (rows.Count <= 1)
                throw new InvalidOperationException("Lookup data exceeds the 5 MB import limit. Reduce unused lookup records before exporting.");
            var half = rows.Count / 2;
            AddPart(rows.Take(half).ToList());
            AddPart(rows.Skip(half).ToList());
        }
        if (main.Rows.Count == 0) AddPart([]);
        else foreach (var chunk in main.Rows.Chunk(MaxRows)) AddPart(chunk);
        if (parts.Count == 1)
            return new(parts[0], "xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", 1);

        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            for (var i = 0; i < parts.Count; i++)
            {
                using var stream = zip.CreateEntry($"medicines-part-{i + 1:D3}.xlsx", CompressionLevel.NoCompression).Open();
                stream.Write(parts[i]);
            }
        return new(buffer.ToArray(), "zip", "application/zip", parts.Count);
    }
}
