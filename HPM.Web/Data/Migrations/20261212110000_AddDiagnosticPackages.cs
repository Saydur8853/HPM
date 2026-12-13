using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace HPM.Web.Data.Migrations;

[DbContext(typeof(HpmDbContext))]
[Migration("20261212110000_AddDiagnosticPackages")]
public sealed class AddDiagnosticPackages : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        const string billItems = "Cash_Memo_Sub_DInvestigation";
        migrationBuilder.DropCheckConstraint("CK_Cash_Memo_Sub_DInvestigation_Amounts", billItems);
        migrationBuilder.AlterColumn<decimal>("Rate", billItems, type: "numeric(20,2)", nullable: false, oldClrType: typeof(decimal), oldType: "numeric(18,0)");
        migrationBuilder.AddCheckConstraint("CK_Cash_Memo_Sub_DInvestigation_Amounts", billItems, "[Rate] >= 0 AND [Quantity] > 0");
        migrationBuilder.AddColumn<int>("PackageId", billItems, type: "int", nullable: true);
        migrationBuilder.AddColumn<string>("PackageName", billItems, type: "nvarchar(120)", maxLength: 120, nullable: true);

        migrationBuilder.CreateTable(
            name: "Diagnostic_Package",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false).Annotation("SqlServer:Identity", "1, 1"),
                Name = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                Fee = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                IsActive = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Diagnostic_Package", x => x.Id);
                table.CheckConstraint("CK_Diagnostic_Package_Fee", "[Fee] >= 0");
            });

        migrationBuilder.CreateTable(
            name: "Diagnostic_Package_Item",
            columns: table => new
            {
                PackageId = table.Column<int>(type: "int", nullable: false),
                ServiceId = table.Column<int>(type: "int", nullable: false),
                Quantity = table.Column<int>(type: "int", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Diagnostic_Package_Item", x => new { x.PackageId, x.ServiceId });
                table.CheckConstraint("CK_Diagnostic_Package_Item_Quantity", "[Quantity] > 0");
                table.ForeignKey("FK_Diagnostic_Package_Item_Diagnostic_Package_PackageId", x => x.PackageId, "Diagnostic_Package", "Id", onDelete: ReferentialAction.Cascade);
                table.ForeignKey("FK_Diagnostic_Package_Item_Service_ServiceId", x => x.ServiceId, "Service", "ID", onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex("IX_Diagnostic_Package_Name", "Diagnostic_Package", "Name", unique: true);
        migrationBuilder.CreateIndex("IX_Diagnostic_Package_Item_ServiceId", "Diagnostic_Package_Item", "ServiceId");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        const string billItems = "Cash_Memo_Sub_DInvestigation";
        migrationBuilder.DropTable("Diagnostic_Package_Item");
        migrationBuilder.DropTable("Diagnostic_Package");
        migrationBuilder.DropColumn("PackageName", billItems);
        migrationBuilder.DropColumn("PackageId", billItems);
        migrationBuilder.DropCheckConstraint("CK_Cash_Memo_Sub_DInvestigation_Amounts", billItems);
        migrationBuilder.AlterColumn<decimal>("Rate", billItems, type: "numeric(18,0)", nullable: false, oldClrType: typeof(decimal), oldType: "numeric(20,2)");
        migrationBuilder.AddCheckConstraint("CK_Cash_Memo_Sub_DInvestigation_Amounts", billItems, "[Rate] >= 0 AND [Quantity] > 0");
    }
}
