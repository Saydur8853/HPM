using System.Data;

namespace Asoftpro.LabGateway;

public enum HistoryKind { Results, Messages }
public sealed record HistoryFilter(string Search = "", DateTime? From = null, DateTime? To = null)
{
    public void Validate()
    {
        if (From?.Date > To?.Date) throw new ArgumentException("From date must be on or before To date.");
        if (To?.Date == DateTime.MaxValue.Date) throw new ArgumentException("Choose a To date before 31 December 9999.");
        if (Search.Length > 200) throw new ArgumentException("Search must be at most 200 characters.");
    }
}
public sealed record HistoryRequest(HistoryFilter Filter, int Page = 0, long? Anchor = null)
{
    public const int PageSize = 100;
}
public sealed record HistoryPage(DataTable Rows, long Total, int Page, long Anchor);

// Each tab keeps its own page and snapshot. New incoming messages cannot shift an older page.
public sealed class HistoryBrowseState
{
    public HistoryRequest Request { get; private set; } = new(new());
    public long Total { get; private set; }
    public int Revision { get; private set; }
    public bool Live { get; private set; } = true;
    public long PageCount => Math.Max(1, (Total + HistoryRequest.PageSize - 1) / HistoryRequest.PageSize);
    public void Filter(HistoryFilter filter)
    {
        filter.Validate(); Request = new(filter); Total = 0; Live = false; Revision++;
    }
    public void SetLive(bool value)
    {
        if (Live == value) return;
        Live = value;
        if (value) Request = Request with { Page = 0, Anchor = null };
        Revision++;
    }
    public void Latest()
    {
        Request = Request with { Page = 0, Anchor = null }; Live = true; Revision++;
    }
    public void Move(int direction)
    {
        var page = (int)Math.Clamp((long)Request.Page + Math.Sign(direction), 0, PageCount - 1);
        if (page == Request.Page) return;
        Request = Request with { Page = page }; Live = false; Revision++;
    }
    public HistoryRequest Capture(bool automatic) => automatic && Live ? Request with { Page = 0, Anchor = null } : Request;
    public bool Accept(HistoryPage page, int revision)
    {
        if (revision != Revision) return false;
        Request = Request with { Page = page.Page, Anchor = page.Anchor }; Total = page.Total;
        return true;
    }
}

public sealed record HistorySql(string Text, IReadOnlyDictionary<string, object> Parameters);
public static class HistoryQuery
{
    public static HistorySql Build(HistoryKind kind, string device, HistoryRequest request, bool count)
    {
        request.Filter.Validate();
        if (request.Page < 0 || request.Anchor < 0) throw new ArgumentException("Invalid history page.");
        var table = kind == HistoryKind.Results ? "results" : "raw_messages";
        var mindrayHematology = device == "BC760";
        var conditions = new List<string> { "device_id=@device" };
        var parameters = new Dictionary<string, object> { ["device"] = device };
        if (request.Anchor.HasValue) { conditions.Add("id<=@anchor"); parameters["anchor"] = request.Anchor.Value; }
        if (request.Filter.From.HasValue)
        {
            conditions.Add("received_at>=@from"); parameters["from"] = request.Filter.From.Value.Date.ToUniversalTime();
        }
        if (request.Filter.To.HasValue)
        {
            conditions.Add("received_at<@until"); parameters["until"] = request.Filter.To.Value.Date.AddDays(1).ToUniversalTime();
        }
        if (!string.IsNullOrWhiteSpace(request.Filter.Search))
        {
            var columns = kind == HistoryKind.Results
                ? new[] { "sample_id", "test_code", "test_name", "result_value", "status", "source_status" }
                : new[] { "parse_status", "detail", "payload" };
            if (kind == HistoryKind.Results && mindrayHematology) columns = [.. columns, "inp_outp_id", "hpm_sample_id"];
            conditions.Add("(" + string.Join(" OR ", columns.Select(c => $"{c} ILIKE @search ESCAPE '\\'")) + ")");
            parameters["search"] = "%" + request.Filter.Search.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
        }
        var mindrayColumns = mindrayHematology ? """inp_outp_id AS "Inp Outp ID",COALESCE(hpm_sample_id,sample_id) AS "HPM match ID",""" : "";
        var select = count ? "COALESCE(MAX(id),0), COUNT(*)" : kind == HistoryKind.Results
            ? $"""
                id AS "ID",sample_id AS "Sample",{mindrayColumns}test_code AS "Test code",test_name AS "Test",source_status AS "Device status",result_value AS "Result",unit AS "Unit",reference_range AS "Reference range",flag AS "Flag",completed_at_raw AS "Analyzer time",status AS "Status",received_at AS "Received"
                """
            : """id AS "ID",received_at AS "Received",parse_status AS "Status",detail AS "Detail",payload""";
        var tail = "";
        if (!count)
        {
            tail = " ORDER BY id DESC LIMIT @take OFFSET @skip";
            parameters["take"] = HistoryRequest.PageSize;
            parameters["skip"] = (long)request.Page * HistoryRequest.PageSize;
        }
        return new($"SELECT {select} FROM {table} WHERE {string.Join(" AND ", conditions)}{tail}", parameters);
    }
}

public static class HistoryTable
{
    // Retain the DataView and existing DataRow objects so WPF keeps selection, sorting and scroll.
    public static DataTable Update(DataTable? current, DataTable incoming)
    {
        if (current == null || !current.Columns.Cast<DataColumn>().Select(c => (c.ColumnName, c.DataType))
            .SequenceEqual(incoming.Columns.Cast<DataColumn>().Select(c => (c.ColumnName, c.DataType))))
        {
            current = incoming.Copy();
            foreach (DataColumn column in current.Columns) column.ReadOnly = false;
            if (current.Columns.Contains("ID")) current.PrimaryKey = [current.Columns["ID"]!];
            return current;
        }
        var ids = incoming.Rows.Cast<DataRow>().Select(r => r["ID"]).ToHashSet();
        foreach (var row in current.Rows.Cast<DataRow>().Where(r => !ids.Contains(r["ID"])).ToList()) current.Rows.Remove(row);
        for (var i = 0; i < incoming.Rows.Count; i++)
        {
            var source = incoming.Rows[i];
            var row = current.Rows.Find(source["ID"]);
            if (row == null)
            {
                row = current.NewRow(); row.ItemArray = source.ItemArray;
                current.Rows.InsertAt(row, Math.Min(i, current.Rows.Count));
            }
            else foreach (DataColumn column in current.Columns)
                if (!Equals(row[column.ColumnName], source[column.ColumnName])) row[column.ColumnName] = source[column.ColumnName];
        }
        return current;
    }
}
