using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace HPM.Web.Data.Migrations;

/// <summary>Manage Technologists moves from App_Data/lab-technologists.json into the database, with details,
/// a signature and the user account each technologist signs in with.</summary>
[DbContext(typeof(HpmDbContext))]
[Migration("20261216100000_AddLabTechnologists")]
public sealed class AddLabTechnologists : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "Lab_Technologist",
            columns: table => new
            {
                ID = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                Designation = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                Department = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                Others = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                Signature = table.Column<byte[]>(type: "varbinary(max)", nullable: true),
                User_ID = table.Column<int>(type: "int", nullable: true),
                Is_Active = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table => table.PrimaryKey("PK_Lab_Technologist", x => x.ID));
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "Lab_Technologist");
    }
}
