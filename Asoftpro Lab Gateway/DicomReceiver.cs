using System.Net;
using System.Text;
using FellowOakDicom;
using FellowOakDicom.Network;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Asoftpro.LabGateway;

/// <summary>
/// DICOM Storage SCP for the ultrasound (or X-ray) machine: the machine "sends" or "stores" a picture to this PC
/// (C-STORE). Each picture is written to disk and queued in PostgreSQL before the machine is told it was received;
/// <see cref="DicomSyncWorker"/> turns it into a JPEG and sends it to HPM.
/// On the machine: DICOM storage server = this PC's lab IP, port (11112) and AE Title (ASOFTPRO).
/// </summary>
public static class DicomReceiver
{
    public const string DeviceId = "USG";
    public const string DefaultAeTitle = "ASOFTPRO";
    public const int DefaultPort = 11112;
    public static string SpoolDirectory => Path.Combine(GatewayConfig.Root, "Dicom");

    /// <summary>What the receiving service needs; fo-dicom hands it to each association as its user state.</summary>
    public sealed record Context(GatewayConfig Config, DeviceConnection Settings, Action<string, string> Received);

    public static async Task RunAsync(GatewayConfig config, DeviceConnection settings, GatewayStore store, CancellationToken ct)
    {
        if (!settings.Enabled)
        {
            while (!ct.IsCancellationRequested)
            {
                await store.StatusAsync("Not configured", "The DICOM receiver is off. Set it up in this device's Connection settings.", false, ct);
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
            }
            return;
        }
        if (!LabNetwork.HasAddress(settings.BindAddress))
        {
            var waiting = $"This PC does not have the lab IP {settings.BindAddress} on a connected adapter; the DICOM receiver opens by itself when it is back.";
            GatewayDiagnostics.Write("Warning", DeviceId, "Connection", "LAB_IP_MISSING", $"Lab IP {settings.BindAddress} is not available; waiting for it.",
                waiting, "Connect the lab LAN cable and check the switch.");
            await LabNetwork.WaitForAddressAsync(settings.BindAddress, () => store.StatusAsync("Waiting for lab IP", waiting, false, ct), ct);
        }
        Directory.CreateDirectory(SpoolDirectory);
        var last = "";
        var context = new Context(config, settings, (patient, detail) => last = $"Last picture: {DateTime.Now:dd MMM HH:mm} · {patient}. {detail}");
        using var server = DicomServerFactory.Create<StoreScp>(settings.BindAddress, settings.Port, userState: context);
        if (server.Exception is { } failed) throw failed;
        GatewayDiagnostics.Write("Info", DeviceId, "Connection", "DICOM_LISTENING", "DICOM receiver is open.",
            $"Storage SCP {settings.BindAddress}:{settings.Port}, AE Title {AeTitleOf(settings)}; machine {settings.DeviceAddress}.",
            "On the ultrasound machine, add this PC as the DICOM storage server with the same IP, port and AE Title.");
        using var lost = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var watch = LabNetwork.WatchAddressAsync(settings.BindAddress, lost, lost.Token);
        try
        {
            while (!lost.IsCancellationRequested)
            {
                // A DICOM machine connects only while it sends: "connected" here means the receiver is open and ready.
                await store.StatusAsync("Listening (DICOM)", $"Ready on {settings.BindAddress}:{settings.Port}, AE Title {AeTitleOf(settings)}. {last}".Trim(), true, ct);
                await Task.Delay(TimeSpan.FromSeconds(5), lost.Token);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            GatewayDiagnostics.Write("Warning", DeviceId, "Connection", "LAB_IP_LOST", $"Lab IP {settings.BindAddress} disappeared; the DICOM receiver closed.",
                "", "Reconnect the lab LAN cable. The receiver reopens by itself.");
        }
        finally
        {
            lost.Cancel();
            server.Stop();
            try { await watch; } catch (OperationCanceledException) { }
            if (ct.IsCancellationRequested)
                try { await store.StatusAsync("Stopped", "Receiver service stopped.", false, CancellationToken.None); } catch { }
        }
    }

    public static string AeTitleOf(DeviceConnection settings) =>
        string.IsNullOrWhiteSpace(settings.AeTitle) ? DefaultAeTitle : settings.AeTitle.Trim().ToUpperInvariant();

    /// <summary>Transfer syntaxes this receiver can turn into a JPEG; every machine can send at least the first two.</summary>
    internal static readonly DicomTransferSyntax[] AcceptedSyntaxes =
    [
        DicomTransferSyntax.ExplicitVRLittleEndian,
        DicomTransferSyntax.ImplicitVRLittleEndian,
        DicomTransferSyntax.JPEGProcess1,
        DicomTransferSyntax.RLELossless,
    ];

    /// <summary>Writes the picture to disk and queues it. Sending the same picture again replaces nothing.</summary>
    internal static async Task<bool> QueueAsync(GatewayConfig config, DicomFile file, string callingAe, CancellationToken ct)
    {
        var ds = file.Dataset;
        var sop = ds.GetSingleValueOrDefault(DicomTag.SOPInstanceUID, "");
        if (sop.Length is 0 or > 64) throw new InvalidDataException("The picture has no valid SOP Instance UID.");
        var day = Path.Combine(SpoolDirectory, DateTime.Now.ToString("yyyyMMdd"));
        Directory.CreateDirectory(day);
        var path = Path.Combine(day, SafeFileName(sop) + ".dcm");
        var temp = path + ".part";
        await file.SaveAsync(temp);
        File.Move(temp, path, true);
        static string Text(DicomDataset d, DicomTag tag, int max)
        {
            var v = (d.GetSingleValueOrDefault(tag, "") ?? "").Trim();
            return v.Length > max ? v[..max] : v;
        }
        await using var db = new NpgsqlConnection(config.ConnectionString);
        await db.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO dicom_images(device_id,sop_instance_uid,file_path,calling_ae,patient_id,patient_name,accession,modality,
              study_description,study_uid,study_date,study_time,frames)
            VALUES(@device,@sop,@path,@ae,@pid,@pname,@acc,@mod,@desc,@study,@date,@time,@frames)
            ON CONFLICT(sop_instance_uid) DO NOTHING
            """, db);
        cmd.Parameters.AddWithValue("device", DeviceId); cmd.Parameters.AddWithValue("sop", sop); cmd.Parameters.AddWithValue("path", path);
        cmd.Parameters.AddWithValue("ae", callingAe.Length > 16 ? callingAe[..16] : callingAe);
        cmd.Parameters.AddWithValue("pid", Text(ds, DicomTag.PatientID, 64));
        cmd.Parameters.AddWithValue("pname", Text(ds, DicomTag.PatientName, 100));
        cmd.Parameters.AddWithValue("acc", Text(ds, DicomTag.AccessionNumber, 64));
        cmd.Parameters.AddWithValue("mod", Text(ds, DicomTag.Modality, 16));
        cmd.Parameters.AddWithValue("desc", FirstNonEmpty(Text(ds, DicomTag.StudyDescription, 100), Text(ds, DicomTag.SeriesDescription, 100)));
        cmd.Parameters.AddWithValue("study", Text(ds, DicomTag.StudyInstanceUID, 64));
        cmd.Parameters.AddWithValue("date", FirstNonEmpty(Text(ds, DicomTag.AcquisitionDate, 8), Text(ds, DicomTag.ContentDate, 8), Text(ds, DicomTag.StudyDate, 8)));
        cmd.Parameters.AddWithValue("time", FirstNonEmpty(Text(ds, DicomTag.AcquisitionTime, 16), Text(ds, DicomTag.ContentTime, 16), Text(ds, DicomTag.StudyTime, 16)));
        cmd.Parameters.AddWithValue("frames", ds.GetSingleValueOrDefault(DicomTag.NumberOfFrames, 1));
        var added = await cmd.ExecuteNonQueryAsync(ct) > 0;
        await using var seen = new NpgsqlCommand("UPDATE devices SET last_received_at=now(),last_saved_at=now() WHERE id=@device", db);
        seen.Parameters.AddWithValue("device", DeviceId);
        await seen.ExecuteNonQueryAsync(ct);
        return added;
    }

    private static string FirstNonEmpty(params string[] values) => values.FirstOrDefault(v => v.Length > 0) ?? "";

    public static string SafeFileName(string value) =>
        new(value.Select(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' ? c : '_').ToArray());

    /// <summary>One association from the machine: checks who calls, accepts pictures and the C-ECHO "test connection".</summary>
    public sealed class StoreScp(INetworkStream stream, Encoding fallbackEncoding, ILogger log, DicomServiceDependencies dependencies)
        : DicomService(stream, fallbackEncoding, log, dependencies), IDicomServiceProvider, IDicomCStoreProvider, IDicomCEchoProvider
    {
        private Context State => (Context)UserState;

        public Task OnReceiveAssociationRequestAsync(DicomAssociation association)
        {
            var settings = State.Settings;
            var expected = AeTitleOf(settings);
            if (!string.Equals(association.CalledAE?.Trim(), expected, StringComparison.OrdinalIgnoreCase))
            {
                GatewayDiagnostics.Write("Warning", DeviceId, "DICOM", "AE_TITLE_REJECTED", "A DICOM send was refused: wrong AE Title.",
                    $"The machine called \"{association.CalledAE}\"; this gateway is \"{expected}\".", $"On the machine, set the storage server AE Title to {expected}.");
                return SendAssociationRejectAsync(DicomRejectResult.Permanent, DicomRejectSource.ServiceUser, DicomRejectReason.CalledAENotRecognized);
            }
            if (!IPAddress.TryParse(association.RemoteHost, out var remote) || !remote.MapToIPv4().Equals(IPAddress.Parse(settings.DeviceAddress)))
            {
                GatewayDiagnostics.Write("Warning", DeviceId, "DICOM", "PEER_REJECTED", "A DICOM send was refused: unexpected machine IP.",
                    $"Received from {association.RemoteHost}; configured {settings.DeviceAddress}.", "Correct the machine IP in this device's Connection settings.");
                return SendAssociationRejectAsync(DicomRejectResult.Permanent, DicomRejectSource.ServiceUser, DicomRejectReason.CallingAENotRecognized);
            }
            foreach (var pc in association.PresentationContexts)
            {
                if (pc.AbstractSyntax == DicomUID.Verification) pc.AcceptTransferSyntaxes(AcceptedSyntaxes);
                else if (pc.AbstractSyntax.StorageCategory != DicomStorageCategory.None) pc.AcceptTransferSyntaxes(AcceptedSyntaxes);
            }
            return SendAssociationAcceptAsync(association);
        }

        public Task OnReceiveAssociationReleaseRequestAsync() => SendAssociationReleaseResponseAsync();

        public void OnReceiveAbort(DicomAbortSource source, DicomAbortReason reason) { }

        public void OnConnectionClosed(Exception exception) { }

        public async Task<DicomCStoreResponse> OnCStoreRequestAsync(DicomCStoreRequest request)
        {
            try
            {
                var added = await QueueAsync(State.Config, request.File, Association?.CallingAE ?? "", CancellationToken.None);
                var ds = request.Dataset;
                var who = $"{ds.GetSingleValueOrDefault(DicomTag.PatientName, "").Replace('^', ' ').Trim()} (ID {ds.GetSingleValueOrDefault(DicomTag.PatientID, "-")})";
                State.Received(who, added ? "Queued for HPM." : "Already received earlier.");
                if (added)
                    GatewayDiagnostics.Write("Info", DeviceId, "DICOM", "PICTURE_RECEIVED", "Picture received from the machine.",
                        $"{ds.GetSingleValueOrDefault(DicomTag.Modality, "")} {who}", "");
                return new DicomCStoreResponse(request, DicomStatus.Success);
            }
            catch (Exception error)
            {
                GatewayDiagnostics.Error(DeviceId, "DICOM", "PICTURE_NOT_SAVED", error, "Check free disk space and the PostgreSQL service; then send the picture again from the machine.");
                return new DicomCStoreResponse(request, DicomStatus.ProcessingFailure);
            }
        }

        public Task OnCStoreRequestExceptionAsync(string tempFileName, Exception e)
        {
            GatewayDiagnostics.Error(DeviceId, "DICOM", "PICTURE_RECEIVE_FAILED", e, "Send the picture again from the machine.");
            return Task.CompletedTask;
        }

        public Task<DicomCEchoResponse> OnCEchoRequestAsync(DicomCEchoRequest request) =>
            Task.FromResult(new DicomCEchoResponse(request, DicomStatus.Success));
    }
}
