using System.Globalization;
using System.Text.RegularExpressions;
using Hpm.LabIntegration;
using HPM.Web.Data;
using HPM.Web.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace HPM.Web.Services;

/// <summary>A picture's details without its bytes, for lists and the report.</summary>
public sealed record DiagnosticImageInfo(long ID, long? MemoID, int? TestID, string Source, string FileName, int ByteSize,
    int? Width, int? Height, string? Caption, bool ShowOnReport, int SortOrder, string? Modality, string? DeviceName,
    string? DevicePatientId, string? DeviceAccession, string? DevicePatientName, string? StudyDescription,
    DateTime? AcquiredAt, DateTime CreatedAt, string CreatedBy)
{
    public string Url => $"/diagnostic-images/{ID}";
}

/// <summary>
/// Pictures of imaging tests: uploaded on the imaging report page, or sent from a DICOM machine by the lab PC gateway.
/// </summary>
public sealed class DiagnosticImageService(IDbContextFactory<HpmDbContext> factory)
{
    public const int MaxUploadBytes = 10 * 1024 * 1024;
    public const int MaxImagesPerTest = 40;
    /// <summary>A gateway picture is matched to a bill the patient had in the last this many days.</summary>
    public const int MatchWindowDays = 7;

    public async Task<List<DiagnosticImageInfo>> ListAsync(long memoId, int testId, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        return await Project(db.DiagnosticImages.AsNoTracking().Where(x => !x.IsDeleted && x.MemoID == memoId && x.TestID == testId)
            .OrderBy(x => x.SortOrder).ThenBy(x => x.ID)).ToListAsync(ct);
    }

    /// <summary>How many pictures each test of a bill has, for the test buttons.</summary>
    public async Task<Dictionary<int, int>> CountsAsync(long memoId, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        return await db.DiagnosticImages.AsNoTracking().Where(x => !x.IsDeleted && x.MemoID == memoId && x.TestID != null)
            .GroupBy(x => x.TestID!.Value).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
    }

    /// <summary>Gateway pictures not yet on a test: none matched, or the bill has several imaging tests. Newest first.</summary>
    public async Task<List<DiagnosticImageInfo>> UnassignedAsync(int days = 30, CancellationToken ct = default)
    {
        var since = DateTime.Now.AddDays(-days);
        await using var db = await factory.CreateDbContextAsync(ct);
        return await Project(db.DiagnosticImages.AsNoTracking().Where(x => !x.IsDeleted && x.TestID == null && x.CreatedAt >= since)
            .OrderByDescending(x => x.ID).Take(200)).ToListAsync(ct);
    }

    public async Task<(byte[] Bytes, string ContentType, string FileName)?> GetBytesAsync(long id, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var image = await db.DiagnosticImages.AsNoTracking().Where(x => x.ID == id && !x.IsDeleted)
            .Select(x => new { x.ContentType, x.FileName }).FirstOrDefaultAsync(ct);
        if (image == null) return null;
        var bytes = await db.DiagnosticImageData.AsNoTracking().Where(x => x.ImageID == id).Select(x => x.Bytes).FirstOrDefaultAsync(ct);
        return bytes == null ? null : (bytes, image.ContentType, image.FileName);
    }

    public async Task<DiagnosticImageInfo> UploadAsync(long memoId, int testId, string fileName, byte[] bytes, string user, CancellationToken ct = default)
    {
        if (bytes.Length == 0 || bytes.Length > MaxUploadBytes) throw new ArgumentException("Image must be smaller than 10 MB.");
        var kind = ImageFormat.Detect(bytes) ?? throw new ArgumentException("Only JPG, PNG or WebP pictures can be added.");
        await using var db = await factory.CreateDbContextAsync(ct);
        if (!await db.EmergencyMemos.AnyAsync(x => x.ID == memoId, ct)) throw new ArgumentException("Bill not found.");
        var existing = await db.DiagnosticImages.Where(x => !x.IsDeleted && x.MemoID == memoId && x.TestID == testId).CountAsync(ct);
        if (existing >= MaxImagesPerTest) throw new ArgumentException($"A test can hold at most {MaxImagesPerTest} pictures.");
        var (width, height) = ImageFormat.Size(bytes);
        var image = new DiagnosticImage
        {
            MemoID = memoId, TestID = testId, Source = DiagnosticImageSources.Upload,
            FileName = SafeName(fileName, kind.Extension), ContentType = kind.ContentType, ByteSize = bytes.Length,
            Width = width, Height = height, SortOrder = await NextSortAsync(db, memoId, testId, ct),
            CreatedAt = DateTime.Now, CreatedBy = Trim(user, 100) ?? "",
        };
        await SaveNewAsync(db, image, bytes, user, ct);
        return Info(image);
    }

