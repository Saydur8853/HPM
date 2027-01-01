using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace HPM.Web.Data.Migrations;

/// <summary>
/// Imaging / procedure doctor fees: the operating doctor on each bill line, and each doctor's referral commission
/// or operating fee per category (percent or fixed amount).
/// </summary>
[DbContext(typeof(HpmDbContext))]
[Migration("20270101090000_AddProcedureDoctorFees")]
public sealed class AddProcedureDoctorFees : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(name: "Operating_Doctor_ID", table: "Cash_Memo_Sub_DInvestigation", type: "int", nullable: true);

        migrationBuilder.CreateTable(
            name: "Procedure_Doctor_Fee",
            columns: table => new
            {
                ID = table.Column<int>(type: "int", nullable: false).Annotation("SqlServer:Identity", "1, 1"),
                Doctor_ID = table.Column<int>(type: "int", nullable: false),
                Category_ID = table.Column<int>(type: "int", nullable: false),
                Role = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                Fee_Percent = table.Column<decimal>(type: "numeric(5,2)", nullable: false),
                Fee_Amount = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                Updated_At = table.Column<DateTime>(type: "datetime", nullable: false),
                Updated_By = table.Column<int>(type: "int", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Procedure_Doctor_Fee", x => x.ID);
                table.CheckConstraint("CK_Procedure_Doctor_Fee_Value", "[Fee_Percent] >= 0 AND [Fee_Percent] <= 100 AND [Fee_Amount] >= 0");
            });

        migrationBuilder.CreateIndex(
            name: "IX_Procedure_Doctor_Fee_Doctor_ID_Category_ID_Role",
            table: "Procedure_Doctor_Fee",
            columns: ["Doctor_ID", "Category_ID", "Role"],
            unique: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "Procedure_Doctor_Fee");
        migrationBuilder.DropColumn(name: "Operating_Doctor_ID", table: "Cash_Memo_Sub_DInvestigation");
    }
}
