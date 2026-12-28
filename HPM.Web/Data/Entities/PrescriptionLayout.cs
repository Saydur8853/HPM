namespace HPM.Web.Data.Entities;

/// <summary>
/// A doctor's own prescription page: where each part (patient, C/C, Dx, Rx, advice...) sits on the paper.
/// One per doctor; a doctor without one prints the standard prescription.
/// </summary>
public sealed class PrescriptionLayout
{
    public int ID { get; set; }
    public int DoctorID { get; set; }
    /// <summary>Paper, pad mode, printer offset and the blocks, as JSON (see <c>Services.RxCanvasSettings</c>).</summary>
    public string LayoutJson { get; set; } = "{}";
    /// <summary>A photo or scan of the doctor's pad (data URL), used to line the blocks up; printed only when asked.</summary>
    public string? BackgroundImage { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.Now;
    public int UpdatedBy { get; set; }
}
