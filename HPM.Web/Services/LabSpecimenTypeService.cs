using HPM.Web.Data;
using HPM.Web.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace HPM.Web.Services;

// The lab's quick list of specimens (Whole Blood, Serum, Urine …) and the specimen taken into each tube or pot.
public sealed class LabSpecimenTypeService(IDbContextFactory<HpmDbContext> factory)
{
    public async Task<List<LabSpecimenType>> ListAsync(CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        return await db.LabSpecimenTypes.AsNoTracking().OrderBy(x => x.SortOrder).ThenBy(x => x.Name).ToListAsync(ct);
    }

    public async Task<LabSpecimenType> AddAsync(string name, CancellationToken ct = default)
    {
        name = (name ?? "").Trim();
        if (name.Length is < 1 or > 100) throw new ArgumentException("Enter a specimen name (up to 100 characters).");
        await using var db = await factory.CreateDbContextAsync(ct);
        var names = await db.LabSpecimenTypes.Select(x => x.Name).ToListAsync(ct);
        if (names.Any(x => string.Equals(x, name, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"{name} is already on the list.");
        var row = new LabSpecimenType
        {
            Name = name,
            SortOrder = (await db.LabSpecimenTypes.MaxAsync(x => (int?)x.SortOrder, ct) ?? 0) + 1
        };
        db.LabSpecimenTypes.Add(row);
        await db.SaveChangesAsync(ct);
        return row;
    }

    public async Task<bool> RemoveAsync(int id, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var row = await db.LabSpecimenTypes.SingleOrDefaultAsync(x => x.ID == id, ct);
        if (row == null) return false;
        db.LabSpecimenTypes.Remove(row);
        await db.SaveChangesAsync(ct);
        return true;
    }

    // Only for a Material (a tube or pot). Empty clears it: the specimen then comes from the tube's name.
    public async Task SetTubeSpecimenAsync(int serviceId, string? specimen, CancellationToken ct = default)
    {
        specimen = string.IsNullOrWhiteSpace(specimen) ? null : specimen.Trim();
        if (specimen is { Length: > 100 }) throw new ArgumentException("Specimen name is too long (up to 100 characters).");
        await using var db = await factory.CreateDbContextAsync(ct);
        var service = await db.Services.SingleOrDefaultAsync(x => x.ID == serviceId, ct)
            ?? throw new InvalidOperationException("Tube not found.");
        if (service.DiagnosticType != DiagnosticTestRouting.Material)
            throw new InvalidOperationException("Only a material (a tube or pot) takes a specimen.");
        service.SpecimenType = specimen;
        await db.SaveChangesAsync(ct);
    }
}
