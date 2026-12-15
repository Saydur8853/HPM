using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace HPM.Web.Data.Migrations;

/// <summary>Keeps the bill-level discount % of a diagnostic bill so it reopens as entered.</summary>
[DbContext(typeof(HpmDbContext))]
[Migration("20261215100000_AddDiagnosticBillDiscountPercent")]
public sealed class AddDiagnosticBillDiscountPercent : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<decimal>(
            name: "Bill_Discount_Percent",
            table: "Cash_Memo_DInvestigation",
            type: "numeric(5,2)",
            nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "Bill_Discount_Percent",
            table: "Cash_Memo_DInvestigation");
    }
}
