using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace HPM.Web.Data.Migrations;

/// <summary>
/// How a prescribed medicine is given: IV, IM, SC, rectal, eye, ear, nose, on the skin or inhaled.
/// Older lines have none, which reads as by mouth.
/// </summary>
[DbContext(typeof(HpmDbContext))]
[Migration("20261229090000_AddPrescriptionMedicineRoute")]
public sealed class AddPrescriptionMedicineRoute : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(name: "Route", table: "Prescription_Medicine", type: "nvarchar(20)", maxLength: 20, nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "Route", table: "Prescription_Medicine");
    }
}
