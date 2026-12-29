using System.Drawing;
using System.Drawing.Imaging;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using FellowOakDicom;
using FellowOakDicom.Imaging;
using FellowOakDicom.Imaging.Codec;
using Hpm.LabIntegration;
using Npgsql;

namespace Asoftpro.LabGateway;

/// <summary>Turns a received DICOM picture into a JPEG a browser can show.</summary>
public static class DicomJpeg
{
    public sealed record Result(byte[] Jpeg, int Width, int Height, int Frames);

    /// <summary>One JPEG per picture; for a clip (many frames) the middle frame.</summary>
    public static Result Convert(DicomFile file, long quality = 90)
    {
        var ds = file.Dataset;
        if (!ds.Contains(DicomTag.PixelData)) throw new InvalidDataException("The DICOM file has no picture (no pixel data).");
        var frames = Math.Max(1, ds.GetSingleValueOrDefault(DicomTag.NumberOfFrames, 1));
        var frame = frames > 1 ? frames / 2 : 0;
        var syntax = ds.InternalTransferSyntax;
        var photometric = ds.GetSingleValueOrDefault(DicomTag.PhotometricInterpretation, "").Trim();
        if (syntax == DicomTransferSyntax.JPEGProcess1 && photometric != "PALETTE COLOR")
        {
            // Baseline JPEG inside DICOM is already a JPEG file: send it as it is.
            var pixels = DicomPixelData.Create(ds);
            var bytes = pixels.GetFrame(frame).Data;
            if (bytes.Length > 3 && bytes[0] == 0xFF && bytes[1] == 0xD8) return new(bytes, pixels.Width, pixels.Height, frames);
        }
        if (syntax.IsEncapsulated) ds = ds.Clone(DicomTransferSyntax.ExplicitVRLittleEndian);
        var image = new DicomImage(ds, frame);
        using var rendered = image.RenderImage(frame);
        var (width, height) = (rendered.Width, rendered.Height);
        var bgra = rendered.AsBytes();
        if (bgra.Length < width * height * 4) throw new InvalidDataException("The picture could not be drawn.");
        using var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        var data = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try
        {
            for (var y = 0; y < height; y++)
                Marshal.Copy(bgra, y * width * 4, data.Scan0 + y * data.Stride, width * 4);
        }
        finally { bitmap.UnlockBits(data); }
        using var flat = new Bitmap(width, height, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(flat)) { g.Clear(Color.Black); g.DrawImageUnscaled(bitmap, 0, 0); }
        var encoder = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
        using var parameters = new EncoderParameters(1);
        parameters.Param[0] = new EncoderParameter(Encoder.Quality, quality);
        using var output = new MemoryStream();
        flat.Save(output, encoder, parameters);
        return new(output.ToArray(), width, height, frames);
    }
}

