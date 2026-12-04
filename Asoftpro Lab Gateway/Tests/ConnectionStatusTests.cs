using System.Data;
using Asoftpro.LabGateway;
using Xunit;

public class ConnectionStatusTests
{
    [Fact] public void ReadOnlySqlStatusCanBeOverriddenForUnconfiguredDevices()
    {
        var table = new DataTable(); table.Columns.Add("ID"); table.Columns.Add("Status");
        table.Rows.Add("MAGLUMI800", "TCP connected"); table.Rows.Add("BS240", "Receiver offline");
        table.Rows.Add("BC760", "Receiver offline"); table.Rows.Add("BW200", "Driver not configured");
        table.Columns["Status"]!.ReadOnly = true;
        var config = new GatewayConfig { BindAddress = "192.168.10.5", DeviceAddress = "192.168.10.6" };
        ConnectionStatusTable.ApplyConfiguration(table, config);
        Assert.Equal("TCP connected", table.Rows[0]["Status"]);
        Assert.Equal("Not configured", table.Rows[1]["Status"]);
        Assert.Equal("Not configured", table.Rows[2]["Status"]);
        Assert.Equal("Driver not configured", table.Rows[3]["Status"]);
    }
}
