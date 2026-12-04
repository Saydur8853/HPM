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
        var parsed = deviceId == DeviceId ? AstmParser.Parse(raw) : deviceId == "BC760" ? MindrayAstmParser.Parse(raw) : Hl7Parser.Parse(raw, deviceId);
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
                    INSERT INTO results(message_id,device_id,sample_id,test_code,result_value,unit,reference_range,flag,completed_at_raw,record_index,test_name,source_status)
                    VALUES (@message,@device,@sample,@test,@value,@unit,@range,@flag,@completed,@index,@testname,@sourcestatus)
                    """, db, tx);
                result.Parameters.AddWithValue("message", (long)id);
                result.Parameters.AddWithValue("device", deviceId);
                result.Parameters.AddWithValue("sample", r.SampleId);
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

    public async Task<DataTable> QueryAsync(string sql, string? deviceId = null)
    {
        await using var db = new NpgsqlConnection(config.ConnectionString);
        await db.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, db);
        if (deviceId != null) cmd.Parameters.AddWithValue("device", deviceId);
        await using var reader = await cmd.ExecuteReaderAsync();
        var table = new DataTable(); table.Load(reader); return table;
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
        INSERT INTO gateway_schema(version) VALUES(2) ON CONFLICT DO NOTHING;
        CREATE INDEX IF NOT EXISTS results_sample_idx ON results(sample_id,device_id);
        INSERT INTO gateway_schema(version) VALUES(1) ON CONFLICT DO NOTHING;
        """;
}