/// <summary>Sends queued DICOM pictures to HPM (POST /api/lab-gateway/images), retrying while HPM cannot be reached.</summary>
public sealed class DicomSyncWorker(GatewayConfig config, HttpClient http)
{
    public static async Task RunAsync(GatewayConfig config, CancellationToken ct)
    {
        if (!config.GetDevice(DicomReceiver.DeviceId).Enabled) return;
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(60) };
        var worker = new DicomSyncWorker(config, http);
        var cleanedAt = DateTimeOffset.MinValue;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (config.HpmSync.Enabled) await worker.SyncOnceAsync(ct);
                if (DateTimeOffset.UtcNow - cleanedAt > TimeSpan.FromHours(6)) { await worker.CleanUpAsync(ct); cleanedAt = DateTimeOffset.UtcNow; }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception error)
            {
                GatewayDiagnostics.Error(DicomReceiver.DeviceId, "HPM Sync", "PICTURE_SYNC_FAILED", error,
                    "Check HPM URL, access token, network and PostgreSQL. Pictures not sent are kept and retried.");
            }
            try { await Task.Delay(TimeSpan.FromSeconds(10), ct); } catch (OperationCanceledException) { return; }
        }
    }

    private Uri Endpoint => new(config.HpmSync.BaseUrl.TrimEnd('/') + "/api/lab-gateway/images");

    public async Task<int> SyncOnceAsync(CancellationToken ct = default)
    {
        config.HpmSync.Validate();
        await using var db = new NpgsqlConnection(config.ConnectionString); await db.OpenAsync(ct);
        // The same rule as results: a copied lab PC must not send another hospital's pictures.
        await using (var binding = new NpgsqlCommand("SELECT gateway_id,endpoint FROM hpm_sync_binding WHERE id=1", db))
        await using (var reader = await binding.ExecuteReaderAsync(ct))
        {
            if (await reader.ReadAsync(ct) && (reader.GetGuid(0) != config.HpmSync.GatewayId || reader.GetString(1) != config.HpmSync.Endpoint.AbsoluteUri))
                throw new InvalidOperationException("This database is bound to a different HPM gateway or URL; pictures are kept and not sent.");
        }
        var pending = new List<Row>();
        await using (var query = new NpgsqlCommand("""
            SELECT id,sync_event_id,file_path,patient_id,patient_name,accession,modality,study_description,study_uid,sop_instance_uid,study_date,study_time,sync_attempts
            FROM dicom_images WHERE hpm_sent_at IS NULL AND NOT sync_blocked AND sync_next_at<=now() ORDER BY id LIMIT 10
            """, db))
        await using (var r = await query.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct))
                pending.Add(new(r.GetInt64(0), r.GetGuid(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetString(6),
                    r.GetString(7), r.GetString(8), r.GetString(9), r.GetString(10), r.GetString(11), r.GetInt32(12)));
        var sent = 0;
        foreach (var row in pending)
        {
            bool stored = false, blocked = false;
            string detail;
            GatewayImageRequest? request = null;
            try
            {
                var picture = DicomJpeg.Convert(await DicomFile.OpenAsync(row.Path));
                if (picture.Jpeg.Length > GatewayImageRequest.MaxImageBytes)
                    picture = DicomJpeg.Convert(await DicomFile.OpenAsync(row.Path), 70);
                request = new GatewayImageRequest
                {
                    EventId = row.EventId, DeviceId = DicomReceiver.DeviceId, DeviceName = "Ultrasound",
                    PatientId = row.PatientId, PatientName = row.PatientName, AccessionNumber = row.Accession, Modality = row.Modality,
                    StudyDescription = picture.Frames > 1 ? Clip($"{row.Description} (clip, {picture.Frames} frames)".Trim(), 100) : row.Description,
                    StudyInstanceUid = row.StudyUid, SopInstanceUid = row.SopUid, StudyDate = row.StudyDate, StudyTime = Clip(row.StudyTime, 16),
                    Width = picture.Width, Height = picture.Height, JpegBase64 = System.Convert.ToBase64String(picture.Jpeg),
                };
                detail = "Ready to send.";
                if (!request.IsValid()) { blocked = true; detail = "The picture is larger than HPM accepts (6 MB) or has invalid fields."; }
            }
            catch (Exception error) when (error is IOException or InvalidDataException or DicomDataException or DicomImagingException or DicomCodecException or ArgumentException or ExternalException or UnauthorizedAccessException)
            {
                blocked = true;
                detail = $"The picture could not be turned into a JPEG ({SafeError.Describe(error)}). On the machine, choose uncompressed (Explicit/Implicit VR Little Endian) DICOM sending.";
            }
            if (!blocked && request != null)
            {
                using var message = new HttpRequestMessage(HttpMethod.Post, Endpoint);
                message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.HpmSync.ApiToken);
                message.Headers.Add("X-Gateway-Id", config.HpmSync.GatewayId.ToString());
                message.Content = JsonContent.Create(request);
                using var response = await http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, ct);
                detail = $"HPM returned HTTP {(int)response.StatusCode}. Check HPM URL, access token and server status.";
                blocked = response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.RequestEntityTooLarge;
                if (response.IsSuccessStatusCode)
                {
                    var body = await response.Content.ReadAsByteArrayAsync(ct);
                    var receipt = body.Length <= 4096 ? System.Text.Json.JsonSerializer.Deserialize<GatewayReceipt>(body, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)) : null;
                    stored = receipt?.EventId == row.EventId && receipt.Status == "Stored";
                    detail = stored ? "Sent to HPM: the picture is on the imaging report page." : "HPM returned an invalid receipt; the picture is retried.";
                }
            }
            await using var update = new NpgsqlCommand("""
                UPDATE dicom_images SET hpm_sent_at=CASE WHEN @sent THEN now() ELSE NULL END,sync_blocked=@blocked,sync_attempts=sync_attempts+1,
                  sync_next_at=now()+make_interval(secs=>@delay),sync_detail=@detail,
                  status=CASE WHEN @sent THEN 'Sent to HPM' WHEN @blocked THEN 'Needs review' ELSE 'Retry pending' END WHERE id=@id
                """, db);
            update.Parameters.AddWithValue("sent", stored); update.Parameters.AddWithValue("blocked", blocked);
            update.Parameters.AddWithValue("delay", Math.Min(1800, 10 * (1 << Math.Min(row.Attempts, 7))));
            update.Parameters.AddWithValue("detail", detail); update.Parameters.AddWithValue("id", row.Id);
            await update.ExecuteNonQueryAsync(ct);
            if (stored) sent++;
            else
            {
                GatewayDiagnostics.Write(blocked ? "Error" : "Warning", DicomReceiver.DeviceId, "HPM Sync", "PICTURE_DELIVERY_FAILED",
                    blocked ? "A machine picture needs review." : "A machine picture is waiting to be resent.", detail,
                    blocked ? "Check the machine's DICOM settings; send the picture again after fixing them." : "Check the internet connection and HPM; it is retried by itself.");
                if (!blocked) break; // Do not hammer HPM while it cannot be reached.
            }
        }
        return sent;
    }

    /// <summary>Pictures already in HPM are kept on this PC for 30 days, then their files are removed.</summary>
    public async Task CleanUpAsync(CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(config.ConnectionString); await db.OpenAsync(ct);
        var old = new List<(long Id, string Path)>();
        await using (var query = new NpgsqlCommand("SELECT id,file_path FROM dicom_images WHERE hpm_sent_at < now()-interval '30 days' AND NOT file_removed LIMIT 500", db))
        await using (var r = await query.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct)) old.Add((r.GetInt64(0), r.GetString(1)));
        foreach (var (id, path) in old)
        {
            try { if (path.StartsWith(DicomReceiver.SpoolDirectory, StringComparison.OrdinalIgnoreCase)) File.Delete(path); }
            catch (IOException) { continue; }
            await using var done = new NpgsqlCommand("UPDATE dicom_images SET file_removed=true WHERE id=@id", db);
            done.Parameters.AddWithValue("id", id); await done.ExecuteNonQueryAsync(ct);
        }
    }

    private static string Clip(string value, int max) => value.Length > max ? value[..max] : value;

    private sealed record Row(long Id, Guid EventId, string Path, string PatientId, string PatientName, string Accession, string Modality,
        string Description, string StudyUid, string SopUid, string StudyDate, string StudyTime, int Attempts);
}
