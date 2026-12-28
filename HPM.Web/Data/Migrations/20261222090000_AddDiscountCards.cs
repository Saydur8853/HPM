using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace HPM.Web.Data.Migrations;

/// <summary>
/// Discount cards (DC70000001…): campaign, validity, discount and use limit; the patient a card is linked to at
/// registration; and each card's history (linked, used).
/// </summary>
[DbContext(typeof(HpmDbContext))]
[Migration("20261222090000_AddDiscountCards")]
public sealed class AddDiscountCards : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "Discount_Card",
            columns: table => new
            {
                ID = table.Column<int>(type: "int", nullable: false).Annotation("SqlServer:Identity", "1, 1"),
                Card_No = table.Column<string>(type: "nvarchar(12)", maxLength: 12, nullable: false),
                Campaign_Name = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: false),
                Valid_From = table.Column<DateTime>(type: "date", nullable: false),
                Valid_To = table.Column<DateTime>(type: "date", nullable: false),
                Discount_Type = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: false),
                Discount_Value = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                Use_Limit = table.Column<int>(type: "int", nullable: true),
                Patient_ID = table.Column<string>(type: "nvarchar(11)", maxLength: 11, nullable: true),
                Linked_At = table.Column<DateTime>(type: "datetime2", nullable: true),
                Linked_By = table.Column<int>(type: "int", nullable: true),
                Created_At = table.Column<DateTime>(type: "datetime2", nullable: false),
                Created_By = table.Column<int>(type: "int", nullable: false),
                Copied_From_ID = table.Column<int>(type: "int", nullable: true)
            },
            constraints: table => table.PrimaryKey("PK_Discount_Card", x => x.ID));

        migrationBuilder.CreateTable(
            name: "Discount_Card_Use",
            columns: table => new
            {
                ID = table.Column<long>(type: "bigint", nullable: false).Annotation("SqlServer:Identity", "1, 1"),
                Card_ID = table.Column<int>(type: "int", nullable: false),
                Action = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                Patient_ID = table.Column<string>(type: "nvarchar(11)", maxLength: 11, nullable: true),
                User_ID = table.Column<int>(type: "int", nullable: false),
                At = table.Column<DateTime>(type: "datetime2", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Discount_Card_Use", x => x.ID);
                table.ForeignKey(
                    name: "FK_Discount_Card_Use_Discount_Card_Card_ID",
                    column: x => x.Card_ID,
                    principalTable: "Discount_Card",
                    principalColumn: "ID",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(name: "IX_Discount_Card_Card_No", table: "Discount_Card", column: "Card_No", unique: true);
        migrationBuilder.CreateIndex(name: "IX_Discount_Card_Patient_ID", table: "Discount_Card", column: "Patient_ID");
        migrationBuilder.CreateIndex(name: "IX_Discount_Card_Use_Card_ID_At", table: "Discount_Card_Use", columns: ["Card_ID", "At"]);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "Discount_Card_Use");
        migrationBuilder.DropTable(name: "Discount_Card");
    }
}
