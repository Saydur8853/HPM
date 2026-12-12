namespace HPM.Web.Data.Entities;

public sealed class DiagnosticPackage
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public decimal Fee { get; set; }
    public bool IsActive { get; set; } = true;
    public List<DiagnosticPackageItem> Items { get; set; } = [];

    public static string FormatCode(int id) => $"PKG-{id}";
}

public sealed class DiagnosticPackageItem
{
    public int PackageId { get; set; }
    public int ServiceId { get; set; }
    public int Quantity { get; set; } = 1;
}
