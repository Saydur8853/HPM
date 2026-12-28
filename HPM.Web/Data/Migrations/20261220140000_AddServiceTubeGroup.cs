using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace HPM.Web.Data.Migrations;

/// <summary>
/// A test can name a tube group (Hormone): tests with the same auto material share one tube only within their group,
/// so TSH and FT4 go in a Tube Red apart from the Creatinine and LFT Tube Red. Empty for every test.
/// </summary>
[DbContext(typeof(HpmDbContext))]
[Migration("20261220140000_AddServiceTubeGroup")]
public sealed class AddServiceTubeGroup : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.AddColumn<string>(name: "Tube_Group", table: "Service", type: "nvarchar(40)", maxLength: 40, nullable: true);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropColumn(name: "Tube_Group", table: "Service");
}
