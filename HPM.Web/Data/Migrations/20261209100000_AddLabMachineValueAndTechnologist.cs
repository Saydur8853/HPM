using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace HPM.Web.Data.Migrations;

/// <summary>
/// Keeps the analyzer's original value beside an editable report value (Machine_Value / Machine_Flag, plus who edited and when),
/// and stores the medical technologist's name per test so reprints keep it.
/// Existing analyzer rows are backfilled so their current value becomes the preserved machine value.
/// </summary>
[DbContext(typeof(HpmDbContext))]
[Migration("20261209100000_AddLabMachineValueAndTechnologist")]
public sealed class AddLabMachineValueAndTechnologist : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            IF COL_LENGTH(N'dbo.Lab_Test_Result', N'Machine_Value') IS NULL
                ALTER TABLE [dbo].[Lab_Test_Result] ADD [Machine_Value] nvarchar(4000) NULL;
            IF COL_LENGTH(N'dbo.Lab_Test_Result', N'Machine_Flag') IS NULL
                ALTER TABLE [dbo].[Lab_Test_Result] ADD [Machine_Flag] nvarchar(30) NULL;
            IF COL_LENGTH(N'dbo.Lab_Test_Result', N'Edited_By') IS NULL
                ALTER TABLE [dbo].[Lab_Test_Result] ADD [Edited_By] int NULL;
            IF COL_LENGTH(N'dbo.Lab_Test_Result', N'Edited_At') IS NULL
                ALTER TABLE [dbo].[Lab_Test_Result] ADD [Edited_At] datetime NULL;
            IF COL_LENGTH(N'dbo.Lab_Sample_Collection', N'Technologist') IS NULL
                ALTER TABLE [dbo].[Lab_Sample_Collection] ADD [Technologist] nvarchar(100) NULL;
            """);
        // Separate batch: the new columns must exist before this statement is compiled.
        migrationBuilder.Sql("""
            UPDATE r SET [Machine_Value] = r.[Result_Value], [Machine_Flag] = r.[Flag]
            FROM [dbo].[Lab_Test_Result] r
            WHERE r.[SpecimenID] IS NOT NULL AND r.[Machine_Value] IS NULL AND LTRIM(RTRIM(r.[Result_Value])) <> N''
              AND EXISTS (SELECT 1 FROM [dbo].[Lab_Gateway_Incoming_Result] g
                          WHERE g.[MemoID] = r.[Memo_ID] AND g.[ServiceID] = r.[Service_ID] AND g.[Status] = N'Imported'
                            AND (g.[SpecimenID] IS NULL OR g.[SpecimenID] = r.[SpecimenID]));
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        IF COL_LENGTH(N'dbo.Lab_Sample_Collection', N'Technologist') IS NOT NULL
            ALTER TABLE [dbo].[Lab_Sample_Collection] DROP COLUMN [Technologist];
        IF COL_LENGTH(N'dbo.Lab_Test_Result', N'Edited_At') IS NOT NULL
            ALTER TABLE [dbo].[Lab_Test_Result] DROP COLUMN [Edited_At];
        IF COL_LENGTH(N'dbo.Lab_Test_Result', N'Edited_By') IS NOT NULL
            ALTER TABLE [dbo].[Lab_Test_Result] DROP COLUMN [Edited_By];
        IF COL_LENGTH(N'dbo.Lab_Test_Result', N'Machine_Flag') IS NOT NULL
            ALTER TABLE [dbo].[Lab_Test_Result] DROP COLUMN [Machine_Flag];
        IF COL_LENGTH(N'dbo.Lab_Test_Result', N'Machine_Value') IS NOT NULL
            ALTER TABLE [dbo].[Lab_Test_Result] DROP COLUMN [Machine_Value];
        """);
}
