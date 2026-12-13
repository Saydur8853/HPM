using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace HPM.Web.Data.Migrations;

[DbContext(typeof(HpmDbContext))]
[Migration("20261213100000_AddDoctorPhotoData")]
public sealed class AddDoctorPhotoData : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "Photo_Data",
            table: "Doctors_Profile",
            type: "nvarchar(max)",
            nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "Photo_Data",
            table: "Doctors_Profile");
    }
}
