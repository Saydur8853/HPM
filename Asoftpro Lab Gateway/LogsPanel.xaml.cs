using System.Windows;
using System.Windows.Controls;

namespace Asoftpro.LabGateway;

public partial class LogsPanel : UserControl
{
    private bool reading, preview;
    private string device = "All", level = "All", search = "";
    public LogsPanel()
    {
        InitializeComponent();
        SizeChanged += (_, _) => LayoutGrid.MinHeight = ActualWidth < 850 ? 560 : 440;
    }

    public async Task RefreshAsync()
    {
        if (reading || preview) return;
        reading = true;
        try
        {
            var log = GatewayDiagnostics.Current ?? new GatewayLog(GatewayDiagnostics.DirectoryPath);
            var selected = LogGrid.SelectedItem as GatewayLogEntry;
            var entries = await Task.Run(() => log.ReadLatest(device, level, search));
            LogGrid.ItemsSource = entries;
            if (selected != null) LogGrid.SelectedItem = entries.FirstOrDefault(e => e == selected);
            LogStatus.Text = $"{entries.Count} entries (latest 500 matches). Auto-refresh every 5 seconds. Repeated identical events are limited to once per minute.\nLogs: {log.DirectoryPath} | Retention: 30 days, up to 64 MB."
                + (log.LastFailure == null ? "" : "\nLog write failed: " + log.LastFailure);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        { LogStatus.Text = "Cannot read local logs. " + SafeError.Describe(error) + " Check access to " + GatewayDiagnostics.DirectoryPath; }
        finally { reading = false; }
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        device = ((ComboBoxItem)DeviceFilter.SelectedItem).Content.ToString()!;
        level = ((ComboBoxItem)LevelFilter.SelectedItem).Content.ToString()!;
        search = SearchText.Text.Trim();
        await RefreshAsync();
    }
    private void Selection_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (LogGrid.SelectedItem is not GatewayLogEntry row) return;
        DetailsText.Text = $"{row.LocalTime:yyyy-MM-dd HH:mm:ss} | {row.Level} | {row.Device} | {row.Source} | {row.Code}\n\nWhat happened: {row.Message}\nDetails: {row.Detail}\n\nWhat to do: {row.Action}";
    }
    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        try { if (LogGrid.SelectedItem != null) Clipboard.SetText(DetailsText.Text); }
        catch (System.Runtime.InteropServices.ExternalException) { LogStatus.Text = "Clipboard is busy. Select the details text and copy it, or retry."; }
    }
    public void ShowPreview()
    {
        preview = true;
        var row = new GatewayLogEntry(DateTimeOffset.UtcNow, "Warning", "BS240", "Protocol", "FRAME_REJECTED",
            "ASTM frame rejected; NAK sent.", "Invalid ASTM checksum or CR/LF trailer.", "Match protocol/checksum settings to the analyzer, then resend a completed sample.");
        LogGrid.ItemsSource = new[] { row, row with { Time = row.Time.AddMinutes(-3), Level = "Error", Device = "Gateway", Source = "Database", Code = "HEARTBEAT_FAILED", Message = "PostgreSQL is unavailable or authentication failed.", Detail = "Exception: NpgsqlException", Action = "Check the PostgreSQL service and saved database credentials. Local logs remain available." } };
        LogGrid.SelectedItem = row;
        LogStatus.Text = "Preview | Local logs remain readable when PostgreSQL is unavailable. Select a row for details.";
    }
}
