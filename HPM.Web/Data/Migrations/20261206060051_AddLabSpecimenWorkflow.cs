using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable
namespace HPM.Web.Data.Migrations
{
    public partial class AddLabSpecimenWorkflow : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "MemoItemID",
                table: "Lab_Test_Result",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Occurrence",
                table: "Lab_Test_Result",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ParameterID",
                table: "Lab_Test_Result",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "SpecimenID",
                table: "Lab_Test_Result",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "SpecimenID",
                table: "Lab_Gateway_Incoming_Result",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "Lab_Report_Setting",
                columns: table => new
                {
                    ServiceID = table.Column<int>(type: "int", nullable: false),
                    Department = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Lab_Report_Setting", x => x.ServiceID);
                    table.ForeignKey(
                        name: "FK_Lab_Report_Setting_Service_ServiceID",
                        column: x => x.ServiceID,
                        principalTable: "Service",
                        principalColumn: "ID",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Lab_Specimen",
                columns: table => new
                {
                    ID = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    MemoID = table.Column<long>(type: "bigint", nullable: false),
                    PatientID = table.Column<string>(type: "nvarchar(11)", maxLength: 11, nullable: false),
                    SpecimenType = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Status = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    ParentID = table.Column<long>(type: "bigint", nullable: true),
                    ReplacesID = table.Column<long>(type: "bigint", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CollectedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    CollectedBy = table.Column<int>(type: "int", nullable: true),
                    ReceivedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ReceivedBy = table.Column<int>(type: "int", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Lab_Specimen", x => x.ID);
                    table.ForeignKey(
                        name: "FK_Lab_Specimen_Cash_Memo_DInvestigation_MemoID",
                        column: x => x.MemoID,
                        principalTable: "Cash_Memo_DInvestigation",
                        principalColumn: "ID",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Lab_Specimen_Lab_Specimen_ParentID",
                        column: x => x.ParentID,
                        principalTable: "Lab_Specimen",
                        principalColumn: "ID",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Lab_Specimen_Lab_Specimen_ReplacesID",
                        column: x => x.ReplacesID,
                        principalTable: "Lab_Specimen",
                        principalColumn: "ID",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Lab_Specimen_Event",
                columns: table => new
                {
                    ID = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    SpecimenID = table.Column<long>(type: "bigint", nullable: false),
                    Action = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                    UserID = table.Column<int>(type: "int", nullable: false),
                    At = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Lab_Specimen_Event", x => x.ID);
                    table.ForeignKey(
                        name: "FK_Lab_Specimen_Event_Lab_Specimen_SpecimenID",
                        column: x => x.SpecimenID,
                        principalTable: "Lab_Specimen",
                        principalColumn: "ID",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Lab_Specimen_Test",
                columns: table => new
                {
                    ID = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    SpecimenID = table.Column<long>(type: "bigint", nullable: false),
                    MemoItemID = table.Column<long>(type: "bigint", nullable: false),
                    ServiceID = table.Column<int>(type: "int", nullable: false),
                    Occurrence = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Lab_Specimen_Test", x => x.ID);
                    table.ForeignKey(
                        name: "FK_Lab_Specimen_Test_Cash_Memo_Sub_DInvestigation_MemoItemID",
                        column: x => x.MemoItemID,
                        principalTable: "Cash_Memo_Sub_DInvestigation",
                        principalColumn: "ID",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Lab_Specimen_Test_Lab_Specimen_SpecimenID",
                        column: x => x.SpecimenID,
                        principalTable: "Lab_Specimen",
                        principalColumn: "ID",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Lab_Test_Result_SpecimenID",
                table: "Lab_Test_Result",
                column: "SpecimenID");

            migrationBuilder.CreateIndex(
                name: "IX_Lab_Specimen_MemoID_Status",
                table: "Lab_Specimen",
                columns: new[] { "MemoID", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_Lab_Specimen_ParentID",
                table: "Lab_Specimen",
                column: "ParentID");

            migrationBuilder.CreateIndex(
                name: "IX_Lab_Specimen_ReplacesID",
                table: "Lab_Specimen",
                column: "ReplacesID");

            migrationBuilder.CreateIndex(
                name: "IX_Lab_Specimen_Event_SpecimenID_At",
                table: "Lab_Specimen_Event",
                columns: new[] { "SpecimenID", "At" });

            migrationBuilder.CreateIndex(
                name: "IX_Lab_Specimen_Test_MemoItemID",
                table: "Lab_Specimen_Test",
                column: "MemoItemID");

            migrationBuilder.CreateIndex(
                name: "IX_Lab_Specimen_Test_SpecimenID_MemoItemID_Occurrence",
                table: "Lab_Specimen_Test",
                columns: new[] { "SpecimenID", "MemoItemID", "Occurrence" },
                unique: true);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Lab_Report_Setting");

            migrationBuilder.DropTable(
                name: "Lab_Specimen_Event");

            migrationBuilder.DropTable(
                name: "Lab_Specimen_Test");

            migrationBuilder.DropTable(
                name: "Lab_Specimen");

            migrationBuilder.DropIndex(
                name: "IX_Lab_Test_Result_SpecimenID",
                table: "Lab_Test_Result");

            migrationBuilder.DropColumn(
                name: "MemoItemID",
                table: "Lab_Test_Result");

            migrationBuilder.DropColumn(
                name: "Occurrence",
                table: "Lab_Test_Result");

            migrationBuilder.DropColumn(
                name: "ParameterID",
                table: "Lab_Test_Result");

            migrationBuilder.DropColumn(
                name: "SpecimenID",
                table: "Lab_Test_Result");

            migrationBuilder.DropColumn(
                name: "SpecimenID",
                table: "Lab_Gateway_Incoming_Result");
        }
    }
}
