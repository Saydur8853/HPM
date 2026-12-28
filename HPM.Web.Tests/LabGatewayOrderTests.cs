using Hpm.LabIntegration;
using HPM.Web.Data;
using HPM.Web.Data.Entities;
using HPM.Web.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace HPM.Web.Tests;

// Order download: MAGLUMI reads tube 1000000030 and HPM answers with the analyzer codes of the tube's tests.
public sealed class LabGatewayOrderTests
{
    private static readonly Guid Gateway = Guid.Parse("881aab05-d7dc-4df7-98e5-0dcc1f109020");
    private const string Tube = "1000000030";
    private const long Bill = 7100;
    private const int Tsh = 60, Ft4 = 61, Cbc = 62;

    [Fact]
    public async Task Received_tube_gets_the_analyzer_codes_of_its_mapped_tests()
    {
        var f = await SeedAsync();
        var answer = await Ask(f);
        Assert.Equal(GatewayOrderStatus.Orders, answer.Status);
        Assert.Equal(["TSH II", "FT4"], answer.Assays);
        Assert.Equal(Tube, answer.SampleId);
    }

    [Fact]
    public async Task Another_analyzer_and_unknown_barcodes_get_nothing()
    {
        var f = await SeedAsync();
        Assert.Equal(GatewayOrderStatus.NoOrders, (await Ask(f, device: "BS240")).Status);
        Assert.Equal(GatewayOrderStatus.Unknown, (await Ask(f, sample: "1000000999")).Status);
        Assert.Equal(GatewayOrderStatus.Unknown, (await Ask(f, sample: "ABC")).Status);
    }

    [Theory]
    [InlineData("Collected")]
    [InlineData("Rejected")]
    public async Task Tube_not_received_gets_no_orders_and_says_why(string status)
    {
        var f = await SeedAsync(t => t.Status = status);
        var answer = await Ask(f);
        Assert.Equal(GatewayOrderStatus.NoOrders, answer.Status);
        Assert.Empty(answer.Assays);
        Assert.Contains("not received", answer.Detail);
    }

    [Fact]
    public async Task Completed_or_returned_tests_and_long_codes_are_left_out()
    {
        var f = await SeedAsync();
        await using (var db = f.CreateDbContext())
        {
            (await db.LabSampleCollections.SingleAsync(x => x.ServiceID == Ft4)).Status = "Completed";
            db.LabGatewayMappings.Single(x => x.ServiceID == Tsh).TestCode = "TSH-THIRDGEN"; // 12 characters
            await db.SaveChangesAsync();
        }
        var answer = await Ask(f);
        Assert.Equal(GatewayOrderStatus.NoOrders, answer.Status);
        Assert.Contains("completed or verified", answer.Detail);
        Assert.Contains("longer than 10", answer.Detail);
    }

    [Fact]
    public async Task BS240_gets_its_full_assay_names_back()
    {
        // The BS-240 here sends full assay names as test codes; the 10-character MAGLUMI limit does not apply to it.
        var f = await SeedAsync();
        const string creatinine = "Creatinine (Sarcosine Oxidase Method)";
        await using (var db = f.CreateDbContext())
        {
            db.LabGatewayMappings.Add(new LabGatewayMapping { GatewayID = Gateway, DeviceID = "BS240", TestCode = creatinine, ParameterID = 601, ServiceID = Tsh, ExpectedUnit = "uIU/mL" });
            db.LabGatewayMappings.Add(new LabGatewayMapping { GatewayID = Gateway, DeviceID = "BS240", TestCode = new string('X', 61), ParameterID = 611, ServiceID = Ft4, ExpectedUnit = "ng/dL" });
            await db.SaveChangesAsync();
        }
        var answer = await Ask(f, device: "BS240");
        Assert.Equal(GatewayOrderStatus.Orders, answer.Status);
        Assert.Equal([creatinine], answer.Assays);
        Assert.Contains("longer than 60", answer.Detail);
        Assert.Equal([creatinine], Assert.Single((await new LabGatewayService(f).WorklistAsync(Gateway, new GatewayWorklistQuery { DeviceId = "BS240" })).Items).Assays);
    }

