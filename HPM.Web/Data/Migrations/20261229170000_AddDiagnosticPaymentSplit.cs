using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace HPM.Web.Data.Migrations;

/// <summary>A diagnostic bill paid with more than one method at the counter (e.g. Card + Cash).</summary>
[DbContext(typeof(HpmDbContext))]
[Migration("20261229170000_AddDiagnosticPaymentSplit")]
public sealed class AddDiagnosticPaymentSplit : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "Payment_Split",
            table: "Cash_Memo_DInvestigation",
            type: "nvarchar(400)",
            maxLength: 400,
            nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "Payment_Split",
            table: "Cash_Memo_DInvestigation");
    }
}
