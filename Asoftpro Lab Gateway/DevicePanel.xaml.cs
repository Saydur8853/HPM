using System.Data;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Asoftpro.LabGateway;

public partial class DevicePanel : UserControl
{
    private readonly HistoryBrowseState resultsState = new(), messagesState = new();
    private DataTable? resultsTable, messagesTable;
    private bool ready, applyingRows, synchronizing, loading;
    private bool queuingForHpm;
    private string? loadError;
    private readonly Func<long, string, Task<bool>>? queueForHpm;
    public LabDevice Device { get; }
    public HistoryKind Kind => HistoryTabs.SelectedIndex == 1 ? HistoryKind.Messages : HistoryKind.Results;
    public HistoryBrowseState BrowseState => Kind == HistoryKind.Results ? resultsState : messagesState;
    public event EventHandler? ConnectionRequested;
    public event EventHandler? DataRequested;
    public DevicePanel(LabDevice device, Func<long, string, Task<bool>>? queueForHpm = null)
    {
        this.queueForHpm = queueForHpm;
        InitializeComponent(); Device = device; DeviceName.Text = device.Name;
        QueueForHpmPanel.Visibility = queueForHpm == null ? Visibility.Collapsed : Visibility.Visible;
        ConfigureButton.Visibility = device.DriverAvailable ? Visibility.Visible : Visibility.Collapsed;
        SetStatus(device.DriverAvailable ? "Not configured" : "Driver not configured");
        ClearData(); ready = true; UpdatePaging();
    }
    /// <summary>Raised when the colour changes, so the window can colour this device's tab dot.</summary>
    public event EventHandler<Light>? LightChanged;
    public Light CurrentLight { get; private set; } = Light.Grey;
    public sealed record RowView(string Label, string Value, System.Windows.Media.Brush Brush);

    /// <summary>A plain status without checks: used before the first refresh and when the database cannot be read.</summary>
    public void SetStatus(string status, string? detail = null) =>
        SetIndicator(new DeviceIndicator(status is "Not configured" or "Driver not configured" ? Light.Grey : Light.Amber, status, [], detail ?? ""));

