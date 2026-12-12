using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace HPM.Web.Data.Migrations;

[DbContext(typeof(HpmDbContext))]
[Migration("20261212161633_AddDiagnosticRooms")]
public sealed class AddDiagnosticRooms : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "Diagnostic_Room",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                Location = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Diagnostic_Room", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "Diagnostic_Room_Assignment",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                RoomId = table.Column<int>(type: "int", nullable: false),
                CodePrefix = table.Column<string>(type: "nvarchar(3)", maxLength: 3, nullable: true),
                ServiceId = table.Column<int>(type: "int", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Diagnostic_Room_Assignment", x => x.Id);
                table.CheckConstraint("CK_Diagnostic_Room_Assignment_Target", "([ServiceId] IS NOT NULL AND [CodePrefix] IS NULL) OR ([ServiceId] IS NULL AND [CodePrefix] IS NOT NULL AND [CodePrefix] IN (N'PAT', N'IMG', N'SPL'))");
                table.ForeignKey(
                    name: "FK_Diagnostic_Room_Assignment_Diagnostic_Room_RoomId",
                    column: x => x.RoomId,
                    principalTable: "Diagnostic_Room",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_Diagnostic_Room_Assignment_Service_ServiceId",
                    column: x => x.ServiceId,
                    principalTable: "Service",
                    principalColumn: "ID",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Diagnostic_Room_Assignment_CodePrefix",
            table: "Diagnostic_Room_Assignment",
            column: "CodePrefix",
            unique: true,
            filter: "[CodePrefix] IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "IX_Diagnostic_Room_Assignment_RoomId",
            table: "Diagnostic_Room_Assignment",
            column: "RoomId");

        migrationBuilder.CreateIndex(
            name: "IX_Diagnostic_Room_Assignment_ServiceId",
            table: "Diagnostic_Room_Assignment",
            column: "ServiceId",
            unique: true,
            filter: "[ServiceId] IS NOT NULL");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable("Diagnostic_Room_Assignment");
        migrationBuilder.DropTable("Diagnostic_Room");
    }
}
