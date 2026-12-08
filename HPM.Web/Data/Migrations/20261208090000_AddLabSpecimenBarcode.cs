using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace HPM.Web.Data.Migrations;

/// <summary>
/// Stores each tube's printed number. New tubes get yyMMdd + daily serial (2612080001);
/// tubes that already exist keep the number printed on them (100000000000 + ID).
/// </summary>
[DbContext(typeof(HpmDbContext))]
[Migration("20261208090000_AddLabSpecimenBarcode")]
public sealed class AddLabSpecimenBarcode : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            IF COL_LENGTH(N'dbo.Lab_Specimen', N'Barcode') IS NULL
                ALTER TABLE [dbo].[Lab_Specimen] ADD [Barcode] nvarchar(12) NOT NULL CONSTRAINT [DF_Lab_Specimen_Barcode] DEFAULT N'';
            """);
        migrationBuilder.Sql("""
            UPDATE [dbo].[Lab_Specimen] SET [Barcode] = CAST(100000000000 + [ID] AS nvarchar(12)) WHERE [Barcode] = N'';
            """);
        migrationBuilder.Sql("""
            IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Lab_Specimen_Barcode' AND object_id = OBJECT_ID(N'dbo.Lab_Specimen'))
                CREATE UNIQUE INDEX [IX_Lab_Specimen_Barcode] ON [dbo].[Lab_Specimen] ([Barcode]);
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(name: "IX_Lab_Specimen_Barcode", table: "Lab_Specimen");
        migrationBuilder.Sql("ALTER TABLE [dbo].[Lab_Specimen] DROP CONSTRAINT IF EXISTS [DF_Lab_Specimen_Barcode];");
        migrationBuilder.DropColumn(name: "Barcode", table: "Lab_Specimen");
    }
}
