using System.Text.Json;
using System.Text.Json.Serialization;
using HPM.Web.Data;
using HPM.Web.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace HPM.Web.Services;

/// <summary>A doctor's prescription page: the paper, how it is printed and where each block sits.</summary>
public sealed class RxCanvasSettings
{
    /// <summary>A4 or A5.</summary>
    public string Paper { get; set; } = "A4";
    /// <summary>The doctor prints on a pad that already carries the header and footer: only the patient's part is printed.</summary>
    public bool PrePrintedPad { get; set; }
    /// <summary>Print the uploaded pad picture too (plain paper only), so plain paper looks like the pad.</summary>
    public bool PrintBackground { get; set; }
    /// <summary>Moves everything printed right/down (mm, may be negative) when a printer feeds the pad a little off.</summary>
    public double OffsetX { get; set; }
    public double OffsetY { get; set; }
    public List<RxCanvasBlock> Blocks { get; set; } = [];

    public double PageWidth => PrescriptionCanvas.PageWidth(Paper);
    public double PageHeight => PrescriptionCanvas.PageHeight(Paper);
}

/// <summary>One box on the page. Sizes are in millimetres from the top-left corner of the paper; font size in points.</summary>
public sealed class RxCanvasBlock
{
    public string Key { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Label { get; set; } = "";
    public bool ShowLabel { get; set; } = true;
    public double X { get; set; }
    public double Y { get; set; }
    public double W { get; set; }
    public double H { get; set; }
    public double FontSize { get; set; } = 10;
    public bool Bold { get; set; }
    /// <summary>left, center or right.</summary>
    public string Align { get; set; } = "left";
    /// <summary>The words of a free text block.</summary>
    public string? Text { get; set; }
    public bool Visible { get; set; } = true;

    /// <summary>Parts that a printed pad already carries; left out when printing on such a pad.</summary>
    [JsonIgnore] public bool IsPadArt => PrescriptionCanvas.IsPadArt(Kind);
    [JsonIgnore] public bool IsLine => Kind is RxCanvasKinds.HLine or RxCanvasKinds.VLine;
}

public static class RxCanvasKinds
{
    public const string Doctor = "doctor";
    public const string Hospital = "hospital";
    public const string Chamber = "chamber";
    public const string Patient = "patient";
    public const string Vitals = "vitals";
    public const string Complaints = "complaints";
    public const string Diagnosis = "diagnosis";
    public const string Investigations = "investigations";
    public const string Rx = "rx";
    public const string Advice = "advice";
    public const string Signature = "signature";
    public const string Barcode = "barcode";
    public const string Text = "text";
    public const string HLine = "hline";
    public const string VLine = "vline";
}

/// <summary>What one prescription puts on the page.</summary>
public sealed class RxCanvasData
{
    public string? PatientName { get; set; }
    public string? PatientId { get; set; }
    public string? Age { get; set; }
    public string? Sex { get; set; }
    public string? BloodGroup { get; set; }
    public string? Weight { get; set; }
    public string? Contact { get; set; }
    public DateTime Date { get; set; } = DateTime.Now;
    public string? DocNo { get; set; }
    public string? BarcodeCode { get; set; }

    public string? DoctorName { get; set; }
    public string? DoctorDegree { get; set; }
    public string? DoctorDesignation { get; set; }
    public string? Department { get; set; }
    public string? Room { get; set; }
    public string? ChamberTime { get; set; }
    public string? OffDay { get; set; }

