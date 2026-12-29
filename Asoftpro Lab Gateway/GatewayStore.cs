using System.Data;
using System.Security.Cryptography;
using System.Text;
using Npgsql;

namespace Asoftpro.LabGateway;

public sealed class GatewayStore(GatewayConfig config, string deviceId = "MAGLUMI800")
{
    public GatewayConfig Config => config;
    public const string DeviceId = "MAGLUMI800";
    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await using var db = new NpgsqlConnection(config.ConnectionString);
        await db.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(Schema, db);
        await cmd.ExecuteNonQueryAsync(ct);
        await RecoverBc760HistoryAsync(db, ct);
    }

    private static async Task RecoverBc760HistoryAsync(NpgsqlConnection db, CancellationToken ct)
    {
        await using var tx = await db.BeginTransactionAsync(ct);
        await using var migration = new NpgsqlCommand("INSERT INTO gateway_schema(version) VALUES(5) ON CONFLICT DO NOTHING", db, tx);
        if (await migration.ExecuteNonQueryAsync(ct) == 0) return;

        await using var select = new NpgsqlCommand("""
            SELECT m.id,m.payload FROM raw_messages m
            WHERE m.device_id='BC760' AND m.id>@after AND EXISTS (
                SELECT 1 FROM results r WHERE r.message_id=m.id AND r.device_id='BC760' AND r.inp_outp_id='')
            ORDER BY m.id LIMIT 50
            """, db, tx);
        var after = select.Parameters.AddWithValue("after", 0L);
        await using var update = new NpgsqlCommand("""
            UPDATE results r SET inp_outp_id=p.inp_outp_id
            FROM unnest(@indexes,@samples,@codes,@ids) AS p(record_index,sample_id,test_code,inp_outp_id)
            WHERE r.message_id=@message AND r.device_id='BC760' AND r.inp_outp_id=''
              AND r.record_index=p.record_index AND r.sample_id=p.sample_id AND r.test_code=p.test_code
            """, db, tx);
        var messageId = update.Parameters.AddWithValue("message", 0L);
        var indexes = update.Parameters.AddWithValue("indexes", Array.Empty<int>());
        var samples = update.Parameters.AddWithValue("samples", Array.Empty<string>());
        var codes = update.Parameters.AddWithValue("codes", Array.Empty<string>());
        var ids = update.Parameters.AddWithValue("ids", Array.Empty<string>());
        while (true)
        {
            var batch = new List<(long Id, string Payload)>();
            await using (var rows = await select.ExecuteReaderAsync(ct))
                while (await rows.ReadAsync(ct)) batch.Add((rows.GetInt64(0), rows.GetString(1)));
            if (batch.Count == 0) break;

            foreach (var message in batch)
            {
                var results = MindrayAstmParser.Parse(message.Payload).Results.Where(result => result.InpOutpId.Length > 0).ToArray();
                if (results.Length == 0) continue;
                messageId.Value = message.Id;
                indexes.Value = results.Select(result => result.RecordIndex).ToArray();
                samples.Value = results.Select(result => result.SampleId).ToArray();
                codes.Value = results.Select(result => result.TestCode).ToArray();
                ids.Value = results.Select(result => result.InpOutpId).ToArray();
                await update.ExecuteNonQueryAsync(ct);
            }
            after.Value = batch[^1].Id;
        }
        await tx.CommitAsync(ct);
    }

    public async Task SaveMessageAsync(string raw, CancellationToken ct) => await SaveMessageAsync(raw, null, ct);

    public async Task<bool> QueueSavedBc760ForHpmAsync(long messageId, string tubeBarcode, CancellationToken ct)
    {
        if (deviceId != "BC760" || !Hpm.LabIntegration.LabSampleCode.IsTubeBarcode(tubeBarcode))
            throw new ArgumentException("Scan or enter the complete HPM tube barcode from the specimen label.");
        string raw;
        await using (var db = new NpgsqlConnection(config.ConnectionString))
        {
            await db.OpenAsync(ct);
            await using var select = new NpgsqlCommand("SELECT payload FROM raw_messages WHERE id=@id AND device_id='BC760' AND parse_status='Received'", db);
            select.Parameters.AddWithValue("id", messageId);
            raw = await select.ExecuteScalarAsync(ct) as string
                ?? throw new InvalidOperationException("Select a saved BC-760 result message.");
        }
        return await SaveMessageAsync(raw, tubeBarcode, ct);
    }

    private async Task<bool> SaveMessageAsync(string raw, string? confirmedTube, CancellationToken ct)
    {
        var parsed = deviceId == DeviceId ? AstmParser.Parse(raw) : deviceId == "BC760" ? MindrayAstmParser.Parse(raw, confirmedTube != null || config.GetDevice(deviceId).UseInpOutpTubeBarcode)
            : deviceId == "BS240" ? Bs240Session.Parse(raw) : Hl7Parser.Parse(raw, deviceId);
        if (confirmedTube != null && (parsed.Results.Count == 0 || parsed.Results.Any(r => (r.HpmSampleId ?? r.SampleId) != confirmedTube)))
            throw new InvalidOperationException("The scanned barcode must match the tube barcode (Sample ID or Inp./outp. ID) of all results in this message.");
        var hash = Convert.ToHexString(SHA256.HashData((deviceId == DeviceId ? Encoding.Latin1 : Encoding.UTF8).GetBytes(raw)));
        await using var db = new NpgsqlConnection(config.ConnectionString);
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await using var insert = new NpgsqlCommand("""
            INSERT INTO raw_messages(device_id,fingerprint,payload,parse_status,detail)
            VALUES (@device,@hash,@raw,@status,@detail)
            ON CONFLICT(device_id,fingerprint) DO NOTHING RETURNING id
            """, db, tx);
        insert.Parameters.AddWithValue("device", deviceId);
        insert.Parameters.AddWithValue("hash", hash);
        insert.Parameters.AddWithValue("raw", raw);
        insert.Parameters.AddWithValue("status", parsed.Status);
        insert.Parameters.AddWithValue("detail", parsed.Detail);
        var id = await insert.ExecuteScalarAsync(ct);
        var resultsToSave = parsed.Results;
        var detail = parsed.Detail;
        if (id == null && deviceId == "BC760" && parsed.Results.Any(r => r.HpmSampleId != null && r.HpmSampleId != r.SampleId))
        {
            // Keep previously queued event payloads immutable. A verified barcode-mode replay gets its own event IDs.
            await using var original = new NpgsqlCommand("""
                SELECT r.record_index FROM results r JOIN raw_messages m ON m.id=r.message_id
                WHERE m.device_id=@device AND m.fingerprint=@hash AND r.hpm_sample_id IS NULL
                """, db, tx);
            original.Parameters.AddWithValue("device", deviceId);
            original.Parameters.AddWithValue("hash", hash);
            var originalIndexes = new HashSet<int>();
            await using (var rows = await original.ExecuteReaderAsync(ct))
                while (await rows.ReadAsync(ct)) originalIndexes.Add(rows.GetInt32(0));
            resultsToSave = parsed.Results.Where(r => r.HpmSampleId != null && r.HpmSampleId != r.SampleId
                && originalIndexes.Contains(r.RecordIndex)).ToArray();
            if (resultsToSave.Count > 0)
            {
                detail = "BC-760 transmission received again using Inp./outp. ID for HPM matching. Original results retained.";
                insert.Parameters["hash"].Value = hash + ":bc760-inp-outp";
                insert.Parameters["detail"].Value = detail;
                id = await insert.ExecuteScalarAsync(ct);
            }
        }
        if (id != null)
        {
            foreach (var r in resultsToSave)
            {
                await using var result = new NpgsqlCommand("""
                    INSERT INTO results(message_id,device_id,sample_id,inp_outp_id,hpm_sample_id,test_code,result_value,unit,reference_range,flag,completed_at_raw,record_index,test_name,source_status)
                    VALUES (@message,@device,@sample,@inpOutp,@hpmSample,@test,@value,@unit,@range,@flag,@completed,@index,@testname,@sourcestatus)
                    """, db, tx);
                result.Parameters.AddWithValue("message", (long)id);
                result.Parameters.AddWithValue("device", deviceId);
                result.Parameters.AddWithValue("sample", r.SampleId);
                result.Parameters.AddWithValue("inpOutp", r.InpOutpId);
                result.Parameters.AddWithValue("hpmSample", NpgsqlTypes.NpgsqlDbType.Text, (object?)r.HpmSampleId ?? DBNull.Value);
                result.Parameters.AddWithValue("test", r.TestCode);
                result.Parameters.AddWithValue("value", r.Value);
                result.Parameters.AddWithValue("unit", r.Unit);
                result.Parameters.AddWithValue("range", r.ReferenceRange);
                result.Parameters.AddWithValue("flag", r.Flag);
                result.Parameters.AddWithValue("completed", r.CompletedAt);
                result.Parameters.AddWithValue("index", r.RecordIndex);
                result.Parameters.AddWithValue("testname", r.TestName);
                result.Parameters.AddWithValue("sourcestatus", r.SourceStatus);
                await result.ExecuteNonQueryAsync(ct);
            }
        }
        await using var update = new NpgsqlCommand("""
            UPDATE devices SET last_received_at=now(),last_saved_at=CASE WHEN @hasresults THEN now() ELSE last_saved_at END,
            detail=@detail WHERE id=@device
            """, db, tx);
        update.Parameters.AddWithValue("hasresults", parsed.Results.Count > 0);
        update.Parameters.AddWithValue("detail", id == null ? "Duplicate transmission acknowledged; no duplicate results created." : detail);
        update.Parameters.AddWithValue("device", deviceId);
        await update.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
        if (parsed.Status is "Rejected" or "Unsupported")
            GatewayDiagnostics.Write("Warning", deviceId, "Parser", "MESSAGE_REVIEW", "Received message requires review.", parsed.Detail,
                "Open this device's Messages tab for the original message. Check protocol, sample ID and test mapping.");
        else if (parsed.Status == "Query" && deviceId is not (DeviceId or OrderCodes.Bs240))
            GatewayDiagnostics.Write("Warning", deviceId, "Parser", "MESSAGE_REVIEW", "The analyzer asked for orders; order download is only for MAGLUMI 800 and BS-240.", parsed.Detail,
                "Turn off order download (host query) on this analyzer.");
        else if (id != null)
            GatewayDiagnostics.Write("Info", deviceId, "Results", "MESSAGE_SAVED", "Analyzer message saved.",
                $"Status: {parsed.Status}; result rows: {resultsToSave.Count}.", "Open the device Results or Messages tab. Capture does not mean clinical approval.");
        return id != null;
    }

    /// <summary>Replaces this analyzer's kept worklist with HPM's latest one.</summary>
    public async Task ReplaceOrderCacheAsync(IReadOnlyList<(string SampleId, List<string> Assays)> items, CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(config.ConnectionString);
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await using (var clear = new NpgsqlCommand("DELETE FROM order_cache WHERE device_id=@device", db, tx))
        { clear.Parameters.AddWithValue("device", deviceId); await clear.ExecuteNonQueryAsync(ct); }
        foreach (var (sample, assays) in items.DistinctBy(i => i.SampleId))
        {
            await using var add = new NpgsqlCommand("INSERT INTO order_cache(device_id,sample_id,assays) VALUES(@device,@sample,@assays)", db, tx);
            add.Parameters.AddWithValue("device", deviceId); add.Parameters.AddWithValue("sample", sample);
            add.Parameters.AddWithValue("assays", string.Join('\n', assays));
            await add.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);
    }

    /// <summary>The kept worklist entry for a tube, if it is at most a day old.</summary>
    public async Task<(List<string> Assays, DateTime RefreshedAt)?> CachedOrderAsync(string sampleId, CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(config.ConnectionString);
        await db.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("SELECT assays,refreshed_at FROM order_cache WHERE device_id=@device AND sample_id=@sample AND refreshed_at>now()-interval '1 day'", db);
        cmd.Parameters.AddWithValue("device", deviceId); cmd.Parameters.AddWithValue("sample", sampleId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return null;
        var assays = r.GetString(0).Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();
        return assays.Count == 0 ? null : (assays, DateTime.SpecifyKind(r.GetDateTime(1), DateTimeKind.Utc));
    }

    /// <summary>Keeps each order query and what the analyzer was told, for the Orders log.</summary>
    public async Task SaveOrderQueryAsync(string sampleId, string specimen, OrderLookupResult lookup, IReadOnlyList<string> sent, string outcome, CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(config.ConnectionString);
        await db.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO order_queries(device_id,sample_id,specimen,status,assays,source,outcome,detail)
            VALUES(@device,@sample,@specimen,@status,@assays,@source,@outcome,@detail)
            """, db);
        cmd.Parameters.AddWithValue("device", deviceId); cmd.Parameters.AddWithValue("sample", sampleId);
        cmd.Parameters.AddWithValue("specimen", specimen); cmd.Parameters.AddWithValue("status", lookup.Answer?.Status ?? "No answer");
        cmd.Parameters.AddWithValue("assays", string.Join(", ", sent)); cmd.Parameters.AddWithValue("source", lookup.Source);
        cmd.Parameters.AddWithValue("outcome", outcome); cmd.Parameters.AddWithValue("detail", lookup.Detail);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task StageFrameAsync(byte[] frame, CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(config.ConnectionString);
        await db.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("INSERT INTO frame_receipts(device_id,payload) VALUES(@device,@payload)", db);
        cmd.Parameters.AddWithValue("device", deviceId); cmd.Parameters.AddWithValue("payload", frame);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task StatusAsync(string status, string detail, bool connected, CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(config.ConnectionString);
        await db.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            UPDATE devices SET connection_status=@status,detail=@detail,connected=@connected,heartbeat_at=now(),
              connected_since=CASE WHEN @connected THEN COALESCE(connected_since,now()) END WHERE id=@id
            """, db);
        cmd.Parameters.AddWithValue("status", status); cmd.Parameters.AddWithValue("detail", detail);
        cmd.Parameters.AddWithValue("connected", connected); cmd.Parameters.AddWithValue("id", deviceId);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>The link history the receiver keeps: when it was lost, the last outage and whether it keeps dropping.</summary>
    public async Task SaveLinkAsync(LinkTracker link, CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(config.ConnectionString);
        await db.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            UPDATE devices SET disconnected_at=@lost,last_outage_from=@from,last_outage_to=@to,flapping_until=@flap,flap_count=@count WHERE id=@id
            """, db);
        static object Db(DateTimeOffset? at) => at is { } v ? v.UtcDateTime : DBNull.Value;
        cmd.Parameters.AddWithValue("lost", NpgsqlTypes.NpgsqlDbType.TimestampTz, Db(link.DisconnectedAt));
        cmd.Parameters.AddWithValue("from", NpgsqlTypes.NpgsqlDbType.TimestampTz, Db(link.LastOutageFrom));
        cmd.Parameters.AddWithValue("to", NpgsqlTypes.NpgsqlDbType.TimestampTz, Db(link.LastOutageTo));
        cmd.Parameters.AddWithValue("flap", NpgsqlTypes.NpgsqlDbType.TimestampTz, Db(link.FlappingUntil));
        cmd.Parameters.AddWithValue("count", link.FlapCount);
        cmd.Parameters.AddWithValue("id", deviceId);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>The service's latest self-check, kept so the portal can show it without pinging or probing itself.</summary>
    public async Task SaveHealthSnapshotAsync(string json, CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(config.ConnectionString);
        await db.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO health_snapshot(id,report,updated_at) VALUES(1,@report,now())
            ON CONFLICT(id) DO UPDATE SET report=excluded.report,updated_at=excluded.updated_at
            """, db);
        cmd.Parameters.AddWithValue("report", json);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<string?> ReadHealthSnapshotAsync(CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(config.ConnectionString);
        await db.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("SELECT report FROM health_snapshot WHERE id=1", db);
        return await cmd.ExecuteScalarAsync(ct) as string;
    }

    public async Task<DataTable> QueryAsync(string sql, string? deviceId = null, CancellationToken ct = default)
    {
        await using var db = new NpgsqlConnection(config.ConnectionString);
        await db.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(sql, db);
        if (deviceId != null) cmd.Parameters.AddWithValue("device", deviceId);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var table = new DataTable(); table.Load(reader); return table;
    }

    public async Task<HistoryPage> ReadHistoryAsync(string device, HistoryKind kind, HistoryRequest request, CancellationToken ct = default)
    {
        await using var db = new NpgsqlConnection(config.ConnectionString);
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        static NpgsqlCommand Command(HistorySql query, NpgsqlConnection db, NpgsqlTransaction tx)
        {
            var command = new NpgsqlCommand(query.Text, db, tx);
            foreach (var parameter in query.Parameters) command.Parameters.AddWithValue(parameter.Key, parameter.Value);
            return command;
        }
        long max, total;
        await using (var count = Command(HistoryQuery.Build(kind, device, request, count: true), db, tx))
        await using (var reader = await count.ExecuteReaderAsync(ct))
        {
            await reader.ReadAsync(ct); max = reader.GetInt64(0); total = reader.GetInt64(1);
        }
        var page = (int)Math.Min(request.Page, Math.Min(int.MaxValue, Math.Max(0, (total - 1) / HistoryRequest.PageSize)));
        var anchor = request.Anchor ?? max;
        await using var rows = Command(HistoryQuery.Build(kind, device, request with { Page = page, Anchor = anchor }, count: false), db, tx);
        await using var results = await rows.ExecuteReaderAsync(ct);
        var table = new DataTable(); table.Load(results);
        // Match the DatePicker's local-day boundaries to the clock shown in the grid.
        table.Columns["Received"]!.ReadOnly = false;
        foreach (DataRow row in table.Rows)
            if (row["Received"] is DateTime received)
                row["Received"] = DateTime.SpecifyKind(received, DateTimeKind.Utc).ToLocalTime();
        await results.DisposeAsync();
        await tx.CommitAsync(ct);
        return new(table, total, page, anchor);
    }

    private const string Schema = """
        CREATE TABLE IF NOT EXISTS gateway_schema(version integer PRIMARY KEY, applied_at timestamptz NOT NULL DEFAULT now());
        CREATE TABLE IF NOT EXISTS devices(
          id text PRIMARY KEY, name text NOT NULL, enabled boolean NOT NULL DEFAULT false,
          connection_status text NOT NULL DEFAULT 'Not configured', connected boolean NOT NULL DEFAULT false,
          heartbeat_at timestamptz, last_received_at timestamptz, last_saved_at timestamptz, detail text NOT NULL DEFAULT '');
        INSERT INTO devices(id,name,enabled) VALUES
          ('MAGLUMI800','MAGLUMI 800 — CLIA',true),('ST200','ST-200 Aqua — Electrolyte',false),
          ('FINECARE','Wondfo Finecare Plus — Immunofluorescence',false),('BW200','Mindray BW-200 — Urine',false),
          ('BS240','Mindray BS-240 — Biochemistry',false),('BC760','Mindray BC-760 — Hematology',false)
          ON CONFLICT(id) DO NOTHING;
        UPDATE devices SET enabled=true WHERE id IN ('BS240','BC760');
        ALTER TABLE devices ADD COLUMN IF NOT EXISTS connected_since timestamptz;
        ALTER TABLE devices ADD COLUMN IF NOT EXISTS disconnected_at timestamptz;
        ALTER TABLE devices ADD COLUMN IF NOT EXISTS last_outage_from timestamptz;
        ALTER TABLE devices ADD COLUMN IF NOT EXISTS last_outage_to timestamptz;
        ALTER TABLE devices ADD COLUMN IF NOT EXISTS flapping_until timestamptz;
        ALTER TABLE devices ADD COLUMN IF NOT EXISTS flap_count integer NOT NULL DEFAULT 0;
        CREATE TABLE IF NOT EXISTS health_snapshot(id integer PRIMARY KEY CHECK(id=1),report text NOT NULL,updated_at timestamptz NOT NULL);
        CREATE TABLE IF NOT EXISTS raw_messages(
          id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY, device_id text NOT NULL REFERENCES devices(id),
          fingerprint text NOT NULL, payload text NOT NULL, parse_status text NOT NULL, detail text NOT NULL,
          received_at timestamptz NOT NULL DEFAULT now(), UNIQUE(device_id,fingerprint));
        CREATE TABLE IF NOT EXISTS frame_receipts(
          id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,device_id text NOT NULL REFERENCES devices(id),
          payload bytea NOT NULL,received_at timestamptz NOT NULL DEFAULT now());
        CREATE TABLE IF NOT EXISTS results(
          id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY, message_id bigint NOT NULL REFERENCES raw_messages(id),
          device_id text NOT NULL REFERENCES devices(id),sample_id text NOT NULL,test_code text NOT NULL,
          result_value text NOT NULL,unit text NOT NULL,reference_range text NOT NULL,flag text NOT NULL,
          completed_at_raw text NOT NULL,record_index integer NOT NULL,
          status text NOT NULL DEFAULT 'Pending matching',received_at timestamptz NOT NULL DEFAULT now(),
          UNIQUE(message_id,record_index));
        ALTER TABLE results ADD COLUMN IF NOT EXISTS test_name text NOT NULL DEFAULT '';
        ALTER TABLE results ADD COLUMN IF NOT EXISTS source_status text NOT NULL DEFAULT '';
        ALTER TABLE results ADD COLUMN IF NOT EXISTS inp_outp_id text NOT NULL DEFAULT '';
        ALTER TABLE results ADD COLUMN IF NOT EXISTS hpm_sample_id text;
        ALTER TABLE results ADD COLUMN IF NOT EXISTS sync_event_id uuid NOT NULL DEFAULT gen_random_uuid();
        ALTER TABLE results ADD COLUMN IF NOT EXISTS hpm_sent_at timestamptz;
        ALTER TABLE results ADD COLUMN IF NOT EXISTS sync_blocked boolean NOT NULL DEFAULT false;
        ALTER TABLE results ADD COLUMN IF NOT EXISTS sync_attempts integer NOT NULL DEFAULT 0;
        ALTER TABLE results ADD COLUMN IF NOT EXISTS sync_next_at timestamptz NOT NULL DEFAULT now();
        ALTER TABLE results ADD COLUMN IF NOT EXISTS sync_detail text NOT NULL DEFAULT '';
        CREATE UNIQUE INDEX IF NOT EXISTS results_sync_event_idx ON results(sync_event_id);
        CREATE INDEX IF NOT EXISTS results_sync_pending_idx ON results(sync_next_at,id) WHERE hpm_sent_at IS NULL AND NOT sync_blocked;
        CREATE TABLE IF NOT EXISTS hpm_sync_binding(id integer PRIMARY KEY CHECK(id=1),gateway_id uuid NOT NULL,endpoint text NOT NULL);
        CREATE TABLE IF NOT EXISTS hpm_sync_state(id integer PRIMARY KEY CHECK(id=1),detail text NOT NULL,updated_at timestamptz NOT NULL);
        CREATE TABLE IF NOT EXISTS order_cache(
          device_id text NOT NULL REFERENCES devices(id),sample_id text NOT NULL,assays text NOT NULL,
          refreshed_at timestamptz NOT NULL DEFAULT now(),PRIMARY KEY(device_id,sample_id));
        CREATE TABLE IF NOT EXISTS order_queries(
          id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,device_id text NOT NULL REFERENCES devices(id),
          sample_id text NOT NULL,specimen text NOT NULL,status text NOT NULL,assays text NOT NULL,source text NOT NULL,
          outcome text NOT NULL,detail text NOT NULL,asked_at timestamptz NOT NULL DEFAULT now());
        CREATE INDEX IF NOT EXISTS order_queries_device_idx ON order_queries(device_id,id DESC);
        -- Earlier collection builds assigned F to every BC-760 result without a transmitted status.
        -- Remove that assumption when upgrading; raw messages remain available for review.
        UPDATE results SET source_status='' WHERE device_id='BC760' AND NOT EXISTS(SELECT 1 FROM gateway_schema WHERE version=4);
        INSERT INTO gateway_schema(version) VALUES(4) ON CONFLICT DO NOTHING;
        INSERT INTO gateway_schema(version) VALUES(2) ON CONFLICT DO NOTHING;
        CREATE INDEX IF NOT EXISTS results_sample_idx ON results(sample_id,device_id);
        CREATE INDEX IF NOT EXISTS results_device_history_idx ON results(device_id,id DESC);
        CREATE INDEX IF NOT EXISTS messages_device_history_idx ON raw_messages(device_id,id DESC);
        INSERT INTO gateway_schema(version) VALUES(3) ON CONFLICT DO NOTHING;
        INSERT INTO gateway_schema(version) VALUES(1) ON CONFLICT DO NOTHING;
        INSERT INTO devices(id,name,enabled) VALUES('USG','Ultrasound — DICOM',true) ON CONFLICT(id) DO NOTHING;
        CREATE TABLE IF NOT EXISTS dicom_images(
          id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY, device_id text NOT NULL REFERENCES devices(id),
          sop_instance_uid text NOT NULL UNIQUE, file_path text NOT NULL, calling_ae text NOT NULL DEFAULT '',
          patient_id text NOT NULL DEFAULT '', patient_name text NOT NULL DEFAULT '', accession text NOT NULL DEFAULT '',
          modality text NOT NULL DEFAULT '', study_description text NOT NULL DEFAULT '', study_uid text NOT NULL DEFAULT '',
          study_date text NOT NULL DEFAULT '', study_time text NOT NULL DEFAULT '', frames integer NOT NULL DEFAULT 1,
          received_at timestamptz NOT NULL DEFAULT now(), status text NOT NULL DEFAULT 'Pending upload',
          sync_event_id uuid NOT NULL DEFAULT gen_random_uuid() UNIQUE, hpm_sent_at timestamptz,
          sync_blocked boolean NOT NULL DEFAULT false, sync_attempts integer NOT NULL DEFAULT 0,
          sync_next_at timestamptz NOT NULL DEFAULT now(), sync_detail text NOT NULL DEFAULT '',
          file_removed boolean NOT NULL DEFAULT false);
        CREATE INDEX IF NOT EXISTS dicom_images_pending_idx ON dicom_images(sync_next_at,id) WHERE hpm_sent_at IS NULL AND NOT sync_blocked;
        INSERT INTO gateway_schema(version) VALUES(6) ON CONFLICT DO NOTHING;
        """;
}
