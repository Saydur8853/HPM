using HPM.Web.Data;
using HPM.Web.Data.Entities;
using HPM.Web.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace HPM.Web.Tests;

// The lab's specimen list and the specimen taken into each tube.
public sealed class LabSpecimenTypeServiceTests
{
    [Fact]
    public async Task The_lab_adds_and_removes_specimens_and_names_stay_unique()
    {
        var f = new LabSpecimenWorkflowTests.Factory();
        var service = new LabSpecimenTypeService(f);

        await service.AddAsync("Whole Blood");
        var csf = await service.AddAsync("  CSF ");
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.AddAsync("whole blood"));
        await Assert.ThrowsAsync<ArgumentException>(() => service.AddAsync(" "));

        Assert.Equal(["Whole Blood", "CSF"], (await service.ListAsync()).Select(x => x.Name));
        Assert.True(await service.RemoveAsync(csf.ID));
        Assert.Equal(["Whole Blood"], (await service.ListAsync()).Select(x => x.Name));
    }

    [Fact]
    public async Task Only_a_material_takes_a_specimen()
    {
        var f = new LabSpecimenWorkflowTests.Factory();
        await using (var db = f.CreateDbContext())
        {
            db.Services.AddRange(
                new Service { ID = 900, Name = "Tube Purple (EDTA)", DiagnosticType = DiagnosticTestRouting.Material },
                new Service { ID = 901, Name = "CBC", DiagnosticType = "Pathology" });
            await db.SaveChangesAsync();
        }
        var service = new LabSpecimenTypeService(f);

        await service.SetTubeSpecimenAsync(900, "Whole Blood");
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.SetTubeSpecimenAsync(901, "Serum"));

        await using var check = f.CreateDbContext();
        Assert.Equal("Whole Blood", (await check.Services.SingleAsync(x => x.ID == 900)).SpecimenType);
        await service.SetTubeSpecimenAsync(900, "");
        Assert.Null((await f.CreateDbContext().Services.SingleAsync(x => x.ID == 900)).SpecimenType);
    }
}