    public string? Complaints { get; set; }
    public string? Diagnosis { get; set; }
    public string? Bp { get; set; }
    public string? Pulse { get; set; }
    public string? Temp { get; set; }
    public List<string> Tests { get; set; } = [];
    public List<RxCanvasMedicine> Medicines { get; set; } = [];
    public string? Advice { get; set; }
}

public sealed class RxCanvasMedicine
{
    /// <summary>A later step of the medicine before it (a tapering dose): printed under it as "তারপর ...".</summary>
    public bool IsStep { get; set; }
    public string Name { get; set; } = "";
    public string? Generic { get; set; }
    public string? Dose { get; set; }
    public string? Instruction { get; set; }
    public string? Duration { get; set; }
}

public static class PrescriptionCanvas
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    /// <summary>Blocks a page has at most once, with the name shown in the designer and the heading printed by default.</summary>
    public static readonly IReadOnlyList<(string Kind, string Name, string Label)> SingleKinds =
    [
        (RxCanvasKinds.Doctor, "Doctor name & degree", ""),
        (RxCanvasKinds.Hospital, "Hospital name & logo", ""),
        (RxCanvasKinds.Chamber, "Chamber: room, time, off day", ""),
        (RxCanvasKinds.Patient, "Patient: name, age, sex, date", ""),
        (RxCanvasKinds.Vitals, "O/E: BP, pulse, weight", "O/E"),
        (RxCanvasKinds.Complaints, "C/C: complaints", "C/C"),
        (RxCanvasKinds.Diagnosis, "Dx: diagnosis", "Dx"),
        (RxCanvasKinds.Investigations, "Ix: investigations", "Ix"),
        (RxCanvasKinds.Rx, "Rx: medicines", "Rx"),
        (RxCanvasKinds.Advice, "Advice", "Advice"),
        (RxCanvasKinds.Signature, "Signature", "Signature"),
        (RxCanvasKinds.Barcode, "Barcode", "")
    ];

    public static string KindName(string kind) => kind switch
    {
        RxCanvasKinds.Text => "Text",
        RxCanvasKinds.HLine => "Line (across)",
        RxCanvasKinds.VLine => "Line (down)",
        _ => SingleKinds.FirstOrDefault(k => k.Kind == kind).Name ?? kind
    };

    public static bool IsPadArt(string kind) => kind is RxCanvasKinds.Doctor or RxCanvasKinds.Hospital or RxCanvasKinds.Chamber
        or RxCanvasKinds.Text or RxCanvasKinds.HLine or RxCanvasKinds.VLine or RxCanvasKinds.Signature;

    public static double PageWidth(string? paper) => IsA5(paper) ? 148 : 210;
    public static double PageHeight(string? paper) => IsA5(paper) ? 210 : 297;
    public static bool IsA5(string? paper) => string.Equals(paper, "A5", StringComparison.OrdinalIgnoreCase);

    /// <summary>A common Bangladeshi pad: doctor and hospital on top, C/C, O/E, Dx and Ix down the left, Rx and advice on the right.</summary>
    public static RxCanvasSettings Sample(string paper = "A4")
    {
        var a4 = new RxCanvasSettings
        {
            Paper = "A4",
            Blocks =
            [
                Block(RxCanvasKinds.Doctor, "", 10, 9, 112, 27, 11),
                Block(RxCanvasKinds.Hospital, "", 126, 9, 74, 27, 9, align: "right"),
                Block(RxCanvasKinds.HLine, "", 10, 38, 190, 0.6, 10, key: "hline1"),
                Block(RxCanvasKinds.Patient, "", 10, 40.5, 190, 8, 10),
                Block(RxCanvasKinds.HLine, "", 10, 50, 190, 0.6, 10, key: "hline2"),
                Block(RxCanvasKinds.VLine, "", 68, 53, 0.6, 200, 10, key: "vline1"),
                Block(RxCanvasKinds.Complaints, "C/C", 10, 55, 55, 38, 10),
                Block(RxCanvasKinds.Vitals, "O/E", 10, 95, 55, 30, 10),
                Block(RxCanvasKinds.Diagnosis, "Dx", 10, 127, 55, 28, 10),
                Block(RxCanvasKinds.Investigations, "Ix", 10, 157, 55, 70, 10),
                Block(RxCanvasKinds.Rx, "Rx", 73, 55, 127, 150, 11),
                Block(RxCanvasKinds.Advice, "Advice", 73, 208, 127, 42, 10),
                Block(RxCanvasKinds.Barcode, "", 10, 256, 55, 14, 8),
                Block(RxCanvasKinds.Signature, "Signature", 140, 256, 60, 14, 9, align: "center"),
                Block(RxCanvasKinds.HLine, "", 10, 273, 190, 0.6, 10, key: "hline3"),
                Block(RxCanvasKinds.Chamber, "", 10, 275, 190, 12, 9, align: "center")
            ]
        };
        return IsA5(paper) ? Rescale(a4, "A5") : a4;
    }

