using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace HPM.Web.Data.Migrations;

/// <summary>
/// A lab report can be signed by hand: Check By and Finalize By each can leave out their digital signature, kept per
/// test with the report so every print and reprint follows it.
/// </summary>
[DbContext(typeof(HpmDbContext))]
[Migration("20261220130000_AddLabHandSign")]
public sealed class AddLabHandSign : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(name: "Hand_Sign_Check", table: "Lab_Sample_Collection", type: "bit", nullable: false, defaultValue: false);
        migrationBuilder.AddColumn<bool>(name: "Hand_Sign_Final", table: "Lab_Sample_Collection", type: "bit", nullable: false, defaultValue: false);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "Hand_Sign_Check", table: "Lab_Sample_Collection");
        migrationBuilder.DropColumn(name: "Hand_Sign_Final", table: "Lab_Sample_Collection");
    }
}
