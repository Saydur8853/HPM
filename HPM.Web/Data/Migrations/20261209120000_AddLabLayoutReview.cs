using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace HPM.Web.Data.Migrations;

/// <summary>Tracks whether a test's report layout (parameters, units, ranges) has been reviewed by a pathologist.</summary>
[DbContext(typeof(HpmDbContext))]
[Migration("20261209120000_AddLabLayoutReview")]
public sealed class AddLabLayoutReview : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        IF COL_LENGTH(N'dbo.Lab_Report_Setting', N'Layout_Status') IS NULL
            ALTER TABLE [dbo].[Lab_Report_Setting] ADD [Layout_Status] nvarchar(20) NULL;
        IF COL_LENGTH(N'dbo.Lab_Report_Setting', N'Layout_Note') IS NULL
            ALTER TABLE [dbo].[Lab_Report_Setting] ADD [Layout_Note] nvarchar(300) NULL;
        IF COL_LENGTH(N'dbo.Lab_Report_Setting', N'Layout_Reviewed_By') IS NULL
            ALTER TABLE [dbo].[Lab_Report_Setting] ADD [Layout_Reviewed_By] int NULL;
        IF COL_LENGTH(N'dbo.Lab_Report_Setting', N'Layout_Reviewed_At') IS NULL
            ALTER TABLE [dbo].[Lab_Report_Setting] ADD [Layout_Reviewed_At] datetime NULL;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        IF COL_LENGTH(N'dbo.Lab_Report_Setting', N'Layout_Reviewed_At') IS NOT NULL ALTER TABLE [dbo].[Lab_Report_Setting] DROP COLUMN [Layout_Reviewed_At];
        IF COL_LENGTH(N'dbo.Lab_Report_Setting', N'Layout_Reviewed_By') IS NOT NULL ALTER TABLE [dbo].[Lab_Report_Setting] DROP COLUMN [Layout_Reviewed_By];
        IF COL_LENGTH(N'dbo.Lab_Report_Setting', N'Layout_Note') IS NOT NULL ALTER TABLE [dbo].[Lab_Report_Setting] DROP COLUMN [Layout_Note];
        IF COL_LENGTH(N'dbo.Lab_Report_Setting', N'Layout_Status') IS NOT NULL ALTER TABLE [dbo].[Lab_Report_Setting] DROP COLUMN [Layout_Status];
        """);
}
