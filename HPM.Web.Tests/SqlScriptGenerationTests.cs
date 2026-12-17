using HPM.Web.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace HPM.Web.Tests;

// The app applies migrations at startup; a migration whose SQL cannot even be generated stops every site from starting.
// Generating the script needs no database, so this catches it before deploy (e.g. InsertData without column types in a
// hand-written migration that has no target model).
public sealed class SqlScriptGenerationTests
{
    [Fact]
    public void Every_migration_generates_sql_server_script()
    {
        var options = new DbContextOptionsBuilder<HpmDbContext>()
            .UseSqlServer("Server=unused;Database=unused;Trusted_Connection=True;TrustServerCertificate=True").Options;
        using var db = new HpmDbContext(options);
        var script = db.GetService<IMigrator>().GenerateScript();
        Assert.Contains("Number_Counter", script);
        Assert.Contains("N'PatientID'", script);
    }
}
