using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace HPM.Web.Data.Migrations;

[DbContext(typeof(HpmDbContext))]
[Migration("20261207120000_AddAppointmentAddress")]
public sealed class AddAppointmentAddress : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        IF COL_LENGTH(N'dbo.Doctor_Appointment', N'Address') IS NULL
            ALTER TABLE [dbo].[Doctor_Appointment] ADD [Address] nvarchar(500) NULL;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropColumn(name: "Address", table: "Doctor_Appointment");
}
