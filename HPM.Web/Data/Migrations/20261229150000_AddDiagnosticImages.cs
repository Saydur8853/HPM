using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace HPM.Web.Data.Migrations;

/// <summary>
/// Pictures of imaging tests (ultrasound, X-ray ...): uploaded on the imaging report page or sent by the
/// lab PC gateway from a DICOM machine. The bytes live in their own table so lists never read them.
/// </summary>
[DbContext(typeof(HpmDbContext))]
[Migration("20261229150000_AddDiagnosticImages")]
public sealed class AddDiagnosticImages : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "Diagnostic_Image",
            columns: table => new
            {
                ID = table.Column<long>(type: "bigint", nullable: false).Annotation("SqlServer:Identity", "1, 1"),
                Memo_ID = table.Column<long>(type: "bigint", nullable: true),
                Test_ID = table.Column<int>(type: "int", nullable: true),
                Source = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: false),
                File_Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                Content_Type = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                Byte_Size = table.Column<int>(type: "int", nullable: false),
                Width = table.Column<int>(type: "int", nullable: true),
                Height = table.Column<int>(type: "int", nullable: true),
                Caption = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                Show_On_Report = table.Column<bool>(type: "bit", nullable: false, defaultValue: true),
                Sort_Order = table.Column<int>(type: "int", nullable: false),
                Gateway_ID = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                Event_ID = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                Sop_Instance_UID = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                Study_Instance_UID = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                Modality = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: true),
                Device_Name = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                Device_Patient_ID = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                Device_Accession = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                Device_Patient_Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                Study_Description = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                Acquired_At = table.Column<DateTime>(type: "datetime", nullable: true),
                Created_At = table.Column<DateTime>(type: "datetime", nullable: false),
                Created_By = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                Is_Deleted = table.Column<bool>(type: "bit", nullable: false),
                Deleted_At = table.Column<DateTime>(type: "datetime", nullable: true),
                Deleted_By = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true)
            },
            constraints: table => table.PrimaryKey("PK_Diagnostic_Image", x => x.ID));

        migrationBuilder.CreateTable(
            name: "Diagnostic_Image_Data",
            columns: table => new
            {
                Image_ID = table.Column<long>(type: "bigint", nullable: false),
                Bytes = table.Column<byte[]>(type: "varbinary(max)", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Diagnostic_Image_Data", x => x.Image_ID);
                table.ForeignKey("FK_Diagnostic_Image_Data_Diagnostic_Image_Image_ID", x => x.Image_ID, "Diagnostic_Image", "ID", onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(name: "IX_Diagnostic_Image_Memo_ID_Test_ID", table: "Diagnostic_Image", columns: ["Memo_ID", "Test_ID"]);
        migrationBuilder.CreateIndex(name: "IX_Diagnostic_Image_Sop_Instance_UID", table: "Diagnostic_Image", column: "Sop_Instance_UID");
        migrationBuilder.CreateIndex(name: "IX_Diagnostic_Image_Gateway_ID_Event_ID", table: "Diagnostic_Image", columns: ["Gateway_ID", "Event_ID"],
            unique: true, filter: "[Event_ID] IS NOT NULL");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "Diagnostic_Image_Data");
        migrationBuilder.DropTable(name: "Diagnostic_Image");
    }
}