    public void SetIndicator(DeviceIndicator indicator)
    {
        StatusDot.Fill = Theme.Brush(StatusIndicator.Hex(indicator.Light));
        StatusHeadline.Text = indicator.Headline;
        StatusHeadline.Foreground = Theme.Brush(indicator.Light switch
        { Light.Green => "#13814A", Light.Amber => "#9A6500", Light.Red => "#B42F2F", _ => "#3D5166" });
        StatusRows.ItemsSource = indicator.Rows.Select(r => new RowView(r.Label, r.Value, Theme.Brush(r.Light switch
        { Light.Green => "#13814A", Light.Amber => "#9A6500", Light.Red => "#B42F2F", _ => "#6B7C8F" }))).ToList();
        StatusRows.Visibility = indicator.Rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ActionText.Text = indicator.Action.Length > 0 ? "What to do: " + indicator.Action : "";
        ActionBox.Visibility = indicator.Action.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ActionBox.Background = Theme.Brush(indicator.Light == Light.Red ? "#FDECEC" : indicator.Light == Light.Grey ? "#EEF2F6" : "#FFF6E0");
        ActionBox.BorderBrush = Theme.Brush(indicator.Light == Light.Red ? "#D43C3C" : indicator.Light == Light.Grey ? "#9AA7B4" : "#E89B00");
        if (indicator.Light != CurrentLight) { CurrentLight = indicator.Light; LightChanged?.Invoke(this, indicator.Light); }
    }
    public void SetConnectionEditorOpen(bool open) => ConfigureButton.IsEnabled = !open;
    public void SetLoading(bool value, string? error = null)
    { loading = value; loadError = error; UpdatePaging(); }
    public bool Accept(HistoryKind kind, HistoryPage page, int revision)
    {
        var state = kind == HistoryKind.Results ? resultsState : messagesState;
        if (!state.Accept(page, revision)) return false;
        applyingRows = true;
        try
        {
            var grid = kind == HistoryKind.Results ? ResultsGrid : MessagesGrid;
            var table = HistoryTable.Update(kind == HistoryKind.Results ? resultsTable : messagesTable, page.Rows);
            if (kind == HistoryKind.Results) resultsTable = table; else messagesTable = table;
            if (!ReferenceEquals(grid.ItemsSource, table.DefaultView)) grid.ItemsSource = table.DefaultView;
            if (kind == HistoryKind.Messages && MessagesGrid.SelectedItem is not DataRowView) RawPayload.Clear();
        }
        finally { applyingRows = false; }
        loadError = null; UpdatePaging(); return true;
    }
    public void ClearData()
    {
        applyingRows = true;
        try
        {
            resultsTable = new DataTable(); foreach (var column in new[] { "ID", "Sample", "Test", "Result", "Unit", "Reference range", "Flag", "Status", "Received" }) resultsTable.Columns.Add(column);
            messagesTable = new DataTable(); foreach (var column in new[] { "ID", "Received", "Status", "Detail", "payload" }) messagesTable.Columns.Add(column);
            ResultsGrid.ItemsSource = resultsTable.DefaultView; MessagesGrid.ItemsSource = messagesTable.DefaultView; RawPayload.Clear();
        }
        finally { applyingRows = false; }
    }
    private void UpdatePaging()
    {
        if (!ready) return;
        synchronizing = true; LiveUpdates.IsChecked = BrowseState.Live; synchronizing = false;
        PreviousButton.IsEnabled = !loading && BrowseState.Request.Page > 0;
        NextButton.IsEnabled = !loading && BrowseState.Request.Page + 1L < BrowseState.PageCount;
        PageSummary.Text = loading ? "Loading…" : loadError ?? $"{(BrowseState.Live ? "Live" : "Paused")} · Page {BrowseState.Request.Page + 1} of {BrowseState.PageCount} · {BrowseState.Total:N0} records";
    }
    private void RequestData() { loadError = null; UpdatePaging(); DataRequested?.Invoke(this, EventArgs.Empty); }
    private void ApplyFilter()
    {
        try
        {
            if ((!string.IsNullOrWhiteSpace(FromDate.Text) && !FromDate.SelectedDate.HasValue)
                || (!string.IsNullOrWhiteSpace(ToDate.Text) && !ToDate.SelectedDate.HasValue))
                throw new ArgumentException("Select valid From and To dates.");
            var filter = new HistoryFilter(SearchBox.Text.Trim(), FromDate.SelectedDate, ToDate.SelectedDate);
            filter.Validate(); resultsState.Filter(filter); messagesState.Filter(filter); FilterError.Text = "";
            RequestData();
        }
        catch (ArgumentException error) { FilterError.Text = error.Message; }
    }
    private void ApplyFilter_Click(object sender, RoutedEventArgs e) => ApplyFilter();
    private void Filter_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) { ApplyFilter(); e.Handled = true; } }
    private void ClearFilter_Click(object sender, RoutedEventArgs e)
    { SearchBox.Clear(); FromDate.SelectedDate = null; ToDate.SelectedDate = null; ApplyFilter(); }
    private void Previous_Click(object sender, RoutedEventArgs e) { BrowseState.Move(-1); RequestData(); }
    private void Next_Click(object sender, RoutedEventArgs e) { BrowseState.Move(1); RequestData(); }
    private void Latest_Click(object sender, RoutedEventArgs e) { BrowseState.Latest(); RequestData(); }
    private void Live_Changed(object sender, RoutedEventArgs e)
    {
        if (!ready || synchronizing) return;
        BrowseState.SetLive(LiveUpdates.IsChecked == true); UpdatePaging();
        if (BrowseState.Live) RequestData();
    }
    private void History_Changed(object sender, SelectionChangedEventArgs e)
    { if (ready && ReferenceEquals(e.Source, HistoryTabs)) RequestData(); }
    private void HistoryRow_Selected(object sender, SelectionChangedEventArgs e)
    {
        if (!ready || applyingRows || e.AddedItems.Count == 0) return;
        BrowseState.SetLive(false); UpdatePaging();
    }
    private void Configure_Click(object sender, RoutedEventArgs e) => ConnectionRequested?.Invoke(this, EventArgs.Empty);
    private void Messages_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var payload = MessagesGrid.SelectedItem is DataRowView row ? row["payload"].ToString() ?? "" : "";
        if (RawPayload.Text != payload) RawPayload.Text = payload;
        if (!applyingRows && !queuingForHpm)
        {
            ConfirmedTubeBarcode.Clear();
            QueueForHpmStatus.Text = "";
        }
        QueueForHpmButton.IsEnabled = !queuingForHpm && MessagesGrid.SelectedItem is DataRowView selected && Equals(selected["Status"], "Received");
        HistoryRow_Selected(sender, e);
    }
    private async void QueueForHpm_Click(object sender, RoutedEventArgs e)
    {
        if (queueForHpm == null || MessagesGrid.SelectedItem is not DataRowView row || row["ID"] is not long messageId) return;
        queuingForHpm = true;
        QueueForHpmButton.IsEnabled = MessagesGrid.IsEnabled = ConfirmedTubeBarcode.IsEnabled = false;
        try
        {
            var queued = await queueForHpm(messageId, ConfirmedTubeBarcode.Text.Trim());
            QueueForHpmStatus.Text = queued
                ? "Queued for HPM Sync. Open Results and click Latest to see the HPM match ID."
                : "This result already has a delivery for that tube barcode. Check Results and HPM Sync.";
        }
        catch (Exception error) { QueueForHpmStatus.Text = SafeError.Describe(error); }
        finally
        {
            queuingForHpm = false;
            MessagesGrid.IsEnabled = ConfirmedTubeBarcode.IsEnabled = true;
            QueueForHpmButton.IsEnabled = MessagesGrid.SelectedItem is DataRowView selected && Equals(selected["Status"], "Received");
        }
    }
    private void Results_AutoGeneratingColumn(object sender, DataGridAutoGeneratingColumnEventArgs e)
    {
        if (e.PropertyName == "ID") e.Cancel = true;
        if (e.PropertyName == "Inp Outp ID") e.Column.Header = "Inp./outp. ID";
    }
    private void Messages_AutoGeneratingColumn(object sender, DataGridAutoGeneratingColumnEventArgs e)
    { if (e.PropertyName == "payload") e.Cancel = true; }
}
