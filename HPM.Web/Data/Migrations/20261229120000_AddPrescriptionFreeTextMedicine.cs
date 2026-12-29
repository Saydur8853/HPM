using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace HPM.Web.Data.Migrations;

/// <summary>
/// A doctor can prescribe a medicine that is not in the pharmacy master by writing its name:
/// such a line has no Service_ID and keeps the name in Medicine_Name.
/// The Service_ID index is dropped and made again because SQL Server will not change a column an index uses.
/// </summary>
[DbContext(typeof(HpmDbContext))]
[Migration("20261229120000_AddPrescriptionFreeTextMedicine")]
public sealed class AddPrescriptionFreeTextMedicine : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(name: "IX_Prescription_Medicine_Service_ID", table: "Prescription_Medicine");
        migrationBuilder.AlterColumn<int>(name: "Service_ID", table: "Prescription_Medicine", type: "int", nullable: true, oldClrType: typeof(int), oldType: "int");
        migrationBuilder.CreateIndex(name: "IX_Prescription_Medicine_Service_ID", table: "Prescription_Medicine", column: "Service_ID");
        migrationBuilder.AddColumn<string>(name: "Medicine_Name", table: "Prescription_Medicine", type: "nvarchar(150)", maxLength: 150, nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "Medicine_Name", table: "Prescription_Medicine");
        migrationBuilder.Sql("DELETE FROM Prescription_Medicine WHERE Service_ID IS NULL;");
        migrationBuilder.DropIndex(name: "IX_Prescription_Medicine_Service_ID", table: "Prescription_Medicine");
        migrationBuilder.AlterColumn<int>(name: "Service_ID", table: "Prescription_Medicine", type: "int", nullable: false, oldClrType: typeof(int), oldType: "int", oldNullable: true);
        migrationBuilder.CreateIndex(name: "IX_Prescription_Medicine_Service_ID", table: "Prescription_Medicine", column: "Service_ID");
    }
}
