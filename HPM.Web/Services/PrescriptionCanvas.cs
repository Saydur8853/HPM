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
    /// <summary>How many pages the pad has (each block says which page it is on).</summary>
    public int PageCount { get; set; } = 1;
    /// <summary>
    /// The pad's forms: runs of pages printed together (e.g. pages 1-4 at the first visit, 5-8 later). Each names the
    /// page it starts on; empty = the whole pad is one form.
    /// </summary>
    public List<RxCanvasForm> Forms { get; set; } = [];
    public List<RxCanvasBlock> Blocks { get; set; } = [];

    public double PageWidth => PrescriptionCanvas.PageWidth(Paper);
    public double PageHeight => PrescriptionCanvas.PageHeight(Paper);
}

/// <summary>A form of the pad: it starts on <see cref="FromPage"/> and runs up to the page before the next form.</summary>
public sealed class RxCanvasForm
{
    public string Name { get; set; } = "";
    public int FromPage { get; set; } = 1;
}

/// <summary>A form's pages, worked out from the pad: Index is its place among the forms (0 = first).</summary>
public sealed record RxFormRange(int Index, string Name, int From, int To)
{
    public bool Holds(int page) => page >= From && page <= To;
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
    /// <summary>The page of the pad this block is on: 1, or 2 on a two-page pad.</summary>
    public int Page { get; set; } = 1;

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

    // Set by PrescriptionCanvas.Paginate for each printed page.
    /// <summary>Number of the first medicine on this page (11 on a page that goes on from 10 medicines).</summary>
    public int RxStart { get; set; } = 1;
    /// <summary>A page that only carries on what did not fit on the page before.</summary>
    public bool Continued { get; set; }
    public int PageNo { get; set; } = 1;
    public int PageTotal { get; set; } = 1;
}

