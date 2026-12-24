using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace HPM.Web.Data.Migrations;

/// <summary>
/// Report delivery: when the lab sent a printed report to the delivery counter, and who sent it.
/// </summary>
[DbContext(typeof(HpmDbContext))]
[Migration("20261225090000_AddReportSentFromLab")]
public sealed class AddReportSentFromLab : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTime>(name: "Sent_At", table: "Report_Delivery", type: "datetime2", nullable: true);
        migrationBuilder.AddColumn<int>(name: "Sent_By", table: "Report_Delivery", type: "int", nullable: true);
        migrationBuilder.CreateIndex(name: "IX_Report_Delivery_Sent_At", table: "Report_Delivery", column: "Sent_At");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(name: "IX_Report_Delivery_Sent_At", table: "Report_Delivery");
        migrationBuilder.DropColumn(name: "Sent_By", table: "Report_Delivery");
        migrationBuilder.DropColumn(name: "Sent_At", table: "Report_Delivery");
    }
}
