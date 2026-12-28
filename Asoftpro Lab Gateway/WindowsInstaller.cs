using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.ServiceProcess;
using System.Text;
using Microsoft.Win32;
using Npgsql;

namespace Asoftpro.LabGateway;

public static class WindowsInstaller
{
    public const string PostgresService = "AsoftproLabPostgres";
    public const string PostgresVersion = "17.12-2";
    private const string InstallerHash = "b783e094354ddabacad02b4dc9eb89ca7ef901a05c53e430ebef8ac8324a96e9";
    private static string AdminSecret => Path.Combine(GatewayConfig.Root, "postgres-admin.dpapi");
    private static string AdminFile => Path.Combine(GatewayConfig.Root, "postgres.options");
    private static readonly HttpClient DownloadClient = new() { Timeout = TimeSpan.FromMinutes(30) };

    internal static async Task UpgradeAsync(string source, string installed)
    {
        if (!Program.IsAdministrator()) throw new InvalidOperationException("Run the Gateway update as administrator.");
        FileStream setupLock;
        try { setupLock = new FileStream(Path.Combine(GatewayConfig.Root, "setup.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException error) { throw new InvalidOperationException("Another Gateway setup or update is already running.", error); }
        await using var lease = setupLock;
        if (!ApplicationDeployment.IsNewerRelease(source, installed)) return;
        if (!ServiceExists(GatewayConfig.ServiceName)) throw new InvalidOperationException("The Gateway receiver service is missing. Run setup to repair the installation.");

        var config = GatewayConfig.Load();
        var staged = installed + "." + Guid.NewGuid().ToString("N") + ".update";
        var backup = staged + ".previous";
        try
        {
            File.Copy(source, staged);
            try
            {
                await StopReceiverAsync();
                await CloseInstalledPortalsAsync(installed);
                await new GatewayStore(config).InitializeAsync();
                File.Replace(staged, installed, backup);
                await StartReceiverAsync();
            }
            catch (Exception upgradeError)
            {
                try
                {
                    if (File.Exists(backup))
                    {
                        await StopReceiverAsync();
                        if (File.Exists(installed)) File.Replace(backup, installed, null);
                        else File.Move(backup, installed);
                    }
                    await StartReceiverAsync();
                }
                catch (Exception restoreError)
                {
                    throw new InvalidOperationException("The Gateway update failed and the receiver could not be restored. Check the Windows service before retrying.", new AggregateException(upgradeError, restoreError));
                }
                throw;
            }
            DeleteUpgradeFile(backup);
        }
        finally { DeleteUpgradeFile(staged); }
    }

    private static async Task CloseInstalledPortalsAsync(string installed)
    {
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(installed)))
        {
            using (process)
            {
                string? path;
                try { path = process.MainModule?.FileName; }
                catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException) { continue; }
                if (!string.Equals(path, installed, StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    if (process.CloseMainWindow())
                    {
                        try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2)); }
                        catch (System.TimeoutException) { }
                    }
                    // Older tray portals hide on WM_CLOSE and must exit before their EXE can be replaced.
                    if (!process.HasExited) process.Kill();
                    await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
                }
                catch (Exception error) when ((error is InvalidOperationException or System.ComponentModel.Win32Exception) && process.HasExited) { }
            }
        }
    }

    private static void DeleteUpgradeFile(string path)
    {
        try { File.Delete(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { GatewayDiagnostics.Error("Gateway", "Setup", "UPGRADE_CLEANUP_FAILED", error, "Review the temporary Gateway update files in the installation folder."); }
    }

    public static async Task InstallAsync(GatewayConfig config, bool managed, string adminUser, string adminPassword, IProgress<string> progress, string? existingServiceName = null)
    {
        var log = new SetupLog(progress, config.Password, adminPassword);
        progress = log;
        if (!Program.IsAdministrator()) throw new InvalidOperationException("Run setup as administrator.");
        config.Validate();
        Directory.CreateDirectory(GatewayConfig.Root);
        FileStream setupLock;
        try { setupLock = new FileStream(Path.Combine(GatewayConfig.Root, "setup.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { throw new InvalidOperationException("Another gateway setup is already running. Finish it before retrying."); }
        await using var setupLease = setupLock;
        string? previousSetupUser = null;
        if (File.Exists(GatewayConfig.ConfigFile))
            try { previousSetupUser = GatewayConfig.Load().SetupUserSid; } catch { }
        GatewayConfig.ProtectDirectory(GatewayConfig.Root);
        log.Report("Prepare application storage and stop the receiver if installed.");
        await StopReceiverAsync();
        try
        {
            ApplicationDeployment.CheckWritable(Path.GetDirectoryName(Environment.ProcessPath!)!, GatewayConfig.InstallDirectory);
            if (managed)
            {
                config.DatabaseService = PostgresService;
                adminUser = "postgres";
                if (ServiceExists(PostgresService))
                {
                    progress.Report("Reusing Gateway-managed PostgreSQL…");
                    if (!File.Exists(AdminSecret)) throw new InvalidOperationException("Managed PostgreSQL exists but its recovery credential is missing. Use existing PostgreSQL mode with its administrator credentials.");
                    adminPassword = Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(AdminSecret), null, DataProtectionScope.LocalMachine));
                    log.AddSecret(adminPassword);
                    using var service = new ServiceController(PostgresService);
                    if (service.Status != ServiceControllerStatus.Running) { log.Report("SERVICE start " + PostgresService); service.Start(); service.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(60)); }
                }
                else
                {
                    if (System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(p => p.Port == config.DatabasePort))
                        throw new InvalidOperationException("The database port is already occupied. Use existing PostgreSQL mode or choose another database port.");
                    var installer = await GetInstallerAsync(progress);
                    adminPassword = File.Exists(AdminSecret)
                        ? Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(AdminSecret), null, DataProtectionScope.LocalMachine))
                        : Convert.ToHexString(RandomNumberGenerator.GetBytes(24)) + "a!";
                    log.AddSecret(adminPassword);
                    File.WriteAllBytes(AdminSecret, ProtectedData.Protect(Encoding.UTF8.GetBytes(adminPassword), null, DataProtectionScope.LocalMachine));
                    // Credential never appears in the process command line. File inherits admin/SYSTEM-only ACL.
                    var options = $"mode=unattended\nunattendedmodeui=none\nprefix={Path.Combine(GatewayConfig.InstallDirectory, "PostgreSQL")}\ndatadir={Path.Combine(GatewayConfig.Root, "PostgreSQL", "data")}\nserverport={config.DatabasePort}\nservicename={PostgresService}\nsuperaccount=postgres\nsuperpassword={adminPassword}\nservicepassword={adminPassword}\nenable-components=server,commandlinetools\n";
                    await File.WriteAllTextAsync(AdminFile, options, new UTF8Encoding(false));
                    try
                    {
                        progress.Report("Installing PostgreSQL and its automatic Windows service. This may take several minutes…");
                        await RunAsync(installer, ["--optionfile", AdminFile], TimeSpan.FromMinutes(20), log: log);
                    }
                    finally { if (File.Exists(AdminFile)) File.Delete(AdminFile); }
                }
            }
            else
            {
                config.DatabaseService = existingServiceName;
                if (existingServiceName != null)
                {
                    using var service = new ServiceController(existingServiceName);
                    if (service.Status != ServiceControllerStatus.Running)
                    {
                        log.Report("SERVICE start " + existingServiceName);
                        service.Start();
                        service.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(60));
                    }
                }
                if (string.IsNullOrWhiteSpace(adminUser) || string.IsNullOrEmpty(adminPassword))
                    throw new ArgumentException("Existing PostgreSQL administrator credentials are required.");
            }
            progress.Report("Connecting to PostgreSQL and provisioning the dedicated database…");
            await ProvisionDatabaseAsync(config, adminUser, adminPassword, managed, log);
            progress.Report("Creating result tables…");
            await new GatewayStore(config).InitializeAsync();
            log.Report("SQL> Create/verify gateway_schema, devices, raw_messages, frame_receipts and results tables.");
            if (!config.HasDeviceConfiguration)
                await new GatewayStore(config).StatusAsync("Not configured", "Devices can be configured later in Connection settings. No device listener is open.", false, CancellationToken.None);
            progress.Report("Installing the app, background receiver, startup entry and desktop shortcut…");
            CopyApplication(log);
            log.Report("COPY application to " + GatewayConfig.InstallDirectory);
            config.Save();
            log.Report("SAVE encrypted database configuration.");
            var exe = Path.Combine(GatewayConfig.InstallDirectory, "Asoftpro Lab Gateway.exe");
            if (!ServiceExists(GatewayConfig.ServiceName))
                await RunAsync("sc.exe", ["create", GatewayConfig.ServiceName, "binPath=", $"\"{exe}\" --service", "start=", "auto", "DisplayName=", "Asoftpro Lab Gateway Receiver"], TimeSpan.FromSeconds(30), log: log);
            else
                await RunAsync("sc.exe", ["config", GatewayConfig.ServiceName, "binPath=", $"\"{exe}\" --service", "start=", "auto"], TimeSpan.FromSeconds(30), log: log);
            await RunAsync("sc.exe", ["config", GatewayConfig.ServiceName, "depend=", config.DatabaseService ?? "/"], TimeSpan.FromSeconds(30), log: log);
            await RunAsync("sc.exe", ["failure", GatewayConfig.ServiceName, "reset=", "86400", "actions=", "restart/10000/restart/30000/restart/60000"], TimeSpan.FromSeconds(30), log: log);
            await ConfigureFirewallAsync(config, log);
            await ConfigurePowerAsync(config, log);
            // Per-user startup: normal portal launch does not request UAC. Service starts before login.
            using (var run = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
                run.SetValue("AsoftproLabGateway", $"\"{exe}\" --tray");
            log.Report("REGISTRY set login startup: AsoftproLabGateway");
            var shortcut = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Asoftpro Lab Gateway.lnk");
            var script = "$s=(New-Object -ComObject WScript.Shell).CreateShortcut($args[0]);$s.TargetPath=$args[1];$s.WorkingDirectory=[IO.Path]::GetDirectoryName($args[1]);$s.IconLocation=$args[1]+',0';$s.Save()";
            var shortcutScript = Path.Combine(GatewayConfig.Root, "shortcut.ps1");
            await File.WriteAllTextAsync(shortcutScript, script);
            try { await RunAsync("powershell.exe", ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", shortcutScript, shortcut, exe], TimeSpan.FromSeconds(30), log: log); }
            finally { File.Delete(shortcutScript); }
            await RunAsync("sc.exe", ["start", GatewayConfig.ServiceName], TimeSpan.FromSeconds(30), log: log);
            progress.Report("Setup complete. PostgreSQL and the receiver start with Windows. Open the portal to check the connection.");
        }
        catch
        {
            if (!string.IsNullOrEmpty(previousSetupUser))
                GatewayConfig.ProtectDirectory(GatewayConfig.Root, previousSetupUser);
            // A failed reconfiguration must not leave an otherwise-working receiver stopped.
            if (File.Exists(GatewayConfig.ConfigFile) && ServiceExists(GatewayConfig.ServiceName))
                try { await RunAsync("sc.exe", ["start", GatewayConfig.ServiceName], TimeSpan.FromSeconds(30), true, log); } catch { }
            throw;
        }
    }

    private static async Task<string> GetInstallerAsync(IProgress<string> progress)
    {
        var name = $"postgresql-{PostgresVersion}-windows-x64.exe";
        var bundled = Path.Combine(AppContext.BaseDirectory, "prerequisites", name);
        var cached = Path.Combine(GatewayConfig.Root, name);
        var file = File.Exists(bundled) ? bundled : cached;
        if (!File.Exists(file))
        {
            progress.Report("Downloading PostgreSQL from EnterpriseDB. Keep this PC connected to the internet…");
            var temp = cached + ".download";
            try
            {
                await using var source = await DownloadClient.GetStreamAsync($"https://get.enterprisedb.com/postgresql/{name}");
                await using (var target = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
                    await source.CopyToAsync(target);
                File.Move(temp, cached, true);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
            file = cached;
        }
        progress.Report("Verifying the PostgreSQL installer SHA-256…");
        await using var input = File.OpenRead(file);
        if (!Convert.ToHexString(await SHA256.HashDataAsync(input)).Equals(InstallerHash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("PostgreSQL installer checksum mismatch. Remove the cached installer and retry. No installer was executed.");
        return file;
    }

    public static async Task ProvisionDatabaseAsync(GatewayConfig c, string adminUser, string adminPassword, bool managed, SetupLog? log = null)
    {
        log?.AddSecret(c.Password); log?.AddSecret(adminPassword);
        c.Validate();
        log?.Report($"CONNECT PostgreSQL 127.0.0.1:{c.DatabasePort}");
        var cs = new NpgsqlConnectionStringBuilder(c.ConnectionString) { Database = "postgres", Username = adminUser, Password = adminPassword, Pooling = false };
        await using var admin = new NpgsqlConnection(cs.ConnectionString);
        for (var attempt = 0; ; attempt++)
        {
            try { await admin.OpenAsync(); break; }
            catch (NpgsqlException error) when (attempt < 12 && error is not PostgresException) { await Task.Delay(2000); }
        }
        await using (var literalMode = new NpgsqlCommand("SET standard_conforming_strings=on", admin))
            await literalMode.ExecuteNonQueryAsync();
        if (managed)
        {
            await using var localOnly = new NpgsqlCommand("ALTER SYSTEM SET listen_addresses = '127.0.0.1'", admin);
            log?.Report("SQL> " + localOnly.CommandText);
            await localOnly.ExecuteNonQueryAsync();
        }
        static string Ident(string s) => "\"" + s.Replace("\"", "\"\"") + "\"";
        // Identifiers are validated; literals still receive SQL-standard escaping.
        static string Literal(string s) => "'" + s.Replace("'", "''") + "'";
        await using var role = new NpgsqlCommand("SELECT rolsuper OR rolcreatedb OR rolcreaterole OR rolreplication OR rolbypassrls FROM pg_roles WHERE rolname=@name", admin);
        role.Parameters.AddWithValue("name", c.Username);
        var existingRole = await role.ExecuteScalarAsync();
        if (existingRole is true) throw new InvalidOperationException("The chosen database user has administrator privileges. Choose a new dedicated user.");
        if (existingRole == null)
        {
            await using var createRole = new NpgsqlCommand($"CREATE ROLE {Ident(c.Username)} LOGIN PASSWORD {Literal(c.Password)} NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS", admin);
            log?.Report("SQL> " + createRole.CommandText);
            await createRole.ExecuteNonQueryAsync();
        }
        else
        {
            var testCs = new NpgsqlConnectionStringBuilder(c.ConnectionString) { Database = "postgres", Pooling = false };
            await using var login = new NpgsqlConnection(testCs.ConnectionString);
            await login.OpenAsync(); // Never reset an existing role's password implicitly.
        }
        await using var dbCheck = new NpgsqlCommand("SELECT pg_get_userbyid(datdba) FROM pg_database WHERE datname=@name", admin);
        dbCheck.Parameters.AddWithValue("name", c.Database);
        var owner = await dbCheck.ExecuteScalarAsync();
        if (owner != null && !string.Equals(owner.ToString(), c.Username, StringComparison.Ordinal))
            throw new InvalidOperationException("That database belongs to another user. Choose a new gateway database name.");
        if (owner == null)
        {
            await using var createDb = new NpgsqlCommand($"CREATE DATABASE {Ident(c.Database)} OWNER {Ident(c.Username)}", admin);
            log?.Report("SQL> " + createDb.CommandText);
            await createDb.ExecuteNonQueryAsync();
            await using var restrictDb = new NpgsqlCommand($"REVOKE ALL ON DATABASE {Ident(c.Database)} FROM PUBLIC", admin);
            log?.Report("SQL> " + restrictDb.CommandText);
            await restrictDb.ExecuteNonQueryAsync();
        }
        else
        {
            await using var target = new NpgsqlConnection(c.ConnectionString); await target.OpenAsync();
            await using var check = new NpgsqlCommand("SELECT count(*) FROM information_schema.tables WHERE table_schema='public'; SELECT to_regclass('public.gateway_schema')::text", target);
            await using var reader = await check.ExecuteReaderAsync();
            await reader.ReadAsync(); var count = reader.GetInt64(0);
            await reader.NextResultAsync(); await reader.ReadAsync();
            if (count > 0 && reader.IsDBNull(0)) throw new InvalidOperationException("Existing database contains unrelated tables. Setup will not modify it.");
        }
        if (managed)
        {
            await admin.CloseAsync();
            using var service = new ServiceController(PostgresService);
            log?.Report("SERVICE restart " + PostgresService);
            service.Stop(); service.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(60));
            service.Start(); service.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(60));
            NpgsqlConnection.ClearAllPools();
        }
    }

    private static void CopyApplication(SetupLog log)
    {
        var source = Path.GetDirectoryName(Environment.ProcessPath!)!;
        ApplicationDeployment.Copy(source, GatewayConfig.InstallDirectory, log.Report);
    }

    public static async Task ConfigureDeviceAsync(GatewayConfig config)
    {
        if (!Program.IsAdministrator()) throw new InvalidOperationException("Administrator permission is required to update the receiver and firewall.");
        config.Validate();
        if (config.Connections.Any(c => c.Settings.Enabled && !System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces().SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Any(a => a.Address.ToString() == c.Settings.BindAddress)))
            throw new ArgumentException("The selected lab IP is not assigned to this PC. Configure the lab adapter first.");
        await using var lease = new FileStream(Path.Combine(GatewayConfig.Root, "setup.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var original = GatewayConfig.Load();
        await StopReceiverAsync();
        try
        {
            foreach (var (_, settings) in config.Connections.Where(c => c.Settings.Enabled))
            {
                var probe = new TcpListener(IPAddress.Parse(settings.BindAddress), settings.Port);
                try { probe.Start(); } finally { probe.Stop(); }
            }
            await ConfigureFirewallAsync(config);
            await ConfigurePowerAsync(config);
            config.Save();
            foreach (var (id, settings) in config.Connections)
                await new GatewayStore(config, id).StatusAsync(settings.Enabled ? "Starting" : "Not configured", settings.Enabled
                    ? "Starting the configured receiver." : "No device listener is open.", false, CancellationToken.None);
            await RunAsync("sc.exe", ["start", GatewayConfig.ServiceName], TimeSpan.FromSeconds(30));
        }
        catch
        {
            // Restore connection settings if the new endpoint could not be applied.
            try { original.Save(); await ConfigureFirewallAsync(original); }
            finally { await RunAsync("sc.exe", ["start", GatewayConfig.ServiceName], TimeSpan.FromSeconds(30), true); }
            throw;
        }
    }

    /// <summary>
    /// Keeps the lab PC receiving: no sleep or hibernation on AC power, and Windows may not switch the lab adapter off
    /// to save power. Best effort: a PC or adapter that does not support a setting keeps working, and the self-check warns.
    /// </summary>
    private static async Task ConfigurePowerAsync(GatewayConfig config, SetupLog? log = null)
    {
        if (!config.Connections.Any(c => c.Settings.Enabled)) return;
        await RunAsync("powercfg.exe", ["/change", "standby-timeout-ac", "0"], TimeSpan.FromSeconds(30), allowFailure: true, log: log);
        await RunAsync("powercfg.exe", ["/change", "hibernate-timeout-ac", "0"], TimeSpan.FromSeconds(30), allowFailure: true, log: log);
        foreach (var bind in config.Connections.Where(c => c.Settings.Enabled).Select(c => c.Settings.BindAddress).Distinct())
            await RunAsync("powershell.exe", ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", PowerSettings.AdapterScript(bind)],
                TimeSpan.FromSeconds(60), allowFailure: true, log: log);
    }

    private static async Task ConfigureFirewallAsync(GatewayConfig config, SetupLog? log = null)
    {
        var exe = Path.Combine(GatewayConfig.InstallDirectory, "Asoftpro Lab Gateway.exe");
        await RunAsync("netsh.exe", ["advfirewall", "firewall", "delete", "rule", "name=Asoftpro MAGLUMI Receiver"], TimeSpan.FromSeconds(30), allowFailure: true, log: log);
        foreach (var (id, settings) in config.Connections)
        {
            var rule = id == "MAGLUMI800" ? "Asoftpro MAGLUMI Receiver" : $"Asoftpro {id} Receiver";
            if (id != "MAGLUMI800")
                await RunAsync("netsh.exe", ["advfirewall", "firewall", "delete", "rule", $"name={rule}"], TimeSpan.FromSeconds(30), allowFailure: true, log: log);
            if (settings.Enabled)
                await RunAsync("netsh.exe", ["advfirewall", "firewall", "add", "rule", $"name={rule}", "dir=in", "action=allow", "protocol=TCP", $"localport={settings.Port}", $"localip={settings.BindAddress}", $"remoteip={settings.DeviceAddress}", $"program={exe}", "profile=any"], TimeSpan.FromSeconds(30), log: log);
        }
    }

    public static bool ServiceExists(string name) => ServiceController.GetServices().Any(s => { using (s) return s.ServiceName == name; });

    private static async Task StopReceiverAsync()
    {
        if (!ServiceExists(GatewayConfig.ServiceName)) return;
        using var service = new ServiceController(GatewayConfig.ServiceName);
        if (service.Status != ServiceControllerStatus.Stopped)
        {
            if (service.Status != ServiceControllerStatus.StopPending) service.Stop();
            await Task.Run(() => service.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(45)));
        }
    }

    private static async Task StartReceiverAsync()
    {
        using var service = new ServiceController(GatewayConfig.ServiceName);
        if (service.Status == ServiceControllerStatus.Running) return;
        if (service.Status == ServiceControllerStatus.StopPending)
            await Task.Run(() => service.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(45)));
        if (service.Status == ServiceControllerStatus.Stopped) service.Start();
        await Task.Run(() => service.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(45)));
    }

    private static Task RunAsync(string executable, IEnumerable<string> arguments, TimeSpan timeout, bool allowFailure = false, SetupLog? log = null)
        => SetupCommandRunner.RunAsync(executable, arguments, timeout, allowFailure, log);
}
