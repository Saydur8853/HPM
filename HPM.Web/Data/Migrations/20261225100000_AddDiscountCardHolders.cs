using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace HPM.Web.Data.Migrations;

/// <summary>
/// Discount cards: who a card was made out to (name, phone, sex), and every patient it is linked to (a family can
/// share one card). Cards already linked keep their patient as the first holder.
/// </summary>
[DbContext(typeof(HpmDbContext))]
[Migration("20261225100000_AddDiscountCardHolders")]
public sealed class AddDiscountCardHolders : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(name: "Holder_Name", table: "Discount_Card", type: "nvarchar(100)", maxLength: 100, nullable: true);
        migrationBuilder.AddColumn<string>(name: "Holder_Phone", table: "Discount_Card", type: "nvarchar(20)", maxLength: 20, nullable: true);
        migrationBuilder.AddColumn<string>(name: "Holder_Sex", table: "Discount_Card", type: "nvarchar(10)", maxLength: 10, nullable: true);

        migrationBuilder.CreateTable(
            name: "Discount_Card_Holder",
            columns: table => new
            {
                ID = table.Column<long>(type: "bigint", nullable: false).Annotation("SqlServer:Identity", "1, 1"),
                Card_ID = table.Column<int>(type: "int", nullable: false),
                Patient_ID = table.Column<string>(type: "nvarchar(11)", maxLength: 11, nullable: false),
                Linked_At = table.Column<DateTime>(type: "datetime2", nullable: false),
                Linked_By = table.Column<int>(type: "int", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Discount_Card_Holder", x => x.ID);
                table.ForeignKey(
                    name: "FK_Discount_Card_Holder_Discount_Card_Card_ID",
                    column: x => x.Card_ID,
                    principalTable: "Discount_Card",
                    principalColumn: "ID",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(name: "IX_Discount_Card_Holder_Card_ID_Patient_ID", table: "Discount_Card_Holder", columns: ["Card_ID", "Patient_ID"], unique: true);
        migrationBuilder.CreateIndex(name: "IX_Discount_Card_Holder_Patient_ID", table: "Discount_Card_Holder", column: "Patient_ID");

        migrationBuilder.Sql(@"INSERT INTO Discount_Card_Holder (Card_ID, Patient_ID, Linked_At, Linked_By)
SELECT ID, Patient_ID, ISNULL(Linked_At, Created_At), ISNULL(Linked_By, Created_By) FROM Discount_Card WHERE Patient_ID IS NOT NULL;");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "Discount_Card_Holder");
        migrationBuilder.DropColumn(name: "Holder_Sex", table: "Discount_Card");
        migrationBuilder.DropColumn(name: "Holder_Phone", table: "Discount_Card");
        migrationBuilder.DropColumn(name: "Holder_Name", table: "Discount_Card");
    }
}
