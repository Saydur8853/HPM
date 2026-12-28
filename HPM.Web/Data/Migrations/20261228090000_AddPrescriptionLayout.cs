using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace HPM.Web.Data.Migrations;

/// <summary>
/// A doctor's own prescription page (canvas): the blocks and where they sit on the paper, one per doctor.
/// </summary>
[DbContext(typeof(HpmDbContext))]
[Migration("20261228090000_AddPrescriptionLayout")]
public sealed class AddPrescriptionLayout : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "Prescription_Layout",
            columns: table => new
            {
                ID = table.Column<int>(type: "int", nullable: false).Annotation("SqlServer:Identity", "1, 1"),
                Doctor_ID = table.Column<int>(type: "int", nullable: false),
                Layout_Json = table.Column<string>(type: "nvarchar(max)", nullable: false),
                Background_Image = table.Column<string>(type: "nvarchar(max)", nullable: true),
                Updated_At = table.Column<DateTime>(type: "datetime2", nullable: false),
                Updated_By = table.Column<int>(type: "int", nullable: false)
            },
            constraints: table => table.PrimaryKey("PK_Prescription_Layout", x => x.ID));

        migrationBuilder.CreateIndex(name: "IX_Prescription_Layout_Doctor_ID", table: "Prescription_Layout", column: "Doctor_ID", unique: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "Prescription_Layout");
    }
}
