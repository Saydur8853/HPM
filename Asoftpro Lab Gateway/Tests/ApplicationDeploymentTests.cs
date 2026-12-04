using Asoftpro.LabGateway;
using Xunit;

public class ApplicationDeploymentTests
{
    [Fact] public void LockedInstalledAppGivesActionableErrorAndPreservesExistingFile()
    {
        var root = Path.Combine(Path.GetTempPath(), "GatewayDeploymentTests", Guid.NewGuid().ToString("N"));
        var source = Path.Combine(root, "source"); var target = Path.Combine(root, "installed");
        Directory.CreateDirectory(source); Directory.CreateDirectory(target);
        var name = "Asoftpro Lab Gateway.exe";
        try
        {
            File.WriteAllText(Path.Combine(source, name), "new"); File.WriteAllText(Path.Combine(target, name), "old");
            using (var locked = new FileStream(Path.Combine(target, name), FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var error = Assert.Throws<InvalidOperationException>(() => ApplicationDeployment.CheckWritable(source, target));
                Assert.Contains("Exit portal", error.Message); Assert.Contains(name, error.Message);
                Assert.Throws<InvalidOperationException>(() => ApplicationDeployment.Copy(source, target, _ => { }));
            }
            Assert.Equal("old", File.ReadAllText(Path.Combine(target, name)));
            ApplicationDeployment.Copy(source, target, _ => { });
            Assert.Equal("new", File.ReadAllText(Path.Combine(target, name)));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact] public void UpdateCopiesOnlyGatewayBinariesAndSupportsRepairFromInstalledDirectory()
    {
        var root = Path.Combine(Path.GetTempPath(), "GatewayDeploymentTests", Guid.NewGuid().ToString("N"));
        var source = Path.Combine(root, "source"); var target = Path.Combine(root, "installed");
        Directory.CreateDirectory(source);
        try
        {
            File.WriteAllText(Path.Combine(source, "Asoftpro Lab Gateway.exe"), "gateway");
            File.WriteAllText(Path.Combine(source, "unrelated.exe"), "other app");
            File.WriteAllText(Path.Combine(source, "gateway.dpapi"), "configuration");
            ApplicationDeployment.Copy(source, target, _ => { });
            Assert.Single(Directory.GetFiles(target));
            ApplicationDeployment.CheckWritable(target, target);
            ApplicationDeployment.Copy(target, target, _ => throw new Exception("Should not copy onto itself"));
        }
        finally { Directory.Delete(root, true); }
    }
}