    private static RxCanvasBlock Block(string kind, string label, double x, double y, double w, double h, double font,
        string align = "left", string? key = null) => new()
    {
        Key = key ?? kind, Kind = kind, Label = label, ShowLabel = label.Length > 0,
        X = x, Y = y, W = w, H = h, FontSize = font, Align = align
    };

    /// <summary>A new block of a kind, near the top-left of the page, sized for the paper.</summary>
    public static RxCanvasBlock NewBlock(RxCanvasSettings settings, string kind)
    {
        var scale = settings.PageWidth / 210;
        var label = SingleKinds.FirstOrDefault(k => k.Kind == kind).Label ?? "";
        var key = kind;
        if (kind is RxCanvasKinds.Text or RxCanvasKinds.HLine or RxCanvasKinds.VLine)
        {
            var n = 1;
            while (settings.Blocks.Any(b => b.Key == $"{kind}{n}")) n++;
            key = $"{kind}{n}";
        }
        var (w, h) = kind switch
        {
            RxCanvasKinds.HLine => (120.0, 0.6),
            RxCanvasKinds.VLine => (0.6, 100.0),
            RxCanvasKinds.Text => (70.0, 10.0),
            RxCanvasKinds.Rx => (120.0, 120.0),
            RxCanvasKinds.Patient => (190.0, 8.0),
            _ => (60.0, 30.0)
        };
        return new RxCanvasBlock
        {
            Key = key, Kind = kind, Label = label, ShowLabel = label.Length > 0,
            X = Round(20 * scale), Y = Round(20 * scale),
            W = kind == RxCanvasKinds.VLine ? 0.6 : Round(w * scale),
            H = kind == RxCanvasKinds.HLine ? 0.6 : Round(h * scale),
            FontSize = Round(10 * Math.Max(scale, 0.8)),
            Text = kind == RxCanvasKinds.Text ? "Text" : null
        };
    }

    /// <summary>The same page on another paper size: every block keeps its place relative to the paper.</summary>
    public static RxCanvasSettings Rescale(RxCanvasSettings settings, string paper)
    {
        var from = settings.PageWidth;
        var to = PageWidth(paper);
        var f = to / from;
        var fontF = f >= 1 ? Math.Min(f, 1.33) : Math.Max(f, 0.75);
        return new RxCanvasSettings
        {
            Paper = IsA5(paper) ? "A5" : "A4",
            PrePrintedPad = settings.PrePrintedPad,
            PrintBackground = settings.PrintBackground,
            OffsetX = settings.OffsetX,
            OffsetY = settings.OffsetY,
            Blocks = settings.Blocks.Select(b => new RxCanvasBlock
            {
                Key = b.Key, Kind = b.Kind, Label = b.Label, ShowLabel = b.ShowLabel, Bold = b.Bold, Align = b.Align,
                Text = b.Text, Visible = b.Visible,
                X = Round(b.X * f), Y = Round(b.Y * f),
                W = b.Kind == RxCanvasKinds.VLine ? b.W : Round(b.W * f),
                H = b.Kind == RxCanvasKinds.HLine ? b.H : Round(b.H * f),
                FontSize = Math.Round(b.FontSize * fontF * 2) / 2
            }).ToList()
        };
    }

    public static double Round(double mm) => Math.Round(mm * 2, MidpointRounding.AwayFromZero) / 2;

    public static string Serialize(RxCanvasSettings settings) => JsonSerializer.Serialize(settings, Json);

