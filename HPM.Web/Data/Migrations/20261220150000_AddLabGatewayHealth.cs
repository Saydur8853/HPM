using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace HPM.Web.Data.Migrations;

/// <summary>
/// Each lab PC's gateway checks itself once a minute (network, analyzers, database, HPM Sync) and sends the result;
/// HPM keeps the latest one per lab PC for the App Owner's Lab Gateway Status page.
/// </summary>
[DbContext(typeof(HpmDbContext))]
[Migration("20261220150000_AddLabGatewayHealth")]
public sealed class AddLabGatewayHealth : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "Lab_Gateway_Health",
            columns: table => new
            {
                GatewayID = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                ReportedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                Version = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                MachineName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                Overall = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: false),
                ReportJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                RemoteAddress = table.Column<string>(type: "nvarchar(45)", maxLength: 45, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Lab_Gateway_Health", x => x.GatewayID);
                table.ForeignKey(
                    name: "FK_Lab_Gateway_Health_Lab_Gateway_Client_GatewayID",
                    column: x => x.GatewayID,
                    principalTable: "Lab_Gateway_Client",
                    principalColumn: "ID",
                    onDelete: ReferentialAction.Cascade);
            });
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropTable(name: "Lab_Gateway_Health");
}