    public async Task SetShowOnReportAsync(long id, bool show, string user, CancellationToken ct = default) =>
        await ChangeAsync(id, user, "ShowOnReport", x => x.ShowOnReport = show, ct);

    public async Task SetCaptionAsync(long id, string? caption, string user, CancellationToken ct = default) =>
        await ChangeAsync(id, user, "Caption", x => x.Caption = Trim(caption, 200), ct);

    public async Task DeleteAsync(long id, string user, CancellationToken ct = default) =>
        await ChangeAsync(id, user, "Deleted", x => { x.IsDeleted = true; x.DeletedAt = DateTime.Now; x.DeletedBy = Trim(user, 100); }, ct);

    /// <summary>Puts a gateway picture on a bill's test (or moves one to another test).</summary>
    public async Task AssignAsync(long id, long memoId, int testId, string user, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        if (!await db.EmergencyMemoItems.AnyAsync(x => x.MemoID == memoId && x.TestID == testId, ct))
            throw new ArgumentException("This test is not on the bill.");
        var sort = await NextSortAsync(db, memoId, testId, ct);
        await ChangeAsync(id, user, "Assigned", x => { x.MemoID = memoId; x.TestID = testId; x.SortOrder = sort; }, ct);
    }

    /// <summary>Moves a picture one place earlier or later among its test's pictures.</summary>
    public async Task MoveAsync(long id, int step, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var image = await db.DiagnosticImages.FirstOrDefaultAsync(x => x.ID == id && !x.IsDeleted, ct);
        if (image?.MemoID == null || image.TestID == null) return;
        var list = await db.DiagnosticImages.Where(x => !x.IsDeleted && x.MemoID == image.MemoID && x.TestID == image.TestID)
            .OrderBy(x => x.SortOrder).ThenBy(x => x.ID).ToListAsync(ct);
        var at = list.FindIndex(x => x.ID == id); var to = at + Math.Sign(step);
        if (at < 0 || to < 0 || to >= list.Count) return;
        (list[at], list[to]) = (list[to], list[at]);
        for (var i = 0; i < list.Count; i++) list[i].SortOrder = i + 1;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Stores a picture from the lab PC gateway and matches it to a bill when it can. Sending it again is harmless.</summary>
    public async Task<GatewayReceipt> ReceiveFromGatewayAsync(Guid gatewayId, GatewayImageRequest request, CancellationToken ct = default)
    {
        byte[] bytes;
        try { bytes = Convert.FromBase64String(request.JpegBase64); }
        catch (FormatException) { throw new ArgumentException("Image is not valid base64.", nameof(request.JpegBase64)); }
        if (bytes.Length > GatewayImageRequest.MaxImageBytes || ImageFormat.Detect(bytes) is not { } kind)
            throw new ArgumentException("Image must be a JPEG or PNG under 6 MB.", nameof(request.JpegBase64));
        await using var db = await factory.CreateDbContextAsync(ct);
        if (await db.DiagnosticImages.AnyAsync(x => x.GatewayID == gatewayId && x.EventID == request.EventId, ct))
            return new GatewayReceipt(request.EventId, "Stored");
        var acquired = ParseDicomDateTime(request.StudyDate, request.StudyTime);
        var (memoId, testId) = await MatchAsync(db, request, ct);
        var (width, height) = ImageFormat.Size(bytes);
        var image = new DiagnosticImage
        {
            MemoID = memoId, TestID = testId, Source = DiagnosticImageSources.Dicom,
            FileName = SafeName($"{Trim(request.Modality, 16) ?? "IMG"}-{request.SopInstanceUid}", kind.Extension), ContentType = kind.ContentType,
            ByteSize = bytes.Length, Width = width ?? NullIfZero(request.Width), Height = height ?? NullIfZero(request.Height),
            SortOrder = memoId is { } m && testId is { } t ? await NextSortAsync(db, m, t, ct) : 0,
            GatewayID = gatewayId, EventID = request.EventId,
            SopInstanceUid = Trim(request.SopInstanceUid, 64), StudyInstanceUid = Trim(request.StudyInstanceUid, 64),
            Modality = Trim(request.Modality, 16), DeviceName = Trim(request.DeviceName, 64) ?? Trim(request.DeviceId, 64),
            DevicePatientId = Trim(request.PatientId, 64), DeviceAccession = Trim(request.AccessionNumber, 64),
            DevicePatientName = Trim(request.PatientName?.Replace('^', ' '), 100), StudyDescription = Trim(request.StudyDescription, 100),
            AcquiredAt = acquired, CreatedAt = DateTime.Now, CreatedBy = "Lab gateway",
        };
        try { await SaveNewAsync(db, image, bytes, "Lab gateway", ct); }
        catch (DbUpdateException)
        {
            // Two sends of the same picture at once: the unique index let one in; the other is a success too.
            if (!await StoredAlreadyAsync(gatewayId, request.EventId, ct)) throw;
        }
        return new GatewayReceipt(request.EventId, "Stored");
    }

    private async Task<bool> StoredAlreadyAsync(Guid gatewayId, Guid eventId, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        return await db.DiagnosticImages.AnyAsync(x => x.GatewayID == gatewayId && x.EventID == eventId, ct);
    }

    /// <summary>
    /// The bill and imaging test a machine picture belongs to. The machine's Accession Number or Patient ID is read as a
    /// bill number (B00000123, R00000123 or 123) or as the patient's PID (then their latest bill of the last days with an
    /// imaging test). The test is the bill's only imaging test, or the only one of the picture's kind (USG, X-ray ...).
    /// </summary>
    private static async Task<(long? MemoId, int? TestId)> MatchAsync(HpmDbContext db, GatewayImageRequest request, CancellationToken ct)
    {
        var since = DateTime.Today.AddDays(-MatchWindowDays);
        foreach (var token in new[] { request.AccessionNumber, request.PatientId }.Select(x => x?.Trim()).Where(x => !string.IsNullOrEmpty(x)).Distinct())
        {
            var candidates = new List<long>();
            if (BillNumber.TryParse(token, out var billId) && await db.EmergencyMemos.AnyAsync(x => x.ID == billId, ct))
                candidates.Add(billId);
            else if (token!.Length <= 11)
                candidates = await db.EmergencyMemos.AsNoTracking().Where(x => x.PatientID == token && x.TransDate >= since)
                    .OrderByDescending(x => x.ID).Select(x => x.ID).Take(10).ToListAsync(ct);
            foreach (var memoId in candidates)
            {
                var imaging = await ImagingTestsAsync(db, memoId, ct);
                if (imaging.Count == 0) continue;
                return (memoId, PickTest(imaging, request.Modality, request.StudyDescription));
            }
        }
        return (null, null);
    }

    private static async Task<List<(int Id, string Name)>> ImagingTestsAsync(HpmDbContext db, long memoId, CancellationToken ct)
    {
        var tests = await (from item in db.EmergencyMemoItems.AsNoTracking()
                           join service in db.Services.AsNoTracking() on item.TestID equals service.ID
                           where item.MemoID == memoId
                           select service).Distinct().ToListAsync(ct);
        var categoryIds = tests.Where(x => x.CategoryID.HasValue).Select(x => x.CategoryID!.Value).Distinct().ToList();
        var categories = await db.ServiceCategories.AsNoTracking().Where(x => categoryIds.Contains(x.ID)).ToDictionaryAsync(x => x.ID, ct);
        return tests.Where(s => DiagnosticTestRouting.IsImaging(s, s.CategoryID is { } c ? categories.GetValueOrDefault(c) : null))
            .Select(s => (s.ID, s.Name ?? "")).ToList();
    }

    /// <summary>The bill's one imaging test, or the one test of the picture's kind; null when it cannot tell.</summary>
    public static int? PickTest(IReadOnlyList<(int Id, string Name)> imagingTests, string? modality, string? studyDescription)
    {
        if (imagingTests.Count == 1) return imagingTests[0].Id;
        var kind = KindOfModality(modality);
        var sameKind = kind == null ? [] : imagingTests.Where(t => KindOfName(t.Name) == kind).ToList();
        if (sameKind.Count == 1) return sameKind[0].Id;
        var pool = sameKind.Count > 1 ? sameKind : imagingTests;
        var words = Regex.Split((studyDescription ?? "").ToLowerInvariant(), "[^a-z0-9]+").Where(w => w.Length >= 3 && w is not ("usg" or "ultrasound" or "study")).ToList();
        if (words.Count == 0) return null;
        var byWords = pool.Where(t => words.Any(w => t.Name.Contains(w, StringComparison.OrdinalIgnoreCase))).ToList();
        return byWords.Count == 1 ? byWords[0].Id : null;
    }

    private static string? KindOfModality(string? modality) => (modality ?? "").Trim().ToUpperInvariant() switch
    {
        "US" => "US",
        "CR" or "DX" or "DR" or "RF" or "MG" => "XR",
        "CT" => "CT",
        "MR" => "MR",
        "ECG" => "ECG",
        "ES" => "ENDO",
        _ => null,
    };

    public static string? KindOfName(string name)
    {
        var s = name.ToLowerInvariant();
        if (s.Contains("echo")) return "ECHO";
        if (s.Contains("usg") || s.Contains("ultra") || s.Contains("sono") || s.Contains("doppler") || s.Contains("tvs")) return "US";
        if (s.Contains("x-ray") || s.Contains("xray") || s.Contains("x ray") || s.Contains("radiograph") || s.Contains("opg")) return "XR";
        if (s.Contains("mri")) return "MR";
        if (Regex.IsMatch(s, @"\bct\b")) return "CT";
        if (s.Contains("ecg") || s.Contains("ekg")) return "ECG";
        if (s.Contains("endo")) return "ENDO";
        return null;
    }

    public static DateTime? ParseDicomDateTime(string? date, string? time)
    {
        if (!DateTime.TryParseExact(date?.Trim(), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)) return null;
        var t = new string((time ?? "").Trim().TakeWhile(char.IsDigit).ToArray());
        if (t.Length >= 4 && int.TryParse(t[..2], out var h) && int.TryParse(t[2..4], out var m) && h < 24 && m < 60)
        {
            var sec = t.Length >= 6 && int.TryParse(t[4..6], out var s) && s < 60 ? s : 0;
            return day.Add(new TimeSpan(h, m, sec));
        }
        return day;
    }

    private async Task ChangeAsync(long id, string user, string what, Action<DiagnosticImage> change, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var image = await db.DiagnosticImages.FirstOrDefaultAsync(x => x.ID == id && !x.IsDeleted, ct)
            ?? throw new ArgumentException("Picture not found.");
        change(image);
        db.AuditLogs.Add(new AuditLog { UserName = Trim(user, 100) ?? "system", Action = "Update", EntityName = "DiagnosticImage", EntityID = id.ToString(CultureInfo.InvariantCulture), ChangedFields = what });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Picture and bytes in one transaction. The app retries failed SQL calls (EnableRetryOnFailure), which refuses a
    /// transaction opened by hand, so it runs inside the execution strategy with a fresh context for each attempt.
    /// </summary>
    private async Task SaveNewAsync(HpmDbContext db, DiagnosticImage image, byte[] bytes, string user, CancellationToken ct)
    {
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var attempt = await factory.CreateDbContextAsync(ct);
            image.ID = 0;
            await using var tx = await attempt.Database.BeginTransactionAsync(ct);
            attempt.DiagnosticImages.Add(image);
            await attempt.SaveChangesAsync(ct);
            attempt.DiagnosticImageData.Add(new DiagnosticImageData { ImageID = image.ID, Bytes = bytes });
            attempt.AuditLogs.Add(new AuditLog { UserName = Trim(user, 100) ?? "system", Action = "Insert", EntityName = "DiagnosticImage", EntityID = image.ID.ToString(CultureInfo.InvariantCulture),
                ChangedFields = $"{image.Source}; Memo {image.MemoID?.ToString(CultureInfo.InvariantCulture) ?? "-"}; Test {image.TestID?.ToString(CultureInfo.InvariantCulture) ?? "-"}" });
            await attempt.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        });
    }

