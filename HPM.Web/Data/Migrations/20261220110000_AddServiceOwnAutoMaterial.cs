using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace HPM.Web.Data.Migrations;

/// <summary>
/// A test can take its auto material for itself (Urine for C/S needs its own sterile pot), so a new OPD bill with
/// Urine R/M/E and Urine for C/S gets two urine pots. Off for every test; the lab ticks it in Investigations Setup.
/// </summary>
[DbContext(typeof(HpmDbContext))]
[Migration("20261220110000_AddServiceOwnAutoMaterial")]
public sealed class AddServiceOwnAutoMaterial : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.AddColumn<bool>(name: "Own_Auto_Material", table: "Service", type: "bit", nullable: false, defaultValue: false);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropColumn(name: "Own_Auto_Material", table: "Service");
}
