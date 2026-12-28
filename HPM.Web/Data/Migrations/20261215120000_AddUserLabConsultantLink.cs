using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace HPM.Web.Data.Migrations;

/// <summary>Links a Lab Technician / Biochemist account to the Lab Consultant they sign reports as.</summary>
[DbContext(typeof(HpmDbContext))]
[Migration("20261215120000_AddUserLabConsultantLink")]
public sealed class AddUserLabConsultantLink : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "Lab_Consultant_ID",
            table: "AspNetUsers",
            type: "int",
            nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "Lab_Consultant_ID",
            table: "AspNetUsers");
    }
}
