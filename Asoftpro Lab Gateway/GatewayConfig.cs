using System.Net;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using System.Text.RegularExpressions;
using Npgsql;

namespace Asoftpro.LabGateway;

public sealed class GatewayConfig
{
    public static string Root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Asoftpro", "Lab Gateway");
    public static string ConfigFile => Path.Combine(Root, "gateway.dpapi");
    public static string InstallDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Asoftpro", "Lab Gateway");
    public const string ServiceName = "AsoftproLabGateway";
    public string Host { get; set; } = "127.0.0.1";
    public int DatabasePort { get; set; } = 5432;
    public string Database { get; set; } = "asoftpro_lab_gateway";
    public string Username { get; set; } = "lab_gateway";
    public string Password { get; set; } = "";
    public string BindAddress { get; set; } = "";
    public int DevicePort { get; set; } = 2001;
    public string DeviceAddress { get; set; } = "";
    public string FrameMode { get; set; } = "MaglumiLegacy";
    public string? DatabaseService { get; set; }
    public string SetupUserSid { get; set; } = "";
    public HpmSyncSettings HpmSync { get; set; } = new();
    public Dictionary<string, DeviceConnection> DeviceConnections { get; set; } = new();

    public DeviceConnection GetDevice(string id) => id == "MAGLUMI800"
        ? new() { BindAddress = BindAddress, DeviceAddress = DeviceAddress, Port = DevicePort, FrameMode = FrameMode }
        : DeviceConnections.TryGetValue(id, out var settings) ? settings : new() { Port = id switch { "BS240" => 7118, DicomReceiver.DeviceId => DicomReceiver.DefaultPort, _ => 5001 } };

    public void SetDevice(string id, DeviceConnection settings)
    {
        if (id == "MAGLUMI800")
            (BindAddress, DeviceAddress, DevicePort, FrameMode) = (settings.BindAddress, settings.DeviceAddress, settings.Port, settings.FrameMode);
        else DeviceConnections[id] = settings;
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public IEnumerable<(string Id, DeviceConnection Settings)> Connections => DeviceCatalog.All
        .Where(d => d.DriverAvailable).Select(d => (d.Id, GetDevice(d.Id)));

    // Empty endpoints mean installation-only mode; existing configurations remain compatible.
    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasDeviceConfiguration => !string.IsNullOrWhiteSpace(BindAddress) || !string.IsNullOrWhiteSpace(DeviceAddress);

    [System.Text.Json.Serialization.JsonIgnore]
    public string ConnectionString => new NpgsqlConnectionStringBuilder
    {
        Host = Host, Port = DatabasePort, Database = Database, Username = Username, Password = Password,
        Timeout = 5, CommandTimeout = 15, IncludeErrorDetail = false, ApplicationName = "Asoftpro Lab Gateway", MaxPoolSize = 12
    }.ConnectionString;

    public void Validate()
    {
        HpmSync.Validate();
        if (!Regex.IsMatch(Database, "^[a-z][a-z0-9_]{0,62}$") || !Regex.IsMatch(Username, "^[a-z][a-z0-9_]{0,62}$"))
            throw new ArgumentException("Database and user names must start with a lowercase letter and contain only lowercase letters, numbers or underscores (maximum 63 characters).");
        if (Username == "postgres" || Username.StartsWith("pg_")) throw new ArgumentException("Choose a dedicated gateway database user, not postgres or a pg_ system role.");
        if (Password.Length < 12 || Password.Contains('\0')) throw new ArgumentException("Use a database password of at least 12 characters.");
        if (Host is not ("localhost" or "127.0.0.1")) throw new ArgumentException("This version keeps PostgreSQL on the mother PC. Use localhost or 127.0.0.1.");
        if (DatabasePort is < 1024 or > 65535)
            throw new ArgumentException("Use a database port between 1024 and 65535.");
        var endpoints = new HashSet<string>();
        foreach (var (id, settings) in Connections)
        {
            if (!settings.Enabled) continue;
            settings.Validate(DatabasePort);
            if (!endpoints.Add($"{IPAddress.Parse(settings.BindAddress)}:{settings.Port}"))
                throw new ArgumentException("Each device needs a different gateway listener port on the same IP.");
        }
        if (DeviceConnections.Keys.Any(id => id is not ("BS240" or "BC760" or DicomReceiver.DeviceId)))
            throw new ArgumentException("Unsupported device connection.");
        if (!HasDeviceConfiguration) return;
        if (DevicePort is < 1024 or > 65535 || DatabasePort == DevicePort)
            throw new ArgumentException("Use different database and device ports between 1024 and 65535.");
        if (!IPAddress.TryParse(BindAddress, out var bind) || bind.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork || bind.Equals(IPAddress.Any))
            throw new ArgumentException("Enter the mother PC's specific IPv4 lab adapter address (not 0.0.0.0).");
        if (!IPAddress.TryParse(DeviceAddress, out var peer) || peer.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork || peer.Equals(IPAddress.Any) || peer.Equals(IPAddress.Broadcast))
            throw new ArgumentException("Enter the MAGLUMI PC's IPv4 address.");
        if (FrameMode is not ("MaglumiLegacy" or "StandardChecksum")) throw new ArgumentException("Unsupported ASTM framing mode.");
    }

    public void Save()
    {
        Validate();
        SetupUserSid = WindowsIdentity.GetCurrent().User!.Value;
        Directory.CreateDirectory(Root);
        ProtectDirectory(Root, SetupUserSid);
        var encrypted = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(this), null, DataProtectionScope.LocalMachine);
        var temp = ConfigFile + ".new";
        File.WriteAllBytes(temp, encrypted);
        File.Move(temp, ConfigFile, true);
        GatewayDiagnostics.Configure(this);
    }

