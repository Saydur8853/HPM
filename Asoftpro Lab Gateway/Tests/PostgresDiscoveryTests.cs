using System.Net;
using System.Net.Sockets;
using Asoftpro.LabGateway;
using Xunit;

public class PostgresDiscoveryTests
{
    [Fact] public async Task UnrelatedServiceOnAPortIsNotTreatedAsPostgres()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var reply = Task.Run(async () =>
        {
            using var peer = await listener.AcceptTcpClientAsync();
            await using var stream = peer.GetStream(); var request = new byte[8];
            await stream.ReadExactlyAsync(request);
            Assert.Equal(new byte[] { 0, 0, 0, 8, 4, 210, 22, 47 }, request);
            await stream.WriteAsync(new byte[] { (byte)'X' });
        });
        try { Assert.False(await PostgresDiscovery.IsPostgresAsync(port)); await reply; }
        finally { listener.Stop(); }
    }

    [Fact] public async Task ClosedPortDoesNotCountAsInstalledPostgres()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port; listener.Stop();
        Assert.False(await PostgresDiscovery.IsPostgresAsync(port));
    }
}
