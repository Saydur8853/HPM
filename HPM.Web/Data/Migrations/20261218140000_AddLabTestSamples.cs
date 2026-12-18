using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace HPM.Web.Data.Migrations;

/// <summary>
/// Tests taken in several samples, each in its own tube (OGTT: Fasting, 1 h, 2 h; HOMA-IR: Insulin in Red, Glucose in
/// Gray), and the sample a tube holds for such a test.
/// </summary>
[DbContext(typeof(HpmDbContext))]
[Migration("20261218140000_AddLabTestSamples")]
public sealed class AddLabTestSamples : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(name: "SampleNo", table: "Lab_Specimen_Test", type: "int", nullable: false, defaultValue: 1);

        migrationBuilder.CreateTable(
            name: "Lab_Test_Sample",
            columns: table => new
            {
                ID = table.Column<int>(type: "int", nullable: false).Annotation("SqlServer:Identity", "1, 1"),
                ServiceID = table.Column<int>(type: "int", nullable: false),
                SortOrder = table.Column<int>(type: "int", nullable: false),
                Label = table.Column<string>(type: "nvarchar(60)", maxLength: 60, nullable: false),
                MaterialID = table.Column<int>(type: "int", nullable: true),
                NewDraw = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table => table.PrimaryKey("PK_Lab_Test_Sample", x => x.ID));

        migrationBuilder.CreateIndex(name: "IX_Lab_Test_Sample_ServiceID_SortOrder", table: "Lab_Test_Sample", columns: ["ServiceID", "SortOrder"]);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "Lab_Test_Sample");
        migrationBuilder.DropColumn(name: "SampleNo", table: "Lab_Specimen_Test");
    }
}