    private static async Task<int> NextSortAsync(HpmDbContext db, long memoId, int testId, CancellationToken ct) =>
        (await db.DiagnosticImages.Where(x => !x.IsDeleted && x.MemoID == memoId && x.TestID == testId).MaxAsync(x => (int?)x.SortOrder, ct) ?? 0) + 1;

    private static IQueryable<DiagnosticImageInfo> Project(IQueryable<DiagnosticImage> q) => q.Select(x => new DiagnosticImageInfo(
        x.ID, x.MemoID, x.TestID, x.Source, x.FileName, x.ByteSize, x.Width, x.Height, x.Caption, x.ShowOnReport, x.SortOrder,
        x.Modality, x.DeviceName, x.DevicePatientId, x.DeviceAccession, x.DevicePatientName, x.StudyDescription, x.AcquiredAt, x.CreatedAt, x.CreatedBy));

    private static DiagnosticImageInfo Info(DiagnosticImage x) => new(x.ID, x.MemoID, x.TestID, x.Source, x.FileName, x.ByteSize, x.Width, x.Height,
        x.Caption, x.ShowOnReport, x.SortOrder, x.Modality, x.DeviceName, x.DevicePatientId, x.DeviceAccession, x.DevicePatientName,
        x.StudyDescription, x.AcquiredAt, x.CreatedAt, x.CreatedBy);