    /// <summary>The saved page, or null when it is missing or cannot be read.</summary>
    public static RxCanvasSettings? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            var s = JsonSerializer.Deserialize<RxCanvasSettings>(json, Json);
            if (s is null || s.Blocks.Count == 0) return null;
            s.Paper = IsA5(s.Paper) ? "A5" : "A4";
            s.Blocks = s.Blocks.Where(b => !string.IsNullOrWhiteSpace(b.Kind)).ToList();
            foreach (var b in s.Blocks)
            {
                if (string.IsNullOrWhiteSpace(b.Key)) b.Key = b.Kind;
                b.FontSize = Math.Clamp(b.FontSize, 5, 40);
                b.W = Math.Max(b.W, 0.3);
                b.H = Math.Max(b.H, 0.3);
                if (b.Align is not ("left" or "center" or "right")) b.Align = "left";
            }
            return s;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The doctor's saved page, or null when the doctor has none.</summary>
    public static async Task<(RxCanvasSettings Settings, string? Background)?> LoadAsync(HpmDbContext db, int doctorId)
    {
        if (doctorId <= 0) return null;
        var row = await db.PrescriptionLayouts.AsNoTracking().FirstOrDefaultAsync(x => x.DoctorID == doctorId);
        var settings = Parse(row?.LayoutJson);
        return settings is null ? null : (settings, row!.BackgroundImage);
    }

    public static async Task SaveAsync(HpmDbContext db, int doctorId, RxCanvasSettings settings, string? background, int userId)
    {
        var row = await db.PrescriptionLayouts.FirstOrDefaultAsync(x => x.DoctorID == doctorId);
        if (row is null)
        {
            row = new PrescriptionLayout { DoctorID = doctorId };
            db.PrescriptionLayouts.Add(row);
        }
        row.LayoutJson = Serialize(settings);
        row.BackgroundImage = string.IsNullOrWhiteSpace(background) ? null : background;
        row.UpdatedAt = DateTime.Now;
        row.UpdatedBy = userId;
        await db.SaveChangesAsync();
    }

    /// <summary>A made-up patient for the designer and its test print.</summary>
    public static RxCanvasData SampleData() => new()
    {
        PatientName = "Md. Rahim Uddin", PatientId = "P-000123", Age = "45Y", Sex = "Male", Weight = "68 kg", BloodGroup = "B+",
        Contact = "01700-000000", Date = DateTime.Now, DocNo = "RX-0000", BarcodeCode = "RX-0000",
        DoctorName = "Dr. Doctor Name", DoctorDegree = "MBBS, FCPS (Medicine)", DoctorDesignation = "Consultant", Department = "Medicine",
        Room = "201", ChamberTime = "5 PM - 9 PM", OffDay = "Friday",
        Complaints = "Fever for 3 days\nDry cough\nHeadache", Diagnosis = "Viral fever",
        Bp = "120/80 mmHg", Pulse = "84 b/min", Temp = "101 °F",
        Tests = ["CBC", "CRP", "Chest X-ray P/A view"],
        Medicines =
        [
            new() { Name = "Tab. Napa 500 mg", Generic = "Paracetamol", Dose = "1 + 1 + 1", Instruction = "After meal", Duration = "5 Days" },
            new() { Name = "Tab. Fexo 120 mg", Generic = "Fexofenadine", Dose = "0 + 0 + 1", Instruction = "After meal", Duration = "7 Days" },
            new() { Name = "Syp. Tusca", Generic = "Dextromethorphan", Dose = "2 tsf + 2 tsf + 2 tsf", Instruction = "After meal", Duration = "5 Days" }
        ],
        Advice = "Drink plenty of water\nTake rest\nCome back after 7 days with reports"
    };

