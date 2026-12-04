using System.Data;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace Asoftpro.LabGateway;

public partial class MainWindow : Window
{
    private readonly GatewayConfig config;
    private readonly GatewayStore store;
    private readonly Dictionary<string, DevicePanel> panels = [];
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(5) };
    private readonly Forms.NotifyIcon tray;
    private readonly EventWaitHandle openSignal = new(false, EventResetMode.AutoReset, @"Local\AsoftproLabGateway.OpenPortal");
    private readonly RegisteredWaitHandle openRegistration;
    private readonly bool preview;
    private bool refreshing, exiting, loaded;

    public MainWindow(GatewayConfig config, bool startInTray = false, bool preview = false)
    {
        InitializeComponent(); Theme.Apply(this); this.config = config; store = new(config); this.preview = preview;
        foreach (var device in DeviceCatalog.All)
        {
            var panel = new DevicePanel(device);
            panel.ConnectionRequested += (_, _) => OpenConnectionSettings(device.Id);
            panels.Add(device.Id, panel);
            DeviceTabs.Items.Add(new TabItem { Header = device.TabName, Content = panel, Tag = device.Id });
        }
        DeviceTabs.SelectionChanged += async (_, e) =>
        { if (loaded && ReferenceEquals(e.Source, DeviceTabs)) await RefreshAsync(); };
        openRegistration = ThreadPool.RegisterWaitForSingleObject(openSignal, (_, _) => Dispatcher.BeginInvoke(OpenPortal), null, Timeout.Infinite, false);
        tray = new Forms.NotifyIcon
        {
            Text = "Asoftpro Lab Gateway", Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? System.Drawing.SystemIcons.Application,
            Visible = !preview
        };
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Open", null, (_, _) => Dispatcher.Invoke(OpenPortal));
        menu.Items.Add("Exit portal", null, (_, _) => Dispatcher.Invoke(() => { exiting = true; Close(); }));
        tray.ContextMenuStrip = menu; tray.DoubleClick += (_, _) => Dispatcher.Invoke(OpenPortal);
        timer.Tick += async (_, _) => await RefreshAsync();
        Loaded += async (_, _) =>
        {
            loaded = true;
            if (preview) { ShowPreview(); return; }
            if (startInTray) Hide();
            await RefreshAsync(); timer.Start();
        };
        Closing += (_, e) => { if (!exiting && !preview) { e.Cancel = true; Hide(); } };
        Closed += (_, _) => { timer.Stop(); tray.Dispose(); openRegistration.Unregister(null); openSignal.Dispose(); };
    }

    public void SelectDevice(string id)
    {
        foreach (TabItem tab in DeviceTabs.Items)
            if (Equals(tab.Tag, id)) { DeviceTabs.SelectedItem = tab; return; }
    }
    private void OpenPortal() { Show(); WindowState = WindowState.Normal; Activate(); }
    private async Task RefreshAsync()
    {
        if (refreshing || preview) return;
        refreshing = true;
        var databaseReached = false;
        try
        {
            var devices = await store.QueryAsync("""
                SELECT id AS "ID",name AS "Device",CASE WHEN NOT enabled THEN 'Driver not configured'
                WHEN heartbeat_at IS NULL OR heartbeat_at < now()-interval '20 seconds' THEN 'Receiver offline'
                ELSE connection_status END AS "Status",last_received_at AS "Last message",last_saved_at AS "Last result",detail AS "Detail"
                FROM devices ORDER BY name
                """);
            databaseReached = true;
            ConnectionStatusTable.ApplyConfiguration(devices, config);
            foreach (DataRow row in devices.Rows)
            {
                var id = row["ID"].ToString()!;
                if (panels.TryGetValue(id, out var panel)) panel.SetStatus(row["Status"].ToString()!, row["Detail"].ToString());
            }
            ConnectionsGrid.ItemsSource = devices.DefaultView;
            if (DeviceTabs.SelectedItem is TabItem { Content: DevicePanel selected })
            {
                var results = await store.QueryAsync("""
                    SELECT sample_id AS "Sample",test_code AS "Test code",test_name AS "Test",source_status AS "Device status",result_value AS "Result",unit AS "Unit",reference_range AS "Reference range",
                    flag AS "Flag",completed_at_raw AS "Analyzer time",status AS "Status",received_at AS "Received"
                    FROM results WHERE device_id=@device ORDER BY id DESC LIMIT 500
                    """, selected.Device.Id);
                var messages = await store.QueryAsync("""
                    SELECT id AS "ID",received_at AS "Received",parse_status AS "Status",detail AS "Detail",payload
                    FROM raw_messages WHERE device_id=@device ORDER BY id DESC LIMIT 200
                    """, selected.Device.Id);
                selected.SetData(results, messages);
            }
            DatabaseState.Text = "Database: connected"; DatabaseState.Foreground = Theme.Brush("#087F8C");
            FooterText.Text = $"Updated {DateTime.Now:HH:mm:ss}"; ErrorText.Text = "";
        }
        catch (Exception error)
        {
            var databaseFailure = !databaseReached || error is Npgsql.NpgsqlException;
            DatabaseState.Text = databaseFailure ? "Database: unavailable" : "Database: connected";
            DatabaseState.Foreground = Theme.Brush(databaseFailure ? "#B44040" : "#087F8C");
            ConnectionsGrid.ItemsSource = null;
            foreach (var panel in panels.Values)
            {
                panel.ClearData();
                panel.SetStatus(panel.Device.DriverAvailable ? (config.GetDevice(panel.Device.Id).Enabled ? "Unknown" : "Not configured") : "Driver not configured");
            }
            ErrorText.Text = SafeError.Describe(error); FooterText.Text = "";
        }
        finally { refreshing = false; }
    }
    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAsync();
    private void OpenConnectionSettings(string deviceId)
    {
        if (preview) return;
        try
        {
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--connections " + deviceId) { UseShellExecute = true, Verb = "runas" });
            exiting = true; Close();
        }
        catch { ErrorText.Text = "Administrator permission is required to change the connection."; }
    }
    private void ShowPreview()
    {
        DatabaseState.Text = "Database: not configured"; FooterText.Text = "Preview";
        var table = new DataTable(); foreach (var column in new[] { "Device", "Status", "Last message", "Last result" }) table.Columns.Add(column);
        foreach (var device in DeviceCatalog.All)
            table.Rows.Add(device.Name, device.DriverAvailable ? "Not configured" : "Driver not configured", "—", "—");
        ConnectionsGrid.ItemsSource = table.DefaultView;
    }
}
