using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace HPM.Web.Data.Migrations;

/// <summary>Doctor categories become a managed list (Doctor_Category), and the doctor's category
/// (Doctors_Profile.Attachment) widens from 10 to 50 characters: "Residential" and "Contractual" did not fit.</summary>
[DbContext(typeof(HpmDbContext))]
[Migration("20261216120000_AddDoctorCategories")]
public sealed class AddDoctorCategories : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AlterColumn<string>(
            name: "Attachment",
            table: "Doctors_Profile",
            type: "nvarchar(50)",
            maxLength: 50,
            nullable: true,
            defaultValue: "Temporary",
            oldClrType: typeof(string),
            oldType: "nvarchar(10)",
            oldMaxLength: 10,
            oldNullable: true,
            oldDefaultValue: "Temporary");

        migrationBuilder.CreateTable(
            name: "Doctor_Category",
            columns: table => new
            {
                ID = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                Name = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                Sort_Order = table.Column<int>(type: "int", nullable: false),
                Is_Active = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table => table.PrimaryKey("PK_Doctor_Category", x => x.ID));

        var defaults = new[] { "Permanent", "Residential", "Contractual", "Visiting", "Consultant", "Temporary" };
        for (var i = 0; i < defaults.Length; i++)
            migrationBuilder.InsertData(
                table: "Doctor_Category",
                columns: new[] { "Name", "Sort_Order", "Is_Active" },
                columnTypes: new[] { "nvarchar(50)", "int", "bit" },
                values: new object[] { defaults[i], i + 1, true });
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "Doctor_Category");
        migrationBuilder.AlterColumn<string>(
            name: "Attachment",
            table: "Doctors_Profile",
            type: "nvarchar(10)",
            maxLength: 10,
            nullable: true,
            defaultValue: "Temporary",
            oldClrType: typeof(string),
            oldType: "nvarchar(50)",
            oldMaxLength: 50,
            oldNullable: true,
            oldDefaultValue: "Temporary");
    }
}
