using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace HPM.Web.Data.Migrations;

/// <summary>
/// Why the patient comes to the doctor (New, FollowUp or Report): noted on the appointment, carried to the visit,
/// and taken from the OPD ticket's type. Older rows have none and count as new.
/// </summary>
[DbContext(typeof(HpmDbContext))]
[Migration("20261228100000_AddVisitPurpose")]
public sealed class AddVisitPurpose : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(name: "Visit_Purpose", table: "Doctor_Appointment", type: "nvarchar(20)", maxLength: 20, nullable: true);
        migrationBuilder.AddColumn<string>(name: "Visit_Purpose", table: "Patient_Encounter", type: "nvarchar(20)", maxLength: 20, nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "Visit_Purpose", table: "Patient_Encounter");
        migrationBuilder.DropColumn(name: "Visit_Purpose", table: "Doctor_Appointment");
    }
}
