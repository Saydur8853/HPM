using HPM.Web.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace HPM.Web.Tests;

/// <summary>Hand-written migrations have no Designer model, so a data operation without column types
/// cannot be turned into SQL and the whole startup migration fails. Generating the script needs no database.</summary>
public class MigrationScriptTests
{
    [Fact]
    public void Every_migration_generates_sql()
    {
        var options = new DbContextOptionsBuilder<HpmDbContext>()
            .UseSqlServer("Server=(none);Database=ScriptOnly;Trusted_Connection=True;")
            .Options;
        using var db = new HpmDbContext(options);
        var script = db.GetService<IMigrator>().GenerateScript();
        Assert.Contains("Doctor_Category", script);
        Assert.Contains("Lab_Technologist", script);
    }
}
