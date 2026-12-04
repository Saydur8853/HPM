using System.Data;

namespace Asoftpro.LabGateway;

public static class ConnectionStatusTable
{
    public static void ApplyConfiguration(DataTable devices, GatewayConfig config)
    {
        // Npgsql marks the SQL CASE projection read-only. This is an in-memory display override only.
        devices.Columns["Status"]!.ReadOnly = false;
        foreach (DataRow row in devices.Rows)
        {
            var id = row["ID"].ToString()!;
            if (DeviceCatalog.All.Any(d => d.Id == id && d.DriverAvailable) && !config.GetDevice(id).Enabled)
                row["Status"] = "Not configured";
        }
    }
}
