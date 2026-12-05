using System.Diagnostics;
using System.Windows;

namespace Asoftpro.LabGateway;

public partial class SetupWindow : Window
{
    private bool installing;
    private GatewayConfig? saved;
    private PostgresTarget? target;
    private readonly bool preview;
    private string? loadError;
    public SetupWindow(bool preview = false)
    {
        this.preview = preview;
        InitializeComponent(); Theme.Apply(this);
        AppendLog("Ready. Commands and output will appear here during setup.");
        if (!preview && File.Exists(GatewayConfig.ConfigFile))
        {
            try
            {
                saved = GatewayConfig.Load();
                DbName.Text = saved.Database; DbUser.Text = saved.Username;
                DbPassword.Password = DbConfirm.Password = saved.Password;
            }
            catch (Exception error)
            {
                GatewayDiagnostics.Error("Gateway", "Setup", "CONFIG_READ_FAILED", error, "Restore the existing protected Gateway configuration before running setup again.");
                loadError = SafeError.Describe(error);
            }
        }
        Loaded += async (_, _) =>
        {
            if (loadError != null)
            {
                DetectionText.Text = "Your existing gateway configuration could not be read.";
                ProgressText.Text = loadError + " Restore the existing configuration before continuing; setup will not replace it automatically.";
                return;
            }
            if (preview)
            {
                DetectionText.Text = "PostgreSQL will be detected or installed automatically.";
                InstallButton.IsEnabled = true;
                return;
            }
            try
            {
                target = await Task.Run(() => PostgresDiscovery.DiscoverAsync(saved));
                DetectionText.Text = target.Managed
                    ? "PostgreSQL: automatic setup"
                    : "PostgreSQL found";
                AppendLog(target.Managed ? "PostgreSQL will be installed or reused." : "Existing PostgreSQL detected.");
                AdminFields.Visibility = target.Managed ? Visibility.Collapsed : Visibility.Visible;
                AdminUser.Text = target.AdminUser;
                InstallButton.IsEnabled = true;
            }
            catch (Exception e)
            {
                GatewayDiagnostics.Error("Gateway", "Setup", "DATABASE_DISCOVERY_FAILED", e, "Check the PostgreSQL Windows service and local database port.");
                ProgressText.Text = SafeError.Describe(e); AppendLog(ProgressText.Text);
            }
        };
        Closing += (_, e) =>
        {
            if (installing) { e.Cancel = true; ProgressText.Text = "Setup is running. Please wait for it to finish."; }
        };
    }

    private async void Install_Click(object sender, RoutedEventArgs e)
    {
        if (preview || target == null) return;
        try
        {
            if (DbPassword.Password != DbConfirm.Password) throw new ArgumentException("The passwords do not match.");
            var config = saved == null ? new GatewayConfig() : System.Text.Json.JsonSerializer.Deserialize<GatewayConfig>(System.Text.Json.JsonSerializer.Serialize(saved))!;
            config.Database = DbName.Text.Trim(); config.Username = DbUser.Text.Trim(); config.Password = DbPassword.Password;
            config.DatabasePort = target.Port;
            config.Validate();
            if (!target.Managed && string.IsNullOrEmpty(AdminPassword.Password))
                throw new ArgumentException("Enter the existing PostgreSQL administrator password to create your database.");
            installing = true; Fields.IsEnabled = false; InstallButton.IsEnabled = false; ProgressBar.Visibility = Visibility.Visible;
            var adminUser = AdminUser.Text.Trim(); var adminPassword = AdminPassword.Password;
            AppendLog("Starting installation…");
            var progress = new Progress<string>(AppendLog);
            await Task.Run(() => WindowsInstaller.InstallAsync(config, target.Managed, adminUser, adminPassword, progress, target.ServiceName));
            installing = false;
            AppendLog("Installation complete.");
            System.Windows.MessageBox.Show("Setup complete. Open the desktop icon to use Lab Gateway.", "Asoftpro Lab Gateway");
            Process.Start(new ProcessStartInfo(Path.Combine(GatewayConfig.InstallDirectory, "Asoftpro Lab Gateway.exe")) { UseShellExecute = true });
            Close();
        }
        catch (Exception ex)
        {
            GatewayDiagnostics.Error("Gateway", "Setup", "SETUP_FAILED", ex, "Review the setup output in Logs. Check administrator access, PostgreSQL credentials and any locked application files.");
            installing = false; ProgressText.Text = SafeError.Describe(ex);
            AppendLog(ProgressText.Text);
            Fields.IsEnabled = true; InstallButton.IsEnabled = true;
        }
        finally { ProgressBar.Visibility = Visibility.Collapsed; }
    }

    private void AppendLog(string message)
    {
        CommandLog.AppendText($"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}");
        if (CommandLog.Text.Length > 300000) CommandLog.Text = CommandLog.Text[^200000..];
        CommandLog.ScrollToEnd();
    }
}
