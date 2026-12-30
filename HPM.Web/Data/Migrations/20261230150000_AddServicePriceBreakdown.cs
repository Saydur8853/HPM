using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace HPM.Web.Data.Migrations;

/// <summary>How a combined test's price is made up (e.g. "CBC, ESR" 600 = CBC 400 + ESR 200), printed on the bill.</summary>
[DbContext(typeof(HpmDbContext))]
[Migration("20261230150000_AddServicePriceBreakdown")]
public sealed class AddServicePriceBreakdown : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(name: "Price_Breakdown", table: "Service", type: "nvarchar(400)", maxLength: 400, nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "Price_Breakdown", table: "Service");
    }
}
