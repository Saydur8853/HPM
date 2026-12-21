using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace HPM.Web.Data.Migrations;

/// <summary>
/// Check By / Finalize By picked for someone else: the user who picked the name is kept beside it, so the app can show
/// "Habiba > Saddam" and an inquiry can see who used whose name. The report itself prints only the name picked.
/// </summary>
[DbContext(typeof(HpmDbContext))]
[Migration("20261221090000_AddSignoffProxy")]
public sealed class AddSignoffProxy : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(name: "Check_By_Proxy_User_ID", table: "Lab_Sample_Collection", type: "int", nullable: true);
        migrationBuilder.AddColumn<int>(name: "Finalize_By_Proxy_User_ID", table: "Lab_Sample_Collection", type: "int", nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "Check_By_Proxy_User_ID", table: "Lab_Sample_Collection");
        migrationBuilder.DropColumn(name: "Finalize_By_Proxy_User_ID", table: "Lab_Sample_Collection");
    }
}
