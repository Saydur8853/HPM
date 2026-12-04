using System.Data;
using System.Windows;
using System.Windows.Controls;

namespace Asoftpro.LabGateway;

public partial class DevicePanel : UserControl
{
    public LabDevice Device { get; }
    public event EventHandler? ConnectionRequested;
    public DevicePanel(LabDevice device)
    {
        InitializeComponent(); Device = device; DeviceName.Text = device.Name;
        ConfigureButton.Visibility = device.DriverAvailable ? Visibility.Visible : Visibility.Collapsed;
        SetStatus(device.DriverAvailable ? "Not configured" : "Driver not configured");
        ClearData();
    }
    public void SetStatus(string status, string? detail = null)
    {
        DeviceStatus.Text = status;
        DeviceStatus.ToolTip = detail;
        DeviceStatus.Foreground = Theme.Brush(status == "Connected" ? "#087F8C" : "#5B6D80");
    }
    public void SetData(DataTable results, DataTable messages)
    {
        ResultsGrid.ItemsSource = results.DefaultView;
        var selectedId = (MessagesGrid.SelectedItem as DataRowView)?["ID"];
        MessagesGrid.ItemsSource = messages.DefaultView;
        if (selectedId != null)
            foreach (DataRowView row in messages.DefaultView)
                if (Equals(row["ID"], selectedId)) { MessagesGrid.SelectedItem = row; break; }
    }
    public void ClearData()
    {
        var results = new DataTable(); foreach (var column in new[] { "Sample", "Test", "Result", "Unit", "Reference range", "Flag", "Status", "Received" }) results.Columns.Add(column);
        var messages = new DataTable(); foreach (var column in new[] { "ID", "Received", "Status", "Detail", "payload" }) messages.Columns.Add(column);
        SetData(results, messages); RawPayload.Clear();
    }
    private void Configure_Click(object sender, RoutedEventArgs e) => ConnectionRequested?.Invoke(this, EventArgs.Empty);
    private void Messages_SelectionChanged(object sender, SelectionChangedEventArgs e)
        => RawPayload.Text = MessagesGrid.SelectedItem is DataRowView row ? row["payload"].ToString() : "";
    private void Messages_AutoGeneratingColumn(object sender, DataGridAutoGeneratingColumnEventArgs e)
    { if (e.PropertyName == "payload") e.Cancel = true; }
}
