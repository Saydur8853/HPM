using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace HPM.Web.Data.Migrations;

/// <summary>The pad pictures of page 2 and later pages, one row per page, for a doctor whose pad has more than one page.</summary>
[DbContext(typeof(HpmDbContext))]
[Migration("20261230120000_AddPrescriptionLayoutPictures")]
public sealed class AddPrescriptionLayoutPictures : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "Prescription_Layout_Picture",
            columns: table => new
            {
                ID = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                Doctor_ID = table.Column<int>(type: "int", nullable: false),
                Page_No = table.Column<int>(type: "int", nullable: false),
                Image = table.Column<string>(type: "nvarchar(max)", nullable: false)
            },
            constraints: table => table.PrimaryKey("PK_Prescription_Layout_Picture", x => x.ID));

        migrationBuilder.CreateIndex(
            name: "IX_Prescription_Layout_Picture_Doctor_ID_Page_No",
            table: "Prescription_Layout_Picture",
            columns: ["Doctor_ID", "Page_No"],
            unique: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "Prescription_Layout_Picture");
    }
}