    public static GatewayConfig Load()
    {
        var bytes = ProtectedData.Unprotect(File.ReadAllBytes(ConfigFile), null, DataProtectionScope.LocalMachine);
        var config = JsonSerializer.Deserialize<GatewayConfig>(bytes) ?? throw new InvalidDataException("Configuration is missing.");
        config.Validate();
        GatewayDiagnostics.Configure(config);
        return config;
    }

    public static void ProtectDirectory(string path, string? userSid = null)
    {
        var acl = new DirectorySecurity();
        acl.SetAccessRuleProtection(true, false);
        foreach (var sid in new[] { "S-1-5-18", "S-1-5-32-544" })
            acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid), FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        if (userSid != null)
            acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(userSid), FileSystemRights.ReadAndExecute,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        new DirectoryInfo(path).SetAccessControl(acl);
    }
}

public sealed class DeviceConnection
{
    public string BindAddress { get; set; } = "";
    public string DeviceAddress { get; set; } = "";
    public int Port { get; set; }
    public string FrameMode { get; set; } = "MaglumiLegacy";
    public bool UseInpOutpTubeBarcode { get; set; }
    /// <summary>DICOM receiver only: the AE Title the machine sends to (blank means ASOFTPRO).</summary>
    public string AeTitle { get; set; } = "";
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Enabled => !string.IsNullOrWhiteSpace(BindAddress) || !string.IsNullOrWhiteSpace(DeviceAddress);
    public void Validate(int databasePort)
    {
        if (Port is < 1024 or > 65535 || Port == databasePort)
            throw new ArgumentException("Use a device port between 1024 and 65535, different from PostgreSQL.");
        foreach (var address in new[] { BindAddress, DeviceAddress })
            if (!IPAddress.TryParse(address, out var ip) || ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork
                || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.Broadcast) || ip.GetAddressBytes()[0] >= 224)
                throw new ArgumentException("Enter valid mother PC and device PC IPv4 addresses.");
        if (!string.IsNullOrWhiteSpace(AeTitle) && !System.Text.RegularExpressions.Regex.IsMatch(AeTitle.Trim(), "^[A-Za-z0-9_\\-]{1,16}$"))
            throw new ArgumentException("The AE Title can have up to 16 letters, numbers, _ or -.");
    }
}
