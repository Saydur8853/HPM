using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace HPM.Web.Data.Migrations;

/// <summary>
/// A discount card can carry several discounts, one per group of service categories (Imaging 10%, Pathology 20% …).
/// Each existing card keeps its one discount as "All services".
/// </summary>
[DbContext(typeof(HpmDbContext))]
[Migration("20261223090000_AddDiscountCardRates")]
public sealed class AddDiscountCardRates : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "Discount_Card_Rate",
            columns: table => new
            {
                ID = table.Column<int>(type: "int", nullable: false).Annotation("SqlServer:Identity", "1, 1"),
                Card_ID = table.Column<int>(type: "int", nullable: false),
                Label = table.Column<string>(type: "nvarchar(60)", maxLength: 60, nullable: false),
                Category_IDs = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                Discount_Type = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: false),
                Discount_Value = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                Sort_Order = table.Column<int>(type: "int", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Discount_Card_Rate", x => x.ID);
                table.ForeignKey("FK_Discount_Card_Rate_Discount_Card_Card_ID", x => x.Card_ID, "Discount_Card", "ID", onDelete: ReferentialAction.Cascade);
            });
        migrationBuilder.CreateIndex(name: "IX_Discount_Card_Rate_Card_ID", table: "Discount_Card_Rate", column: "Card_ID");
        migrationBuilder.Sql("""
            INSERT INTO Discount_Card_Rate (Card_ID, Label, Category_IDs, Discount_Type, Discount_Value, Sort_Order)
            SELECT ID, N'All services', N'', Discount_Type, Discount_Value, 1 FROM Discount_Card;
            """);
        migrationBuilder.DropColumn(name: "Discount_Type", table: "Discount_Card");
        migrationBuilder.DropColumn(name: "Discount_Value", table: "Discount_Card");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(name: "Discount_Type", table: "Discount_Card", type: "nvarchar(10)", maxLength: 10, nullable: false, defaultValue: "Percent");
        migrationBuilder.AddColumn<decimal>(name: "Discount_Value", table: "Discount_Card", type: "decimal(18,2)", precision: 18, scale: 2, nullable: false, defaultValue: 0m);
        migrationBuilder.Sql("""
            UPDATE c SET Discount_Type = r.Discount_Type, Discount_Value = r.Discount_Value
            FROM Discount_Card c CROSS APPLY (SELECT TOP 1 Discount_Type, Discount_Value FROM Discount_Card_Rate WHERE Card_ID = c.ID ORDER BY Sort_Order, ID) r;
            """);
        migrationBuilder.DropTable(name: "Discount_Card_Rate");
    }
}
