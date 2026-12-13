namespace HPM.Web.Data.Entities;

public sealed class DiagnosticRoom
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Location { get; set; } = "";
}

public sealed class DiagnosticRoomAssignment
{
    public int Id { get; set; }
    public int RoomId { get; set; }
    public DiagnosticRoom Room { get; set; } = null!;
    public string? CodePrefix { get; set; }
    public int? ServiceId { get; set; }
}