    private static string SafeName(string? name, string extension)
    {
        var stem = Path.GetFileNameWithoutExtension(name ?? "");
        stem = Regex.Replace(stem, @"[^\w\-. ]+", "_").Trim(' ', '.', '_');
        if (stem.Length == 0) stem = "image";
        if (stem.Length > 180) stem = stem[..180];
        return stem + extension;
    }

    private static int? NullIfZero(int value) => value > 0 ? value : null;

    private static string? Trim(string? value, int max)
    {
        var v = value?.Trim();
        return string.IsNullOrEmpty(v) ? null : v.Length > max ? v[..max] : v;
    }
}

/// <summary>Bill numbers as printed (B00000123), on the report barcode (R00000123) or bare (123).</summary>
public static class BillNumber
{
    public static bool TryParse(string? value, out long id)
    {
        id = 0;
        var match = Regex.Match((value ?? "").Trim(), @"\A[BbRr]?0*([1-9][0-9]{0,17})\z", RegexOptions.CultureInvariant);
        return match.Success && long.TryParse(match.Groups[1].Value, out id);
    }
}

/// <summary>Recognises JPEG / PNG / WebP by their first bytes and reads their size without decoding.</summary>
public static class ImageFormat
{
    public sealed record Kind(string ContentType, string Extension);
    public static readonly Kind Jpeg = new("image/jpeg", ".jpg");
    public static readonly Kind Png = new("image/png", ".png");
    public static readonly Kind Webp = new("image/webp", ".webp");