    [Fact]
    public async Task Worklist_holds_received_tubes_with_work_for_the_analyzer()
    {
        var f = await SeedAsync();
        var list = await new LabGatewayService(f).WorklistAsync(Gateway, new GatewayWorklistQuery { DeviceId = "MAGLUMI800" });
        var item = Assert.Single(list.Items);
        Assert.Equal(Tube, item.SampleId);
        Assert.Equal(["TSH II", "FT4"], item.Assays);
        Assert.Empty((await new LabGatewayService(f).WorklistAsync(Gateway, new GatewayWorklistQuery { DeviceId = "BS240" })).Items);
    }

    private static Task<GatewayOrderAnswer> Ask(Factory f, string device = "MAGLUMI800", string sample = Tube) =>
        new LabGatewayService(f).ResolveOrdersAsync(Gateway, new GatewayOrderQuery { DeviceId = device, SampleId = sample });

    private static async Task<Factory> SeedAsync(Action<LabSpecimen>? tube = null)
    {
        var f = new Factory(); await using var db = f.CreateDbContext();
        db.LabGatewayClients.Add(new() { ID = Gateway, Name = "Lab PC", TokenHash = new string('A', 64) });
        db.Services.AddRange(new Service { ID = Tsh, Name = "TSH" }, new Service { ID = Ft4, Name = "FT4" }, new Service { ID = Cbc, Name = "CBC" });
        db.LabTestParameters.AddRange(
            new LabTestParameter { ID = 601, ServiceID = Tsh, ParameterName = "TSH", Unit = "uIU/mL" },
            new LabTestParameter { ID = 611, ServiceID = Ft4, ParameterName = "FT4", Unit = "ng/dL" },
            new LabTestParameter { ID = 621, ServiceID = Cbc, ParameterName = "Haemoglobin", Unit = "g/dL" });
        db.LabGatewayMappings.AddRange(
            new LabGatewayMapping { GatewayID = Gateway, DeviceID = "MAGLUMI800", TestCode = "TSH II", ParameterID = 601, ServiceID = Tsh, ExpectedUnit = "uIU/mL" },
            new LabGatewayMapping { GatewayID = Gateway, DeviceID = "MAGLUMI800", TestCode = "FT4", ParameterID = 611, ServiceID = Ft4, ExpectedUnit = "ng/dL" },
            new LabGatewayMapping { GatewayID = Gateway, DeviceID = "BC760", TestCode = "HGB", ParameterID = 621, ServiceID = Cbc, ExpectedUnit = "g/dL" });
        db.EmergencyMemos.Add(new CashMemoDInvestigation { ID = Bill, PatientID = "P000130", PatientName = "Test Patient",
            Items = [new() { ID = 71, TestID = Tsh, Quantity = 1 }, new() { ID = 72, TestID = Ft4, Quantity = 1 }, new() { ID = 73, TestID = Cbc, Quantity = 1 }] });
        foreach (var service in new[] { Tsh, Ft4, Cbc })
            db.LabSampleCollections.Add(new() { MemoID = Bill, ServiceID = service, CollectedAt = DateTime.Now, Status = "Collected" });
        var specimen = new LabSpecimen { ID = 30, Barcode = Tube, MemoID = Bill, PatientID = "P000130", SpecimenType = "Serum",
            Status = "Received", CollectedAt = DateTime.Now, ReceivedAt = DateTime.Now,
            Tests = [new() { MemoItemID = 71, ServiceID = Tsh }, new() { MemoItemID = 72, ServiceID = Ft4 }] };
        tube?.Invoke(specimen);
        db.LabSpecimens.Add(specimen);
        await db.SaveChangesAsync(); return f;
    }

    private sealed class Factory : IDbContextFactory<HpmDbContext>
    {
        private readonly string name = Guid.NewGuid().ToString();
        public HpmDbContext CreateDbContext() => new(new DbContextOptionsBuilder<HpmDbContext>().UseInMemoryDatabase(name)
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options);
    }
}
