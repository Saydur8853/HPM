using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace HPM.Web.Data.Migrations;

/// <summary>Pathology departments a Lab Technician / Biochemist works in; null = every department.</summary>
[DbContext(typeof(HpmDbContext))]
[Migration("20261215140000_AddUserLabDepartments")]
public sealed class AddUserLabDepartments : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "Lab_Departments",
            table: "AspNetUsers",
            type: "nvarchar(500)",
            maxLength: 500,
            nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "Lab_Departments",
            table: "AspNetUsers");
    }
}
