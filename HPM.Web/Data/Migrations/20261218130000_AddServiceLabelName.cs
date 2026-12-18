using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace HPM.Web.Data.Migrations;

/// <summary>A test's short name for tube labels (e.g. CBC, S.Creat). Empty: the label makes a short form from the name.</summary>
[DbContext(typeof(HpmDbContext))]
[Migration("20261218130000_AddServiceLabelName")]
public sealed class AddServiceLabelName : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.AddColumn<string>(name: "Label_Name", table: "Service", type: "nvarchar(40)", maxLength: 40, nullable: true);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropColumn(name: "Label_Name", table: "Service");
}
