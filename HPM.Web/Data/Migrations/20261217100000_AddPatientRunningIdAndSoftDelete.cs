using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace HPM.Web.Data.Migrations;

/// <summary>
/// New patients get a running Patient ID (P0000000001, P0000000002, ...) from a counter that never goes back, so a
/// number is never handed out twice and a missing number always means a deleted patient. Deleting a patient now
/// keeps the row, marked with who deleted it, when and why. Patient IDs issued before this keep their old format.
/// </summary>
[DbContext(typeof(HpmDbContext))]
[Migration("20261217100000_AddPatientRunningIdAndSoftDelete")]
public sealed class AddPatientRunningIdAndSoftDelete : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(name: "Is_Deleted", table: "Registration", type: "bit", nullable: false, defaultValue: false);
        migrationBuilder.AddColumn<DateTime>(name: "Deleted_At", table: "Registration", type: "datetime", nullable: true);
        migrationBuilder.AddColumn<string>(name: "Deleted_By", table: "Registration", type: "nvarchar(100)", maxLength: 100, nullable: true);
        migrationBuilder.AddColumn<string>(name: "Delete_Reason", table: "Registration", type: "nvarchar(300)", maxLength: 300, nullable: true);

        migrationBuilder.CreateTable(
            name: "Number_Counter",
            columns: table => new
            {
                Name = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                Last_Value = table.Column<long>(type: "bigint", nullable: false)
            },
            constraints: table => table.PrimaryKey("PK_Number_Counter", x => x.Name));

        // The generator also skips any number some older record already uses, so starting at zero is safe.
        // Column types are given because this hand-written migration has no target model to read them from.
        migrationBuilder.InsertData(table: "Number_Counter", columns: ["Name", "Last_Value"], columnTypes: ["nvarchar(50)", "bigint"],
            values: new object[] { "PatientID", 0L });
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "Number_Counter");
        migrationBuilder.DropColumn(name: "Delete_Reason", table: "Registration");
        migrationBuilder.DropColumn(name: "Deleted_By", table: "Registration");
        migrationBuilder.DropColumn(name: "Deleted_At", table: "Registration");
        migrationBuilder.DropColumn(name: "Is_Deleted", table: "Registration");
    }
}
