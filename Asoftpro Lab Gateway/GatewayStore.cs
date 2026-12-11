using System.Data;
using System.Security.Cryptography;
using System.Text;
using Npgsql;

namespace Asoftpro.LabGateway;

public sealed class GatewayStore(GatewayConfig config, string deviceId = "MAGLUMI800")
{
    public const string DeviceId = "MAGLUMI800";
    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await using var db = new NpgsqlConnection(config.ConnectionString);
        await db.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(Schema, db);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task SaveMessageAsync(string raw, CancellationToken ct)
    {
        var parsed = deviceId == DeviceId ? AstmParser.Parse(raw) : deviceId == "BC760" ? MindrayAstmParser.Parse(raw, config.GetDevice(deviceId).UseInpOutpTubeBarcode)
            : deviceId == "BS240" ? Bs240Session.Parse(raw) : Hl7Parser.Parse(raw, deviceId);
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
        if (id != null)
        {
            foreach (var r in parsed.Results)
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
        update.Parameters.AddWithValue("detail", id == null ? "Duplicate transmission acknowledged; no duplicate results created." : parsed.Detail);
        update.Parameters.AddWithValue("device", deviceId);
        await update.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
        if (parsed.Status is "Rejected" or "Unsupported" or "Query")
            GatewayDiagnostics.Write("Warning", deviceId, "Parser", "MESSAGE_REVIEW", "Received message requires review.", parsed.Detail,
                "Open this device's Messages tab for the original message. Check protocol, sample ID and test mapping; order downloads are not supported.");
        else if (id != null)
            GatewayDiagnostics.Write("Info", deviceId, "Results", "MESSAGE_SAVED", "Analyzer message saved.",
                $"Status: {parsed.Status}; result rows: {parsed.Results.Count}.", "Open the device Results or Messages tab. Capture does not mean clinical approval.");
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
        await using var cmd = new NpgsqlCommand("UPDATE devices SET connection_status=@status,detail=@detail,connected=@connected,heartbeat_at=now() WHERE id=@id", db);
        cmd.Parameters.AddWithValue("status", status); cmd.Parameters.AddWithValue("detail", detail);
        cmd.Parameters.AddWithValue("connected", connected); cmd.Parameters.AddWithValue("id", deviceId);
        await cmd.ExecuteNonQueryAsync(ct);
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
        """;
}
