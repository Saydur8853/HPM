using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace HPM.Web.Data.Migrations;

/// <summary>Keeps a referring doctor typed by hand (not in the doctors list) on a diagnostic bill.</summary>
[DbContext(typeof(HpmDbContext))]
[Migration("20261216140000_AddDiagnosticReferredByName")]
public sealed class AddDiagnosticReferredByName : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "Referred_By_Name",
            table: "Cash_Memo_DInvestigation",
            type: "nvarchar(100)",
            maxLength: 100,
            nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "Referred_By_Name",
            table: "Cash_Memo_DInvestigation");
    }
}
