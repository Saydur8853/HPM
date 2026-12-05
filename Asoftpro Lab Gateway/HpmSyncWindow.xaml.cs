using System.Diagnostics;
using System.Windows;

namespace Asoftpro.LabGateway;

public partial class HpmSyncWindow : Window
{
    private readonly GatewayConfig config;
    private bool saving;
    private readonly bool preview;
    public HpmSyncWindow(bool portalAlreadyOpen = false, bool preview = false)
    {
        this.preview = preview;
        InitializeComponent(); Theme.Apply(this); config = preview ? new() : GatewayConfig.Load();
        SyncEnabled.IsChecked = config.HpmSync.Enabled; BaseUrl.Text = config.HpmSync.BaseUrl;
        GatewayId.Text = config.HpmSync.GatewayId == Guid.Empty ? "" : config.HpmSync.GatewayId.ToString(); ApiToken.Password = config.HpmSync.ApiToken;
        Closing += (_, e) => { if (saving) e.Cancel = true; };
        Closed += (_, _) =>
        {
            if (preview || portalAlreadyOpen) return;
            try { Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true }); } catch { }
        };
    }
    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (preview) return;
        try
        {
            var settings = new HpmSyncSettings
            {
                Enabled = SyncEnabled.IsChecked == true, BaseUrl = BaseUrl.Text.Trim().TrimEnd('/'),
                GatewayId = Guid.TryParse(GatewayId.Text.Trim(), out var id) ? id : Guid.Empty, ApiToken = ApiToken.Password.Trim()
            };
            settings.Validate();
            // Check binding before restarting the receiver or changing protected settings.
            var store = new GatewayStore(config); await store.InitializeAsync();
            var binding = await store.QueryAsync("SELECT gateway_id,endpoint FROM hpm_sync_binding WHERE id=1");
            if (settings.Enabled && binding.Rows.Count != 0 && ((Guid)binding.Rows[0][0] != settings.GatewayId || (string)binding.Rows[0][1] != settings.Endpoint.AbsoluteUri))
                throw new ArgumentException("This database is bound to another HPM ID or URL. Restore the original destination; use a new database for another hospital.");
            config.HpmSync = settings;
            saving = true; SaveButton.IsEnabled = false; CancelButton.IsEnabled = false; Fields.IsEnabled = false;
            StatusText.Text = "Saving protected settings and restarting the receiver…";
            await Task.Run(() => WindowsInstaller.ConfigureDeviceAsync(config));
            GatewayDiagnostics.Write("Info", "Gateway", "Settings", "SYNC_SETTINGS_SAVED", "HPM Sync settings applied.");
            saving = false; Close();
        }
        catch (Exception error)
        {
            GatewayDiagnostics.Error("Gateway", "Settings", "SYNC_SETTINGS_FAILED", error, "Check HPM URL, Gateway ID, token and destination binding. Existing results are retained.");
            saving = false; SaveButton.IsEnabled = true; CancelButton.IsEnabled = true; Fields.IsEnabled = true;
            StatusText.Text = SafeError.Describe(error);
        }
    }
    private void Cancel_Click(object sender, RoutedEventArgs e) => Close();
}
