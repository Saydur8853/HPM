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
    /// <summary>A photo or scan of page 1 of the doctor's pad (data URL), used to line the blocks up; printed only when asked.</summary>
    public string? BackgroundImage { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.Now;
    public int UpdatedBy { get; set; }
}

/// <summary>The pad picture of page 2 or a later page, for a doctor whose pad has more than one page (one row per page).</summary>
public sealed class PrescriptionLayoutPicture
{
    public int ID { get; set; }
    public int DoctorID { get; set; }
    public int PageNo { get; set; }
    /// <summary>The picture as a data URL.</summary>
    public string Image { get; set; } = "";
}
