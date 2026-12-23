using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace HPM.Web.Data.Migrations;

/// <summary>
/// Report delivery: for each test report on a diagnostic bill, when its printed copy reached the delivery counter
/// from the lab and when it was handed to the patient, and by whom.
/// </summary>
[DbContext(typeof(HpmDbContext))]
[Migration("20261224090000_AddReportDelivery")]
public sealed class AddReportDelivery : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "Report_Delivery",
            columns: table => new
            {
                ID = table.Column<long>(type: "bigint", nullable: false).Annotation("SqlServer:Identity", "1, 1"),
                Memo_ID = table.Column<long>(type: "bigint", nullable: false),
                Service_ID = table.Column<int>(type: "int", nullable: false),
                At_Counter_At = table.Column<DateTime>(type: "datetime2", nullable: true),
                At_Counter_By = table.Column<int>(type: "int", nullable: true),
                Delivered_At = table.Column<DateTime>(type: "datetime2", nullable: true),
                Delivered_By = table.Column<int>(type: "int", nullable: true)
            },
            constraints: table => table.PrimaryKey("PK_Report_Delivery", x => x.ID));

        migrationBuilder.CreateIndex(name: "IX_Report_Delivery_Memo_ID_Service_ID", table: "Report_Delivery", columns: ["Memo_ID", "Service_ID"], unique: true);
        migrationBuilder.CreateIndex(name: "IX_Report_Delivery_At_Counter_At", table: "Report_Delivery", column: "At_Counter_At");
        migrationBuilder.CreateIndex(name: "IX_Report_Delivery_Delivered_At", table: "Report_Delivery", column: "Delivered_At");
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropTable(name: "Report_Delivery");
}