    public static Kind? Detect(ReadOnlySpan<byte> b)
    {
        if (b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) return Jpeg;
        if (b.Length >= 8 && b[..8].SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A })) return Png;
        if (b.Length >= 12 && b[..4].SequenceEqual("RIFF"u8) && b[8..12].SequenceEqual("WEBP"u8)) return Webp;
        return null;
    }

    public static (int? Width, int? Height) Size(ReadOnlySpan<byte> b)
    {
        var kind = Detect(b);
        if (kind == Png && b.Length >= 24)
            return (ReadBigEndian32(b[16..20]), ReadBigEndian32(b[20..24]));
        if (kind == Jpeg)
        {
            var i = 2;
            while (i + 9 < b.Length)
            {
                if (b[i] != 0xFF) { i++; continue; }
                var marker = b[i + 1];
                if (marker is 0xD8 or 0x01 or (>= 0xD0 and <= 0xD7) or 0xFF) { i += marker == 0xFF ? 1 : 2; continue; }
                var length = (b[i + 2] << 8) | b[i + 3];
                if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC)
                    return ((b[i + 7] << 8) | b[i + 8], (b[i + 5] << 8) | b[i + 6]);
                if (length < 2) break;
                i += 2 + length;
            }
        }
        return (null, null);
    }

    private static int? ReadBigEndian32(ReadOnlySpan<byte> b)
    {
        var v = (b[0] << 24) | (b[1] << 16) | (b[2] << 8) | b[3];
        return v is > 0 and <= 100000 ? v : null;
    }
}
