using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace HPM.Web.Data.Migrations;

/// <summary>A discount card can be deactivated (not linked or used) and activated again.</summary>
[DbContext(typeof(HpmDbContext))]
[Migration("20261222120000_AddDiscountCardActive")]
public sealed class AddDiscountCardActive : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.AddColumn<bool>(name: "Is_Active", table: "Discount_Card", type: "bit", nullable: false, defaultValue: true);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropColumn(name: "Is_Active", table: "Discount_Card");
}