    /// <summary>The lines a block prints, used both to draw it and to judge whether it fits its box.</summary>
    public static List<string> Lines(RxCanvasBlock block, RxCanvasData d) => block.Kind switch
    {
        RxCanvasKinds.Complaints => SplitLines(d.Complaints),
        RxCanvasKinds.Diagnosis => SplitLines(d.Diagnosis),
        RxCanvasKinds.Investigations => d.Tests.Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.Trim()).ToList(),
        RxCanvasKinds.Advice => SplitLines(d.Advice),
        RxCanvasKinds.Vitals => new[]
            {
                string.IsNullOrWhiteSpace(d.Bp) ? null : $"BP: {d.Bp}",
                string.IsNullOrWhiteSpace(d.Pulse) ? null : $"Pulse: {d.Pulse}",
                string.IsNullOrWhiteSpace(d.Temp) ? null : $"Temp: {d.Temp}",
                string.IsNullOrWhiteSpace(d.Weight) ? null : $"Weight: {d.Weight}"
            }.Where(x => x is not null).Select(x => x!).ToList(),
        RxCanvasKinds.Rx => d.Medicines.SelectMany(m => m.IsStep ? new[] { StepDetail(m) } : new[] { m.Name, MedicineDetail(m) }).ToList(),
        RxCanvasKinds.Patient => [PatientLine(d)],
        RxCanvasKinds.Text => SplitLines(block.Text),
        _ => []
    };

    public static string MedicineDetail(RxCanvasMedicine m) =>
        string.Join("  —  ", new[] { m.Dose, m.Instruction, m.Duration }.Where(x => !string.IsNullOrWhiteSpace(x)));

    /// <summary>The line of a later step: "তারপর 0 + 0 + 1  —  After meal  —  7 Days".</summary>
    public static string StepDetail(RxCanvasMedicine m) => $"{RxMedicineRules.ThenWord} {MedicineDetail(m)}";

    /// <summary>The medicines with their তারপর steps: one numbered entry per medicine.</summary>
    public static List<List<RxCanvasMedicine>> MedicineGroups(IReadOnlyList<RxCanvasMedicine> medicines)
    {
        var groups = new List<List<RxCanvasMedicine>>();
        foreach (var m in medicines)
        {
            if (m.IsStep && groups.Count > 0) groups[^1].Add(m);
            else groups.Add([m]);
        }
        return groups;
    }

    public static string PatientLine(RxCanvasData d) =>
        $"Name: {d.PatientName}  Age: {d.Age}  Sex: {d.Sex}  ID: {d.PatientId}  Date: {d.Date:dd-MM-yyyy}";

    public static List<string> SplitLines(string? text) => string.IsNullOrWhiteSpace(text)
        ? []
        : text.Replace("\\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(x => x.Trim()).Where(x => x.Length > 0).ToList();

    /// <summary>
    /// How much to shrink a block's words so they fit its box: 1 when they fit, down to 0.6 for a long list.
    /// Estimates line breaks from an average character width, so it errs a little on the safe side.
    /// </summary>
    public static double FitScale(RxCanvasBlock block, RxCanvasData d)
    {
        var lines = Lines(block, d);
        if (lines.Count == 0 || block.W <= 1 || block.H <= 1) return 1;
        double Needed(double fontPt)
        {
            var mmPerPt = 0.3528;
            var charW = fontPt * mmPerPt * 0.5;
            var perLine = Math.Max(6, (int)(block.W / charW));
            var rows = lines.Sum(l => Math.Max(1, (int)Math.Ceiling(l.Length / (double)perLine)));
            var lineH = fontPt * mmPerPt * 1.4;
            var heading = block.ShowLabel && block.Label.Length > 0 ? fontPt * 1.15 * mmPerPt * 1.5 : 0;
            var gaps = block.Kind == RxCanvasKinds.Rx ? d.Medicines.Count * fontPt * mmPerPt * 0.45 : 0;
            return rows * lineH + heading + gaps;
        }
        for (var scale = 1.0; scale > 0.6; scale -= 0.05)
            if (Needed(block.FontSize * scale) <= block.H) return Math.Round(scale, 2);
        return 0.6;
    }
}
