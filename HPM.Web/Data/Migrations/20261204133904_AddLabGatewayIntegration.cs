using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HPM.Web.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddLabGatewayIntegration : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Lab_Gateway_Client",
                columns: table => new
                {
                    ID = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    TokenHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Enabled = table.Column<bool>(type: "bit", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    LastSeenAt = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Lab_Gateway_Client", x => x.ID);
                });

            migrationBuilder.CreateTable(
                name: "Lab_Gateway_Incoming_Result",
                columns: table => new
                {
                    ID = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    GatewayID = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EventID = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PayloadHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    DeviceID = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    SampleID = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    TestCode = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Value = table.Column<string>(type: "nvarchar(4000)", maxLength: 4000, nullable: false),
                    Unit = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    ReferenceRange = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Flag = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    CompletedAtRaw = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    SourceStatus = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    Status = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    Detail = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                    ReceivedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ReviewedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ReviewedBy = table.Column<int>(type: "int", nullable: true),
                    MemoID = table.Column<long>(type: "bigint", nullable: true),
                    ServiceID = table.Column<int>(type: "int", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Lab_Gateway_Incoming_Result", x => x.ID);
                    table.ForeignKey("FK_Lab_Gateway_Incoming_Result_Lab_Gateway_Client_GatewayID", x => x.GatewayID,
                        "Lab_Gateway_Client", "ID", onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Lab_Gateway_Mapping",
                columns: table => new
                {
                    ID = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    GatewayID = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DeviceID = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    TestCode = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    ParameterID = table.Column<int>(type: "int", nullable: false),
                    ServiceID = table.Column<int>(type: "int", nullable: false),
                    ExpectedUnit = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Lab_Gateway_Mapping", x => x.ID);
                    table.ForeignKey("FK_Lab_Gateway_Mapping_Lab_Gateway_Client_GatewayID", x => x.GatewayID,
                        "Lab_Gateway_Client", "ID", onDelete: ReferentialAction.Restrict);
                    table.ForeignKey("FK_Lab_Gateway_Mapping_Lab_Test_Parameter_ParameterID", x => x.ParameterID,
                        "Lab_Test_Parameter", "ID", onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Lab_Gateway_Incoming_Result_GatewayID_EventID",
                table: "Lab_Gateway_Incoming_Result",
                columns: new[] { "GatewayID", "EventID" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Lab_Gateway_Incoming_Result_SampleID",
                table: "Lab_Gateway_Incoming_Result",
                column: "SampleID");

            migrationBuilder.CreateIndex(
                name: "IX_Lab_Gateway_Incoming_Result_Status_ID",
                table: "Lab_Gateway_Incoming_Result",
                columns: new[] { "Status", "ID" });

            migrationBuilder.CreateIndex(
                name: "IX_Lab_Gateway_Mapping_GatewayID_DeviceID_ServiceID_TestCode",
                table: "Lab_Gateway_Mapping",
                columns: new[] { "GatewayID", "DeviceID", "ServiceID", "TestCode" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Lab_Gateway_Mapping_ParameterID",
                table: "Lab_Gateway_Mapping",
                column: "ParameterID");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "Lab_Gateway_Incoming_Result");
            migrationBuilder.DropTable(name: "Lab_Gateway_Mapping");
            migrationBuilder.DropTable(name: "Lab_Gateway_Client");
        }
    }
}