/// <summary>One printed sheet: which page of the pad it uses, and what it carries.</summary>
public sealed record RxPrintPage(int DesignPage, RxCanvasData Data, int Form = 0);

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
    public static RxCanvasBlock NewBlock(RxCanvasSettings settings, string kind, int page = 1)
    {
        var scale = settings.PageWidth / 210;
        var label = SingleKinds.FirstOrDefault(k => k.Kind == kind).Label ?? "";
        var key = kind;
        for (var n = 2; settings.Blocks.Any(b => b.Key == key); n++) key = $"{kind}-{n}";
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
            Text = kind == RxCanvasKinds.Text ? "Text" : null,
            Page = Math.Clamp(page, 1, Math.Max(1, settings.PageCount))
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
            PageCount = settings.PageCount,
            Forms = settings.Forms.Select(f => new RxCanvasForm { Name = f.Name, FromPage = f.FromPage }).ToList(),
            Blocks = settings.Blocks.Select(b => new RxCanvasBlock
            {
                Key = b.Key, Kind = b.Kind, Label = b.Label, ShowLabel = b.ShowLabel, Bold = b.Bold, Align = b.Align,
                Text = b.Text, Visible = b.Visible, Page = b.Page,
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
            s.PageCount = Math.Clamp(s.PageCount, 1, MaxDesignPages);
            foreach (var b in s.Blocks)
            {
                b.Page = Math.Clamp(b.Page, 1, s.PageCount);
                if (string.IsNullOrWhiteSpace(b.Key)) b.Key = b.Kind;
                if (s.Blocks.TakeWhile(x => x != b).Any(x => x.Key == b.Key)) b.Key = $"{b.Key}-{s.Blocks.IndexOf(b)}";
                b.FontSize = Math.Clamp(b.FontSize, 5, 40);
                b.W = Math.Max(b.W, 0.3);
                b.H = Math.Max(b.H, 0.3);
                if (b.Align is not ("left" or "center" or "right")) b.Align = "left";
            }
            NormalizeForms(s);
            return s;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The doctor's saved page, or null when the doctor has none.</summary>
    /// <remarks>Backgrounds holds one pad picture (or null) per page: index 0 = page 1, as many as the pad has pages.</remarks>
    public static async Task<(RxCanvasSettings Settings, List<string?> Backgrounds)?> LoadAsync(HpmDbContext db, int doctorId)
    {
        if (doctorId <= 0) return null;
        var row = await db.PrescriptionLayouts.AsNoTracking().FirstOrDefaultAsync(x => x.DoctorID == doctorId);
        var settings = Parse(row?.LayoutJson);
        if (settings is null) return null;
        var backgrounds = new List<string?> { row!.BackgroundImage };
        if (settings.PageCount > 1)
        {
            var more = await db.PrescriptionLayoutPictures.AsNoTracking()
                .Where(x => x.DoctorID == doctorId && x.PageNo > 1 && x.PageNo <= settings.PageCount)
                .ToDictionaryAsync(x => x.PageNo, x => x.Image);
            for (var p = 2; p <= settings.PageCount; p++) backgrounds.Add(more.GetValueOrDefault(p));
        }
        return (settings, backgrounds);
    }

    /// <summary>Saves the doctor's page; backgrounds are the pad pictures by page (index 0 = page 1).</summary>
    public static async Task SaveAsync(HpmDbContext db, int doctorId, RxCanvasSettings settings, IReadOnlyList<string?> backgrounds, int userId)
    {
        string? Picture(int page) => page <= settings.PageCount && page <= backgrounds.Count
            && !string.IsNullOrWhiteSpace(backgrounds[page - 1]) ? backgrounds[page - 1] : null;
        var row = await db.PrescriptionLayouts.FirstOrDefaultAsync(x => x.DoctorID == doctorId);
        if (row is null)
        {
            row = new PrescriptionLayout { DoctorID = doctorId };
            db.PrescriptionLayouts.Add(row);
        }
        row.LayoutJson = Serialize(settings);
        row.BackgroundImage = Picture(1);
        // pages 2 and after: one row per page that has a picture
        var others = await db.PrescriptionLayoutPictures.Where(x => x.DoctorID == doctorId).ToListAsync();
        foreach (var old in others.Where(x => Picture(x.PageNo) is null || x.PageNo < 2)) db.PrescriptionLayoutPictures.Remove(old);
        for (var p = 2; p <= settings.PageCount; p++)
        {
            if (Picture(p) is not { } image) continue;
            var pic = others.FirstOrDefault(x => x.PageNo == p);
            if (pic is null) db.PrescriptionLayoutPictures.Add(new PrescriptionLayoutPicture { DoctorID = doctorId, PageNo = p, Image = image });
            else pic.Image = image;
        }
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
        for (var scale = 1.0; scale > 0.6; scale -= 0.05)
            if (Needed(block, d, lines, block.FontSize * scale) <= block.H) return Math.Round(scale, 2);
        return 0.6;
    }

    /// <summary>Whether a block's words fit its box at this share of its font size.</summary>
    public static bool Fits(RxCanvasBlock block, RxCanvasData d, double scale)
    {
        var lines = Lines(block, d);
        if (lines.Count == 0 || block.W <= 1 || block.H <= 1) return true;
        return Needed(block, d, lines, block.FontSize * scale) <= block.H;
    }

    private static double Needed(RxCanvasBlock block, RxCanvasData d, List<string> lines, double fontPt)
    {
        const double mmPerPt = 0.3528;
        var charW = fontPt * mmPerPt * 0.5;
        var perLine = Math.Max(6, (int)(block.W / charW));
        var rows = lines.Sum(l => Math.Max(1, (int)Math.Ceiling(l.Length / (double)perLine)));
        var lineH = fontPt * mmPerPt * 1.4;
        var heading = block.ShowLabel && block.Label.Length > 0 ? fontPt * 1.15 * mmPerPt * 1.5 : 0;
        var gaps = block.Kind == RxCanvasKinds.Rx ? MedicineGroups(d.Medicines).Count * fontPt * mmPerPt * 0.45 : 0;
        return rows * lineH + heading + gaps;
    }

    // ===== Pages =====
    /// <summary>A safety limit only: a doctor adds as many pages as the pad has.</summary>
    public const int MaxDesignPages = 20;
    /// <summary>The most extra sheets one prescription adds when its lists do not fit the pad's pages.</summary>
    public const int MaxExtraSheets = 10;
    /// <summary>A list that would need a font smaller than this share of its size goes on to another page instead.</summary>
    public const double ContinueBelowScale = 0.75;

    /// <summary>Blocks whose list can carry on to another page when it does not fit its box.</summary>
    public static bool Flows(string kind) => kind is RxCanvasKinds.Rx or RxCanvasKinds.Advice or RxCanvasKinds.Investigations
        or RxCanvasKinds.Complaints or RxCanvasKinds.Diagnosis;

    /// <summary>Boxes whose words come from the prescription itself: once in each form, on one of its pages.</summary>
    public static bool OncePerForm(string kind) => Flows(kind) || kind == RxCanvasKinds.Vitals;

    // ===== Forms =====

    /// <summary>The pad's forms with their pages; a pad without forms is one form of all its pages.</summary>
    public static List<RxFormRange> Forms(RxCanvasSettings settings)
    {
        var count = Math.Max(1, settings.PageCount);
        var starts = settings.Forms.Where(f => f.FromPage >= 1 && f.FromPage <= count)
            .GroupBy(f => f.FromPage).Select(g => g.First()).OrderBy(f => f.FromPage).ToList();
        if (starts.Count == 0) return [new RxFormRange(0, "", 1, count)];
        return starts.Select((f, i) => new RxFormRange(i, f.Name, i == 0 ? 1 : f.FromPage,
            i + 1 < starts.Count ? starts[i + 1].FromPage - 1 : count)).ToList();
    }

    public static RxFormRange FormOf(RxCanvasSettings settings, int page)
    {
        var forms = Forms(settings);
        return forms.LastOrDefault(f => f.From <= page) ?? forms[0];
    }

    /// <summary>Keeps the forms tidy: in page order, one per start page, the first on page 1, and none when only one is left.</summary>
    public static void NormalizeForms(RxCanvasSettings settings)
    {
        var forms = settings.Forms.Where(f => f.FromPage >= 1 && f.FromPage <= settings.PageCount)
            .GroupBy(f => f.FromPage).Select(g => g.First()).OrderBy(f => f.FromPage).ToList();
        if (forms.Count > 0) forms[0].FromPage = 1;
        for (var i = 0; i < forms.Count; i++)
            if (string.IsNullOrWhiteSpace(forms[i].Name)) forms[i].Name = FormName(i);
            else forms[i].Name = forms[i].Name.Trim();
        settings.Forms = forms.Count > 1 ? forms : [];
    }

    public static string FormName(int index) => $"Form {(char)('A' + Math.Clamp(index, 0, 25))}";

    /// <summary>Starts a new form on this page (2 or later): it and the pages after it, up to the next form, become the new form.</summary>
    public static bool StartFormAt(RxCanvasSettings settings, int page)
    {
        if (page < 2 || page > settings.PageCount || Forms(settings).Any(f => f.From == page)) return false;
        if (settings.Forms.Count == 0) settings.Forms.Add(new RxCanvasForm { Name = FormName(0), FromPage = 1 });
        var taken = settings.Forms.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var n = settings.Forms.Count;
        while (taken.Contains(FormName(n)) && n < 25) n++;
        settings.Forms.Add(new RxCanvasForm { Name = FormName(n), FromPage = page });
        NormalizeForms(settings);
        return true;
    }

    /// <summary>
    /// Joins the form that starts on this page with the form before it. Refused (the clashing boxes are returned)
    /// when both forms have the same list (e.g. both have Rx), since a form holds each list once.
    /// </summary>
    public static List<string> JoinFormWithPrevious(RxCanvasSettings settings, int page)
    {
        var forms = Forms(settings);
        var form = forms.FirstOrDefault(f => f.From == page && f.Index > 0);
        if (form is null) return [];
        var before = forms[form.Index - 1];
        var clash = settings.Blocks.Where(b => OncePerForm(b.Kind) && form.Holds(b.Page)
                && settings.Blocks.Any(x => x.Kind == b.Kind && before.Holds(x.Page)))
            .Select(b => KindName(b.Kind)).Distinct().ToList();
        if (clash.Count > 0) return clash;
        settings.Forms.RemoveAll(f => f.FromPage == page);
        NormalizeForms(settings);
        return [];
    }

    /// <summary>The form a print starts on: before any medicine is written the first form, after it the (last) form with Rx.</summary>
    public static int SuggestedForm(RxCanvasSettings settings, RxCanvasData d)
    {
        var forms = Forms(settings);
        if (forms.Count == 1 || d.Medicines.Count == 0) return 0;
        var withRx = forms.LastOrDefault(f => settings.Blocks.Any(b => b.Visible && b.Kind == RxCanvasKinds.Rx && f.Holds(b.Page)));
        return (withRx ?? forms[^1]).Index;
    }

    /// <summary>
    /// Adds a page to the pad and returns its number. The header, patient line, signature, barcode and lines of page 1
    /// are copied to it, so the doctor only moves the lists (advice, tests...) that belong there.
    /// </summary>
    public static int AddPage(RxCanvasSettings settings)
    {
        if (settings.PageCount >= MaxDesignPages) return settings.PageCount;
        var page = ++settings.PageCount;
        foreach (var b in settings.Blocks.Where(b => b.Page == 1 && !OncePerForm(b.Kind)).ToList())
        {
            var copy = NewBlock(settings, b.Kind, page);
            copy.Label = b.Label; copy.ShowLabel = b.ShowLabel; copy.X = b.X; copy.Y = b.Y; copy.W = b.W; copy.H = b.H;
            copy.FontSize = b.FontSize; copy.Bold = b.Bold; copy.Align = b.Align; copy.Text = b.Text; copy.Visible = b.Visible;
            settings.Blocks.Add(copy);
        }
        return page;
    }

    /// <summary>
    /// Takes a page (2 or later) off the pad: its lists (Rx, advice...) move to another page of the same form (or to
    /// the page before, when the form had only this page and the form before has no such list), its own copies of the
    /// header go, and the pages after it move up one.
    /// </summary>
    public static void RemovePage(RxCanvasSettings settings, int page)
    {
        if (page < 2 || page > settings.PageCount) return;
        var form = FormOf(settings, page);
        var before = form.Index > 0 ? Forms(settings)[form.Index - 1] : null;
        settings.Blocks.RemoveAll(b => b.Page == page && !OncePerForm(b.Kind));
        foreach (var b in settings.Blocks.Where(b => b.Page == page).ToList())
        {
            if (page > form.From) b.Page = page - 1;
            else if (form.To > page) b.Page = page + 1; // becomes this page number once the pages move up
            else if (before is not null && settings.Blocks.Any(x => x.Kind == b.Kind && before.Holds(x.Page))) settings.Blocks.Remove(b);
            else b.Page = page - 1;
        }
        foreach (var b in settings.Blocks.Where(b => b.Page > page)) b.Page--;
        if (form.From == page && form.To == page) settings.Forms.RemoveAll(f => f.FromPage == page);
        foreach (var f in settings.Forms.Where(f => f.FromPage > page)) f.FromPage--;
        settings.PageCount--;
        NormalizeForms(settings);
    }

    /// <summary>A long prescription, to see in the designer how a page carries on to the next one.</summary>
    public static RxCanvasData LongSample(RxCanvasData d)
    {
        string[] names = ["Tab. Napa Extend 665 mg", "Cap. Seclo 20 mg", "Tab. Montair 10 mg", "Tab. Rosuva 10 mg", "Tab. Bisoprolol 2.5 mg",
            "Tab. Ecosprin 75 mg", "Cap. Omidon 10 mg", "Tab. Losectil 20 mg", "Syp. Ambrox", "Tab. Calbo-D", "Tab. Neurobion",
            "Tab. Metfo 500 mg", "Inj. Ceftriaxone 1 g", "Tab. Azithrocin 500 mg", "Cream Betnovate-N", "Tab. Alatrol 10 mg"];
        var meds = d.Medicines.ToList();
        foreach (var n in names)
            meds.Add(new() { Name = n, Generic = "Generic name", Dose = "1 + 0 + 1", Instruction = "After meal", Duration = "14 Days" });
        return new RxCanvasData
        {
            PatientName = d.PatientName, PatientId = d.PatientId, Age = d.Age, Sex = d.Sex, BloodGroup = d.BloodGroup, Weight = d.Weight,
            Contact = d.Contact, Date = d.Date, DocNo = d.DocNo, BarcodeCode = d.BarcodeCode, DoctorName = d.DoctorName,
            DoctorDegree = d.DoctorDegree, DoctorDesignation = d.DoctorDesignation, Department = d.Department, Room = d.Room,
            ChamberTime = d.ChamberTime, OffDay = d.OffDay, Bp = d.Bp, Pulse = d.Pulse, Temp = d.Temp,
            Complaints = d.Complaints, Diagnosis = d.Diagnosis,
            Tests = [.. d.Tests, "S. Creatinine", "Lipid profile", "HbA1c", "ECG", "USG of whole abdomen", "Urine R/M/E"],
            Medicines = meds,
            Advice = (d.Advice ?? "") + "\nAvoid oily and spicy food\nWalk 30 minutes every day\nCheck blood pressure every week\nSleep 7-8 hours\nNo smoking"
        };
    }

    /// <summary>
    /// The sheets one prescription prints. Every page of the pad is printed once, in order; when a list (medicines, advice,
    /// tests, complaints, diagnosis) does not fit its box, the rest goes on a copy of that page, with the patient,
    /// signature and pad art again, the medicine numbers carrying on and "Page 2/3" at the foot.
    /// </summary>
    public static List<RxPrintPage> Paginate(RxCanvasSettings settings, RxCanvasData d, int? form = null)
    {
        var pages = new List<RxPrintPage>();
        foreach (var f in Forms(settings).Where(f => form is null || f.Index == form))
        {
            var sheets = PaginateForm(settings, d, f);
            for (var i = 0; i < sheets.Count; i++)
            {
                sheets[i].Data.PageNo = i + 1;
                sheets[i].Data.PageTotal = sheets.Count;
            }
            pages.AddRange(sheets);
        }
        return pages;
    }

    /// <summary>One form's sheets: every list starts again from the top in each form.</summary>
    private static List<RxPrintPage> PaginateForm(RxCanvasSettings settings, RxCanvasData d, RxFormRange form)
    {
        var queues = new Dictionary<string, (List<object> Items, int Next)>
        {
            [RxCanvasKinds.Rx] = (MedicineGroups(d.Medicines).Cast<object>().ToList(), 0),
            [RxCanvasKinds.Advice] = (SplitLines(d.Advice).Cast<object>().ToList(), 0),
            [RxCanvasKinds.Complaints] = (SplitLines(d.Complaints).Cast<object>().ToList(), 0),
            [RxCanvasKinds.Diagnosis] = (SplitLines(d.Diagnosis).Cast<object>().ToList(), 0),
            [RxCanvasKinds.Investigations] = (d.Tests.Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => (object)t.Trim()).ToList(), 0)
        };
        int Left(string kind) => queues[kind].Items.Count - queues[kind].Next;

        var pages = new List<RxPrintPage>();
        var extra = 0;
        for (var p = form.From; p <= form.To; p++)
        {
            var flowing = settings.Blocks.Where(b => b.Visible && b.Page == p && Flows(b.Kind)).ToList();
            var first = true;
            do
            {
                if (!first) extra++;
                var page = PageData(d, first);
                foreach (var block in flowing)
                {
                    var (items, next) = queues[block.Kind];
                    var left = items.Count - next;
                    if (left <= 0) continue;
                    // as many as fit at a readable size, at least one
                    var take = 1;
                    while (take < left)
                    {
                        Fill(page, block.Kind, items, next, take + 1);
                        if (!Fits(block, page, ContinueBelowScale)) break;
                        take++;
                    }
                    if (extra >= MaxExtraSheets) take = left; // no more extra sheets: this one takes the rest (it shrinks)
                    Fill(page, block.Kind, items, next, take);
                    queues[block.Kind] = (items, next + take);
                }
                pages.Add(new RxPrintPage(p, page, form.Index));
                first = false;
            } while (flowing.Any(b => Left(b.Kind) > 0) && extra < MaxExtraSheets);
        }
        return pages;
    }

    /// <summary>The patient, doctor and date for one sheet, with the lists left empty; a continuation sheet leaves out O/E.</summary>
    private static RxCanvasData PageData(RxCanvasData d, bool first) => new()
    {
        PatientName = d.PatientName, PatientId = d.PatientId, Age = d.Age, Sex = d.Sex, BloodGroup = d.BloodGroup,
        Weight = first ? d.Weight : null, Contact = d.Contact, Date = d.Date, DocNo = d.DocNo, BarcodeCode = d.BarcodeCode,
        DoctorName = d.DoctorName, DoctorDegree = d.DoctorDegree, DoctorDesignation = d.DoctorDesignation, Department = d.Department,
        Room = d.Room, ChamberTime = d.ChamberTime, OffDay = d.OffDay,
        Bp = first ? d.Bp : null, Pulse = first ? d.Pulse : null, Temp = first ? d.Temp : null,
        Continued = !first
    };

    private static void Fill(RxCanvasData page, string kind, List<object> items, int from, int count)
    {
        var part = items.Skip(from).Take(count).ToList();
        switch (kind)
        {
            case RxCanvasKinds.Rx:
                page.Medicines = part.Cast<List<RxCanvasMedicine>>().SelectMany(g => g).ToList();
                page.RxStart = from + 1;
                break;
            case RxCanvasKinds.Advice: page.Advice = string.Join("\n", part.Cast<string>()); break;
            case RxCanvasKinds.Complaints: page.Complaints = string.Join("\n", part.Cast<string>()); break;
            case RxCanvasKinds.Diagnosis: page.Diagnosis = string.Join("\n", part.Cast<string>()); break;
            case RxCanvasKinds.Investigations: page.Tests = part.Cast<string>().ToList(); break;
        }
    }
}
