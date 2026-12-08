using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace HPM.Web.Data.Migrations;

/// <summary>
/// Report layout and analyzer value conversion: heading / optional report parameters, and per-mapping
/// factor, number format and report unit. Existing rows keep today's behaviour (no heading, factor 1, no conversion).
/// </summary>
[DbContext(typeof(HpmDbContext))]
[Migration("20261208110000_AddLabReportConversion")]
public sealed class AddLabReportConversion : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        IF COL_LENGTH(N'dbo.Lab_Test_Parameter', N'Is_Heading') IS NULL
            ALTER TABLE [dbo].[Lab_Test_Parameter] ADD [Is_Heading] bit NOT NULL CONSTRAINT [DF_Lab_Test_Parameter_Is_Heading] DEFAULT CAST(0 AS bit);
        IF COL_LENGTH(N'dbo.Lab_Test_Parameter', N'Is_Optional') IS NULL
            ALTER TABLE [dbo].[Lab_Test_Parameter] ADD [Is_Optional] bit NOT NULL CONSTRAINT [DF_Lab_Test_Parameter_Is_Optional] DEFAULT CAST(0 AS bit);
        IF COL_LENGTH(N'dbo.Lab_Gateway_Mapping', N'ValueFactor') IS NULL
            ALTER TABLE [dbo].[Lab_Gateway_Mapping] ADD [ValueFactor] decimal(18,6) NOT NULL CONSTRAINT [DF_Lab_Gateway_Mapping_ValueFactor] DEFAULT 1.0;
        IF COL_LENGTH(N'dbo.Lab_Gateway_Mapping', N'ValueFormat') IS NULL
            ALTER TABLE [dbo].[Lab_Gateway_Mapping] ADD [ValueFormat] nvarchar(20) NULL;
        IF COL_LENGTH(N'dbo.Lab_Gateway_Mapping', N'ReportUnit') IS NULL
            ALTER TABLE [dbo].[Lab_Gateway_Mapping] ADD [ReportUnit] nvarchar(50) NULL;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE [dbo].[Lab_Gateway_Mapping] DROP CONSTRAINT IF EXISTS [DF_Lab_Gateway_Mapping_ValueFactor];
        ALTER TABLE [dbo].[Lab_Gateway_Mapping] DROP COLUMN IF EXISTS [ValueFactor], [ValueFormat], [ReportUnit];
        ALTER TABLE [dbo].[Lab_Test_Parameter] DROP CONSTRAINT IF EXISTS [DF_Lab_Test_Parameter_Is_Heading];
        ALTER TABLE [dbo].[Lab_Test_Parameter] DROP CONSTRAINT IF EXISTS [DF_Lab_Test_Parameter_Is_Optional];
        ALTER TABLE [dbo].[Lab_Test_Parameter] DROP COLUMN IF EXISTS [Is_Heading], [Is_Optional];
        """);
}
