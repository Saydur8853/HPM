using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace HPM.Web.Data.Migrations;

/// <summary>
/// The auto material of a test: a material (a tube, a urine pot) that a new OPD diagnostic bill adds once when the
/// test is on it, the way the auto needle is added for blood tests. Set per test in Investigations Setup.
/// </summary>
[DbContext(typeof(HpmDbContext))]
[Migration("20261218100000_AddServiceAutoMaterial")]
public sealed class AddServiceAutoMaterial : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "Auto_Material_ID",
            table: "Service",
            type: "int",
            nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "Auto_Material_ID", table: "Service");
    }
}
