using System.Diagnostics;
using System.Security.Principal;
using System.ServiceProcess;
using Application = System.Windows.Application;

namespace Asoftpro.LabGateway;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        var rendering = args.Any(a => a.StartsWith("--render-", StringComparison.Ordinal));
        if (!rendering) GatewayDiagnostics.Configure();
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception error)
                GatewayDiagnostics.Error("Gateway", "Application", "UNHANDLED_ERROR", error, "Restart Gateway and review earlier Logs entries. Contact support if it repeats.");
        };
        if (args.Contains("--service"))
        {
            ServiceBase.Run(new ReceiverService());
            return;
        }
        var executable = Environment.ProcessPath!;
        var installed = Path.Combine(GatewayConfig.InstallDirectory, ApplicationDeployment.ExecutableName);
        if (args.Contains("--upgrade"))
        {
            Environment.ExitCode = RunUpgrade(executable, installed, elevatedChild: true);
            return;
        }
        if (args.Length == 0 && File.Exists(GatewayConfig.ConfigFile) && ApplicationDeployment.IsExternalRelease(executable, installed))
        {
            Environment.ExitCode = RunUpgrade(executable, installed, elevatedChild: false);
            return;
        }
        var connectionIndex = Array.IndexOf(args, "--connections");
        var connectionDevice = connectionIndex >= 0 && connectionIndex + 1 < args.Length ? args[connectionIndex + 1] : "MAGLUMI800";
        if (!DeviceCatalog.All.Any(d => d.Id == connectionDevice && d.DriverAvailable)) return;
        var setupMode = args.Contains("--setup") || args.Contains("--connections") || args.Contains("--hpm-sync") || !File.Exists(GatewayConfig.ConfigFile);
        var first = true;
        using var mutex = setupMode || rendering ? null : new Mutex(true, @"Local\AsoftproLabGateway.Desktop", out first);
        if (!first)
        {
            try { using var signal = EventWaitHandle.OpenExisting(@"Local\AsoftproLabGateway.OpenPortal"); signal.Set(); } catch { }
            return;
        }
        var app = new Application { ShutdownMode = System.Windows.ShutdownMode.OnMainWindowClose };
        app.DispatcherUnhandledException += (_, e) =>
        {
            GatewayDiagnostics.Error("Gateway", "Portal", "UI_ERROR", e.Exception, "Retry the operation. Check connection settings and the Logs tab.");
            System.Windows.MessageBox.Show("The operation could not be completed. " + SafeError.Describe(e.Exception), "Asoftpro Lab Gateway");
            e.Handled = true;
        };
        if (args.Contains("--render-preview") || args.Contains("--render-setup") || args.Contains("--render-connection") || args.Contains("--render-device") || args.Contains("--render-sync") || args.Contains("--render-logs"))
        {
            var isSetup = args.Contains("--render-setup");
            var isConnection = args.Contains("--render-connection");
            var isDevice = args.Contains("--render-device");
            var isSync = args.Contains("--render-sync");
            var isLogs = args.Contains("--render-logs");
            var index = Array.IndexOf(args, isSetup ? "--render-setup" : isConnection ? "--render-connection" : isDevice ? "--render-device" : isSync ? "--render-sync" : isLogs ? "--render-logs" : "--render-preview");
            if (index + 1 >= args.Length) return;
            System.Windows.Window window = isSetup ? new SetupWindow(preview: true) : isConnection ? new ConnectionWindow(preview: true, deviceId: index + 2 < args.Length ? args[index + 2] : "MAGLUMI800") : isSync ? new HpmSyncWindow(preview: true) : new MainWindow(new GatewayConfig(), preview: true);
            if (isDevice && window is MainWindow portal) portal.SelectDevice(index + 2 < args.Length ? args[index + 2] : GatewayStore.DeviceId);
            if (isLogs && window is MainWindow logsPortal) logsPortal.SelectLogs();
            if (args.Contains("--compact")) { window.Width = Math.Max(window.MinWidth, 700); window.Height = Math.Max(window.MinHeight, 520); }
            window.Show(); window.UpdateLayout();
            app.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            bitmap.Render(window);
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
            using (var output = File.Create(args[index + 1])) encoder.Save(output);
            window.Close(); return;
        }
        if (setupMode)
        {
            if (!IsAdministrator())
            {
                try { Process.Start(new ProcessStartInfo(Environment.ProcessPath!, args.Contains("--hpm-sync") ? "--hpm-sync" + (args.Contains("--portal-open") ? " --portal-open" : "") : args.Contains("--connections") ? "--connections " + connectionDevice + (args.Contains("--portal-open") ? " --portal-open" : "") : "--setup") { UseShellExecute = true, Verb = "runas" }); }
                catch { System.Windows.MessageBox.Show("Setup requires Windows administrator permission to install PostgreSQL and the background service. Run the app again to retry."); }
                return;
            }
            if (args.Contains("--hpm-sync") && File.Exists(GatewayConfig.ConfigFile)) app.Run(new HpmSyncWindow(portalAlreadyOpen: args.Contains("--portal-open")));
            else if (args.Contains("--connections") && File.Exists(GatewayConfig.ConfigFile)) app.Run(new ConnectionWindow(deviceId: connectionDevice, portalAlreadyOpen: args.Contains("--portal-open")));
            else app.Run(new SetupWindow());
        }
        else
        {
            try { app.Run(new MainWindow(GatewayConfig.Load(), args.Contains("--tray"))); }
            catch (Exception e)
            {
                GatewayDiagnostics.Error("Gateway", "Startup", "STARTUP_FAILED", e, "Run the installed EXE with --setup to repair configuration.");
                System.Windows.MessageBox.Show("Could not open the gateway. " + SafeError.Describe(e) + "\nRun the installed EXE with --setup to repair configuration.");
            }
        }
    }

    private static int RunUpgrade(string executable, string installed, bool elevatedChild)
    {
        try
        {
            if (ApplicationDeployment.IsNewerRelease(executable, installed))
            {
                if (IsAdministrator()) WindowsInstaller.UpgradeAsync(executable, installed).GetAwaiter().GetResult();
                else
                {
                    if (elevatedChild) throw new InvalidOperationException("Gateway updates require Windows administrator permission.");
                    using var updater = Process.Start(new ProcessStartInfo(executable, "--upgrade") { UseShellExecute = true, Verb = "runas" })
                        ?? throw new InvalidOperationException("Could not open the Gateway updater.");
                    updater.WaitForExit();
                    if (updater.ExitCode != 0) return updater.ExitCode;
                }
            }
            if (!elevatedChild) Process.Start(new ProcessStartInfo(installed) { UseShellExecute = true })?.Dispose();
            return 0;
        }
        catch (System.ComponentModel.Win32Exception error) when (error.NativeErrorCode == 1223)
        {
            return 1;
        }
        catch (Exception error)
        {
            GatewayDiagnostics.Error("Gateway", "Setup", "UPGRADE_FAILED", error, "Check the Windows receiver service and retry from the extracted release.");
            System.Windows.MessageBox.Show("Could not update Lab Gateway. " + SafeError.Describe(error), "Asoftpro Lab Gateway");
            return 1;
        }
    }

    public static bool IsAdministrator() => new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
}

internal static class SafeError
{
    public static string Describe(Exception e) => e switch
    {
        Npgsql.PostgresException p => $"PostgreSQL rejected the operation (SQLSTATE {p.SqlState}). Check database permissions and setup values.",
        Npgsql.NpgsqlException => "PostgreSQL is unavailable or authentication failed. Check the PostgreSQL service, host, port and credentials.",
        System.Net.Sockets.SocketException => "The network address/port is unavailable. Check the adapter, port and firewall.",
        UnauthorizedAccessException => "Access denied. Setup requires administrator permission; the portal is available to the Windows account used for setup.",
        OperationCanceledException => "The operation timed out or was cancelled.",
        _ => e is InvalidOperationException or ArgumentException or InvalidDataException ? e.Message : $"An error occurred ({e.GetType().Name})."
    };
}
