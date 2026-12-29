using System.Diagnostics;
using System.Net.Sockets;
using System.Windows;

namespace Asoftpro.LabGateway;

public partial class ConnectionWindow : Window
{
    private readonly GatewayConfig config;
    private readonly bool preview;
    private bool saving;
    private readonly string deviceId;
    public ConnectionWindow(bool preview = false, string deviceId = "MAGLUMI800", bool portalAlreadyOpen = false)
    {
        this.preview = preview;
        this.deviceId = deviceId;
        var device = DeviceCatalog.All.Single(d => d.Id == deviceId && d.DriverAvailable);
        InitializeComponent(); Theme.Apply(this);
        config = preview ? new GatewayConfig() : GatewayConfig.Load();
        var settings = config.GetDevice(deviceId);
        DeviceTitle.Text = device.TabName + " connection";
        BindIp.Text = settings.BindAddress; DeviceIp.Text = settings.DeviceAddress; DevicePort.Text = settings.Port.ToString();
        Framing.SelectedIndex = settings.FrameMode == "StandardChecksum" ? 1 : 0;
        FramingFields.Visibility = deviceId == "MAGLUMI800" ? Visibility.Visible : Visibility.Collapsed;
        Bc760BarcodeFields.Visibility = deviceId == "BC760" ? Visibility.Visible : Visibility.Collapsed;
        AeTitleFields.Visibility = deviceId == DicomReceiver.DeviceId ? Visibility.Visible : Visibility.Collapsed;
        AeTitle.Text = DicomReceiver.AeTitleOf(settings);
        UseInpOutpBarcode.IsChecked = settings.UseInpOutpTubeBarcode;
        Enabled.IsChecked = settings.Enabled;
        if (deviceId == "BS240") DeviceInstructions.Text = "Device: TCP/IP, ASTM 1394 or HL7, Unidirectional. Gateway detects the protocol automatically. Enter this mother PC IP and listener port (7118). Enable Auto Connect, Retry after Disconnect and Send Complete Samples. Resend a completed sample after reconnecting; verify sample IDs, test codes and values against the analyzer.";
        if (deviceId == DicomReceiver.DeviceId) DeviceInstructions.Text = $"Ultrasound / X-ray machine: in its DICOM settings add a Storage (Send/Store) server with this mother PC lab IP, the same port ({DicomReceiver.DefaultPort}) and AE Title ({DicomReceiver.DefaultAeTitle}); press Verify/Echo to test. Enter the machine's IP as Device PC IPv4. Prefer uncompressed sending. On the machine, type the HPM bill number (e.g. B00000123) or the patient PID in Patient ID or Accession Number, so pictures go to the right report by themselves.";
        if (deviceId == "BC760") DeviceInstructions.Text = "Device: Network Connection, ASTM, labXpert 20.0. Leave labXpert as Server unchecked. Enter this mother PC IP and port (5001). Enable Sample Direct Communication; 2-Way LIS/HIS: Not enabled. Disable Auto transmit QC data; leave graphs and histograms off.";
        Adapters.Text = "Available adapters: " + string.Join(" • ", System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses.Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork).Select(a => $"{n.Name}: {a.Address}")));
        Closing += (_, e) => { if (saving) e.Cancel = true; };
        Closed += (_, _) =>
        {
            if (preview || portalAlreadyOpen) return;
            try { Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true }); }
            catch (Exception error) { System.Windows.MessageBox.Show("Open the Gateway desktop icon to return to the portal. " + SafeError.Describe(error), "Asoftpro Lab Gateway"); }
        };
    }
    private void Enabled_Changed(object sender, RoutedEventArgs e)
    { if (ConnectionFields != null) ConnectionFields.IsEnabled = Enabled.IsChecked == true; }
    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (preview) return;
        try
        {
            if (Enabled.IsChecked == true)
            {
                if (string.IsNullOrWhiteSpace(BindIp.Text) || string.IsNullOrWhiteSpace(DeviceIp.Text)) throw new ArgumentException("Enter both PC addresses.");
                if (!int.TryParse(DevicePort.Text, out var port)) throw new ArgumentException("Enter a valid listener port.");
                config.SetDevice(deviceId, new DeviceConnection { BindAddress = BindIp.Text.Trim(), DeviceAddress = DeviceIp.Text.Trim(), Port = port,
                    FrameMode = deviceId == "BC760" || Framing.SelectedIndex == 1 ? "StandardChecksum" : "MaglumiLegacy",
                    UseInpOutpTubeBarcode = deviceId == "BC760" && UseInpOutpBarcode.IsChecked == true,
                    AeTitle = deviceId == DicomReceiver.DeviceId ? AeTitle.Text.Trim().ToUpperInvariant() : "" });
            }
            else config.SetDevice(deviceId, new DeviceConnection { Port = config.GetDevice(deviceId).Port });
            config.Validate(); saving = true; SaveButton.IsEnabled = false; CancelButton.IsEnabled = false; Enabled.IsEnabled = false; ConnectionFields.IsEnabled = false;
            ProgressText.Text = "Applying connection settings…";
            await Task.Run(() => WindowsInstaller.ConfigureDeviceAsync(config));
            GatewayDiagnostics.Write("Info", deviceId, "Settings", "CONNECTION_SAVED", "Device connection settings applied.",
                $"Listener {config.GetDevice(deviceId).BindAddress}:{config.GetDevice(deviceId).Port}; framing {config.GetDevice(deviceId).FrameMode}.");
            saving = false;
            Close();
        }
        catch (Exception error)
        {
            GatewayDiagnostics.Error(deviceId, "Settings", "CONNECTION_SAVE_FAILED", error, "Check the lab adapter IP, ports and administrator access, then save again.");
            saving = false; SaveButton.IsEnabled = true; CancelButton.IsEnabled = true; Enabled.IsEnabled = true;
            ConnectionFields.IsEnabled = Enabled.IsChecked == true; ProgressText.Text = SafeError.Describe(error);
        }
    }
    private void Cancel_Click(object sender, RoutedEventArgs e) => Close();
}
