using System.Data;
using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace Asoftpro.LabGateway;

public partial class MainWindow : Window
{
    private GatewayConfig config;
    private readonly GatewayStore store;
    private readonly Dictionary<string, DevicePanel> panels = [];
    private readonly Dictionary<string, System.Windows.Shapes.Ellipse> tabDots = [];
    private readonly System.Windows.Shapes.Ellipse syncDot;
    private readonly HashSet<string> alerted = [];
    private DataTable? connectionTable;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(5) };
    private readonly Forms.NotifyIcon tray;
    private readonly EventWaitHandle openSignal = new(false, EventResetMode.AutoReset, @"Local\AsoftproLabGateway.OpenPortal");
    private readonly RegisteredWaitHandle openRegistration;
    private readonly bool preview;
    private readonly CancellationTokenSource lifetime = new();
    private bool refreshing, refreshPending, editingConnection, exiting, loaded;

    public MainWindow(GatewayConfig config, bool startInTray = false, bool preview = false)
    {
        InitializeComponent(); Theme.Apply(this); this.config = config; store = new(config); this.preview = preview;
        var version = typeof(MainWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
            ?? typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "unknown";
        VersionText.Text = $"Version {version}";
        foreach (var device in DeviceCatalog.All)
        {
            var panel = new DevicePanel(device, !preview && device.Id == "BC760"
                ? (id, tubeBarcode) => new GatewayStore(this.config, device.Id).QueueSavedBc760ForHpmAsync(id, tubeBarcode, lifetime.Token)
                : null);
            panel.ConnectionRequested += (_, _) => OpenConnectionSettings(device.Id);
            panel.DataRequested += async (_, _) => { if (loaded) await RefreshAsync(); };
            panels.Add(device.Id, panel);
            var (header, dot) = TabHeader(device.TabName, panel.CurrentLight);
            tabDots[device.Id] = dot;
            panel.LightChanged += (_, light) => dot.Fill = Theme.Brush(StatusIndicator.Hex(light));
            DeviceTabs.Items.Add(new TabItem { Header = header, Content = panel, Tag = device.Id });
        }
        (SyncTab.Header, syncDot) = TabHeader("HPM Sync", Light.Grey);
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
        timer.Tick += async (_, _) => await RefreshAsync(automatic: true);
        Loaded += async (_, _) =>
        {
            loaded = true;
            if (preview) { ShowPreview(); return; }
            try { await store.InitializeAsync(lifetime.Token); }
            catch (Exception error)
            {
                GatewayDiagnostics.Error("Gateway", "Portal", "DATABASE_INIT_FAILED", error, "Check PostgreSQL service and saved database credentials. The Logs tab remains available.");
                ErrorText.Text = SafeError.Describe(error);
            }
            if (startInTray) Hide();
            await RefreshAsync(); timer.Start();
        };
        Closing += (_, e) => { if (!exiting && !preview) { e.Cancel = true; Hide(); } };
        Closed += (_, _) => { lifetime.Cancel(); timer.Stop(); tray.Dispose(); openRegistration.Unregister(null); openSignal.Dispose(); };
    }

    private static (StackPanel Header, System.Windows.Shapes.Ellipse Dot) TabHeader(string text, Light light)
    {
        var dot = new System.Windows.Shapes.Ellipse { Width = 10, Height = 10, Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center,
            Fill = Theme.Brush(StatusIndicator.Hex(light)), Stroke = Theme.Brush("#FFFFFF"), StrokeThickness = 1 };
        var header = new StackPanel { Orientation = Orientation.Horizontal };
        header.Children.Add(dot); header.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        System.Windows.Automation.AutomationProperties.SetName(header, text);
        return (header, dot);
    }

    /// <summary>One tray notification when an analyzer goes wrong, and one when it is connected again.</summary>
    private void Notify(LabDevice device, DeviceIndicator indicator)
    {
        if (indicator.Alert && alerted.Add(device.Id))
            tray.ShowBalloonTip(15000, $"{device.TabName}: needs attention", Clip(indicator.Headline + (indicator.Action.Length > 0 ? " — " + indicator.Action : "")), Forms.ToolTipIcon.Warning);
        else if (!indicator.Alert && alerted.Remove(device.Id) && indicator.Light == Light.Green)
            tray.ShowBalloonTip(8000, $"{device.TabName}: connected again", Clip(indicator.Action.Length > 0 ? indicator.Action : indicator.Headline), Forms.ToolTipIcon.Info);
        static string Clip(string text) => text.Length <= 250 ? text : text[..249] + "…";
    }

    private static DateTimeOffset? Utc(object value) => value is DateTime at ? new DateTimeOffset(DateTime.SpecifyKind(at, DateTimeKind.Utc)) : null;

    public void SelectDevice(string id)
    {
        foreach (TabItem tab in DeviceTabs.Items)
            if (Equals(tab.Tag, id)) { DeviceTabs.SelectedItem = tab; return; }
    }
    public void SelectLogs() { DeviceTabs.SelectedItem = LogsTab; if (preview) LogsPanel.ShowPreview(); }
    private void OpenPortal() { Show(); WindowState = WindowState.Normal; Activate(); }
    private async Task RefreshAsync(bool automatic = false)
    {
        if (preview || exiting) return;
        if (refreshing) { if (!automatic) refreshPending = true; return; }
        refreshing = true;
        try
        {
            do
            {
                refreshPending = false;
                await RefreshOnceAsync(automatic);
                automatic = false;
            } while (refreshPending && !exiting && !lifetime.IsCancellationRequested);
        }
        finally { refreshing = false; }
    }
    private async Task RefreshOnceAsync(bool automatic)
    {
        // Refresh local logs before touching PostgreSQL so diagnostics still work during an outage.
        if (DeviceTabs.SelectedItem == LogsTab) await LogsPanel.RefreshAsync();
        var databaseReached = false;
        DevicePanel? loadingPanel = null;
        string? historyError = null;
        try
        {
            var devices = await store.QueryAsync("""
                SELECT id AS "ID",name AS "Device",CASE WHEN NOT enabled THEN 'Driver not configured'
                WHEN heartbeat_at IS NULL OR heartbeat_at < now()-interval '20 seconds' THEN 'Receiver offline'
                ELSE connection_status END AS "Status",last_received_at AS "Last message",last_saved_at AS "Last result",detail AS "Detail",
                connection_status AS "Raw",connected AS "Connected",heartbeat_at AS "Heartbeat",connected_since AS "Since",
                disconnected_at AS "Down",last_outage_from AS "OutFrom",last_outage_to AS "OutTo",flapping_until AS "FlapUntil",flap_count AS "FlapCount",
                ''::text AS "Light",''::text AS "Action"
                FROM devices ORDER BY name
                """, ct: lifetime.Token);
            databaseReached = true;
            var health = StatusIndicator.ParseHealth(await store.ReadHealthSnapshotAsync(lifetime.Token));
            var now = DateTimeOffset.UtcNow;
            var (syncLight, _, _) = StatusIndicator.SyncFresh(health, now);
            syncDot.Fill = Theme.Brush(StatusIndicator.Hex(syncLight));
            if (ReferenceEquals(DeviceTabs.SelectedItem, SyncTab))
            {
                var sync = await store.QueryAsync("""
                    SELECT (SELECT count(*) FROM results WHERE hpm_sent_at IS NULL AND NOT sync_blocked) AS pending,
                      (SELECT count(*) FROM results WHERE hpm_sent_at IS NOT NULL) AS sent,
                      (SELECT count(*) FROM results WHERE sync_blocked) AS blocked,
                      (SELECT detail FROM hpm_sync_state WHERE id=1) AS detail,
                      (SELECT updated_at FROM hpm_sync_state WHERE id=1) AS updated
                    """, ct: lifetime.Token);
                var row = sync.Rows[0];
                SyncStatusText.Text = (config.HpmSync.Enabled ? "Enabled: " + config.HpmSync.BaseUrl : "Sync disabled. Configure HPM Sync to send results.")
                    + $"\nPending: {row["pending"]} · Sent to inbox: {row["sent"]} · Needs review: {row["blocked"]}\n{row["detail"]}\nLast worker update (UTC): {row["updated"]}";
                SyncReviewGrid.ItemsSource = (await store.QueryAsync("SELECT sample_id AS sample,test_code AS test,sync_detail AS detail FROM results WHERE sync_blocked ORDER BY id DESC LIMIT 50", ct: lifetime.Token)).DefaultView;
            }
            ConnectionStatusTable.ApplyConfiguration(devices, config);
            foreach (DataColumn column in devices.Columns) column.ReadOnly = false;
            foreach (DataRow row in devices.Rows)
            {
                var id = row["ID"].ToString()!;
                var device = DeviceCatalog.All.FirstOrDefault(d => d.Id == id);
                if (device is null) continue;
                var state = new DeviceRowState(row["Raw"].ToString()!, row["Connected"] is true, Utc(row["Heartbeat"]), Utc(row["Since"]),
                    Utc(row["Last message"]), Utc(row["Last result"]), row["Detail"].ToString() ?? "",
                    Utc(row["Down"]), Utc(row["OutFrom"]), Utc(row["OutTo"]), Utc(row["FlapUntil"]), row["FlapCount"] is int flaps ? flaps : 0);
                var indicator = StatusIndicator.ForDevice(device, config.GetDevice(id), state, health, now);
                if (panels.TryGetValue(id, out var panel)) panel.SetIndicator(indicator);
                Notify(device, indicator);
                row["Status"] = indicator.Headline; row["Light"] = StatusIndicator.Hex(indicator.Light); row["Action"] = indicator.Action;
                // The database gives UTC; people read local time.
                foreach (var column in new[] { "Last message", "Last result" })
                    if (row[column] is DateTime at) row[column] = DateTime.SpecifyKind(at, DateTimeKind.Utc).ToLocalTime();
            }
            connectionTable = HistoryTable.Update(connectionTable, devices);
            if (!ReferenceEquals(ConnectionsGrid.ItemsSource, connectionTable.DefaultView)) ConnectionsGrid.ItemsSource = connectionTable.DefaultView;
            if (DeviceTabs.SelectedItem is TabItem { Content: DevicePanel selected } && (!automatic || selected.BrowseState.Live))
            {
                loadingPanel = selected;
                var kind = selected.Kind;
                var state = selected.BrowseState;
                var revision = state.Revision;
                var request = state.Capture(automatic);
                selected.SetLoading(true);
                var page = await store.ReadHistoryAsync(selected.Device.Id, kind, request, lifetime.Token);
                selected.Accept(kind, page, revision);
            }
            DatabaseState.Text = "Database: connected"; DatabaseState.Foreground = Theme.Brush("#087F8C");
            FooterText.Text = $"Updated {DateTime.Now:HH:mm:ss}"; ErrorText.Text = "";
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error)
        {
            GatewayDiagnostics.Error("Gateway", "Portal", "REFRESH_FAILED", error, "Check PostgreSQL and the receiver service. Earlier rows may be outdated; use Logs to inspect the failure.");
            var databaseFailure = !databaseReached || error is Npgsql.NpgsqlException;
            DatabaseState.Text = databaseFailure ? "Database: unavailable" : "Database: connected";
            DatabaseState.Foreground = Theme.Brush(databaseFailure ? "#B44040" : "#087F8C");
            ConnectionsGrid.ItemsSource = null;
            foreach (var panel in panels.Values)
            {
                panel.SetLoading(false, "Refresh failed • previous rows may be outdated");
                panel.SetStatus(panel.Device.DriverAvailable ? (config.GetDevice(panel.Device.Id).Enabled ? "Unknown: the gateway database cannot be read" : "Not configured") : "Driver not configured");
            }
            syncDot.Fill = Theme.Brush(StatusIndicator.Hex(Light.Grey));
            ErrorText.Text = SafeError.Describe(error); FooterText.Text = "";
            historyError = "Refresh failed • previous rows may be outdated";
        }
        finally { loadingPanel?.SetLoading(false, historyError); }
    }
    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAsync();
    private async void SyncSettings_Click(object sender, RoutedEventArgs e)
    {
        if (preview || editingConnection) return;
        editingConnection = true;
        try
        {
            using var editor = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--hpm-sync --portal-open") { UseShellExecute = true, Verb = "runas" })
                ?? throw new InvalidOperationException("HPM Sync settings could not be opened.");
            await editor.WaitForExitAsync(lifetime.Token);
            if (exiting) return;
            config = GatewayConfig.Load(); OpenPortal(); await RefreshAsync();
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (System.ComponentModel.Win32Exception error) when (error.NativeErrorCode == 1223) { ErrorText.Text = "HPM Sync settings were cancelled."; }
        catch (Exception error)
        {
            GatewayDiagnostics.Error("Gateway", "Settings", "SYNC_EDITOR_FAILED", error, "Check administrator access and HPM Sync settings.");
            ErrorText.Text = SafeError.Describe(error);
        }
        finally { editingConnection = false; }
    }
    private async void OpenConnectionSettings(string deviceId)
    {
        if (preview || editingConnection) return;
        editingConnection = true;
        foreach (var panel in panels.Values) panel.SetConnectionEditorOpen(true);
        try
        {
            using var editor = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--connections " + deviceId + " --portal-open") { UseShellExecute = true, Verb = "runas" })
                ?? throw new InvalidOperationException("The connection window could not be opened.");
            await editor.WaitForExitAsync(lifetime.Token);
            if (exiting) return;
            config = GatewayConfig.Load();
            OpenPortal();
            await RefreshAsync();
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (System.ComponentModel.Win32Exception error) when (error.NativeErrorCode == 1223)
        { ErrorText.Text = "Connection setup was cancelled. The gateway is still open."; }
        catch (Exception error)
        {
            GatewayDiagnostics.Error(deviceId, "Settings", "CONNECTION_EDITOR_FAILED", error, "Check administrator access and retry Connection settings.");
            ErrorText.Text = SafeError.Describe(error);
        }
        finally
        {
            editingConnection = false;
            foreach (var panel in panels.Values) panel.SetConnectionEditorOpen(false);
        }
    }
    private void ShowPreview()
    {
        DatabaseState.Text = "Database: not configured"; FooterText.Text = "Preview with sample status";
        // Sample status so every colour can be seen without analyzers: MAGLUMI connected without data,
        // BS-240 receiving, BC-760 switched off, HPM refusing the token.
        var now = DateTimeOffset.UtcNow;
        var sample = new Dictionary<string, (DeviceConnection Settings, DeviceRowState State, bool? Reachable)>
        {
            ["MAGLUMI800"] = (new() { BindAddress = "192.168.10.5", DeviceAddress = "192.168.10.3", Port = 2001 },
                new("TCP connected", true, now, now.AddMinutes(-12), now.AddDays(-2), now.AddDays(-2), ""), null),
            ["BS240"] = (new() { BindAddress = "192.168.10.5", DeviceAddress = "192.168.10.2", Port = 7118 },
                new("Connected", true, now, now.AddMinutes(-25), now.AddMinutes(-4), now.AddMinutes(-4), "", null, now.AddMinutes(-41), now.AddMinutes(-25)), null),
            ["BC760"] = (new() { BindAddress = "192.168.10.5", DeviceAddress = "192.168.10.4", Port = 5001 },
                new("Listening", false, now, null, now.AddHours(-20), now.AddHours(-20), "", now.AddMinutes(-9)), false),
        };
        var health = new Hpm.LabIntegration.GatewayHealthReport { GeneratedAt = now, Sync = { Enabled = true, Pending = 3 } };
        health.Checks.Add(new() { Key = "network:192.168.10.5", Detail = "Set on Ethernet, which is up." });
        health.Checks.Add(new() { Key = "sync" });
        health.Checks.Add(new() { Key = "hpm", Status = Hpm.LabIntegration.GatewayHealthStatus.Error, Detail = "HPM refused the Gateway ID or token (HTTP 401).",
            Action = "Copy the Gateway ID and token again from HPM Lab Gateway Setup into the HPM Sync tab." });
        foreach (var (id, item) in sample) health.Devices.Add(new() { DeviceId = id, Reachable = item.Reachable });
        syncDot.Fill = Theme.Brush(StatusIndicator.Hex(StatusIndicator.Sync(health).Light));
        var table = new DataTable(); foreach (var column in new[] { "Light", "Device", "Status", "Last message", "Last result", "Action" }) table.Columns.Add(column);
        foreach (var device in DeviceCatalog.All)
        {
            var indicator = sample.TryGetValue(device.Id, out var item)
                ? StatusIndicator.ForDevice(device, item.Settings, item.State, health, now)
                : StatusIndicator.ForDevice(device, new DeviceConnection(), null, health, now);
            panels[device.Id].SetIndicator(indicator);
            table.Rows.Add(StatusIndicator.Hex(indicator.Light), device.Name, indicator.Headline,
                item.State?.LastReceivedAt?.ToLocalTime().ToString("dd MMM HH:mm") ?? "—", item.State?.LastSavedAt?.ToLocalTime().ToString("dd MMM HH:mm") ?? "—", indicator.Action);
        }
        ConnectionsGrid.ItemsSource = table.DefaultView;
    }
}
