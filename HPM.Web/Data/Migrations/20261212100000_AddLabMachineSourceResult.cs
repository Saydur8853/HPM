using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace HPM.Web.Data.Migrations;

[DbContext(typeof(HpmDbContext))]
[Migration("20261212100000_AddLabMachineSourceResult")]
public sealed class AddLabMachineSourceResult : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<long>("MachineSourceResultId", "Lab_Test_Result", type: "bigint", nullable: true);
        migrationBuilder.CreateIndex("IX_Lab_Test_Result_MachineSourceResultId", "Lab_Test_Result", "MachineSourceResultId");
        migrationBuilder.AddForeignKey("FK_Lab_Test_Result_MachineSourceResult", "Lab_Test_Result", "MachineSourceResultId",
            "Lab_Gateway_Incoming_Result", principalColumn: "ID", onDelete: ReferentialAction.Restrict);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey("FK_Lab_Test_Result_MachineSourceResult", "Lab_Test_Result");
        migrationBuilder.DropIndex("IX_Lab_Test_Result_MachineSourceResultId", "Lab_Test_Result");
        migrationBuilder.DropColumn("MachineSourceResultId", "Lab_Test_Result");
    }
}
