using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace HPM.Web.Data.Migrations;

/// <summary>
/// Discount campaigns: the name, validity, discounts and use limit are set once on the campaign and its cards are made
/// under it. Cards made before get a campaign for each campaign name, with the terms of its newest card.
/// </summary>
[DbContext(typeof(HpmDbContext))]
[Migration("20261226090000_AddDiscountCampaigns")]
public sealed class AddDiscountCampaigns : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "Discount_Campaign",
            columns: table => new
            {
                ID = table.Column<int>(type: "int", nullable: false).Annotation("SqlServer:Identity", "1, 1"),
                Name = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: false),
                Valid_From = table.Column<DateTime>(type: "date", nullable: false),
                Valid_To = table.Column<DateTime>(type: "date", nullable: false),
                Use_Limit = table.Column<int>(type: "int", nullable: true),
                Created_At = table.Column<DateTime>(type: "datetime2", nullable: false),
                Created_By = table.Column<int>(type: "int", nullable: false)
            },
            constraints: table => table.PrimaryKey("PK_Discount_Campaign", x => x.ID));

        migrationBuilder.CreateTable(
            name: "Discount_Campaign_Rate",
            columns: table => new
            {
                ID = table.Column<int>(type: "int", nullable: false).Annotation("SqlServer:Identity", "1, 1"),
                Campaign_ID = table.Column<int>(type: "int", nullable: false),
                Label = table.Column<string>(type: "nvarchar(60)", maxLength: 60, nullable: false),
                Category_IDs = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                Discount_Type = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: false),
                Discount_Value = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                Sort_Order = table.Column<int>(type: "int", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Discount_Campaign_Rate", x => x.ID);
                table.ForeignKey(
                    name: "FK_Discount_Campaign_Rate_Discount_Campaign_Campaign_ID",
                    column: x => x.Campaign_ID,
                    principalTable: "Discount_Campaign",
                    principalColumn: "ID",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.AddColumn<int>(name: "Campaign_ID", table: "Discount_Card", type: "int", nullable: true);

        migrationBuilder.CreateIndex(name: "IX_Discount_Campaign_Name", table: "Discount_Campaign", column: "Name");
        migrationBuilder.CreateIndex(name: "IX_Discount_Campaign_Rate_Campaign_ID", table: "Discount_Campaign_Rate", column: "Campaign_ID");
        migrationBuilder.CreateIndex(name: "IX_Discount_Card_Campaign_ID", table: "Discount_Card", column: "Campaign_ID");
        migrationBuilder.AddForeignKey(
            name: "FK_Discount_Card_Discount_Campaign_Campaign_ID",
            table: "Discount_Card",
            column: "Campaign_ID",
            principalTable: "Discount_Campaign",
            principalColumn: "ID",
            onDelete: ReferentialAction.Restrict);

        // One campaign per campaign name already on cards, with the terms of that name's newest card.
        migrationBuilder.Sql(@"
INSERT INTO Discount_Campaign (Name, Valid_From, Valid_To, Use_Limit, Created_At, Created_By)
SELECT c.Campaign_Name, c.Valid_From, c.Valid_To, c.Use_Limit, c.Created_At, c.Created_By
FROM Discount_Card c
WHERE c.ID = (SELECT MAX(x.ID) FROM Discount_Card x WHERE x.Campaign_Name = c.Campaign_Name);

INSERT INTO Discount_Campaign_Rate (Campaign_ID, Label, Category_IDs, Discount_Type, Discount_Value, Sort_Order)
SELECT p.ID, r.Label, r.Category_IDs, r.Discount_Type, r.Discount_Value, r.Sort_Order
FROM Discount_Campaign p
JOIN Discount_Card_Rate r ON r.Card_ID = (SELECT MAX(x.ID) FROM Discount_Card x WHERE x.Campaign_Name = p.Name);

UPDATE c SET Campaign_ID = p.ID
FROM Discount_Card c JOIN Discount_Campaign p ON p.Name = c.Campaign_Name;");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(name: "FK_Discount_Card_Discount_Campaign_Campaign_ID", table: "Discount_Card");
        migrationBuilder.DropIndex(name: "IX_Discount_Card_Campaign_ID", table: "Discount_Card");
        migrationBuilder.DropColumn(name: "Campaign_ID", table: "Discount_Card");
        migrationBuilder.DropTable(name: "Discount_Campaign_Rate");
        migrationBuilder.DropTable(name: "Discount_Campaign");
    }
}
