using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace HPM.Web.Data.Migrations;

/// <summary>Per-test discount on diagnostic bill lines: the % given on the test and the total discount the line carries.</summary>
[DbContext(typeof(HpmDbContext))]
[Migration("20261208150000_AddDiagnosticItemDiscount")]
public sealed class AddDiagnosticItemDiscount : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        IF COL_LENGTH(N'dbo.Cash_Memo_Sub_DInvestigation', N'Discount_Percent') IS NULL
            ALTER TABLE [dbo].[Cash_Memo_Sub_DInvestigation] ADD [Discount_Percent] numeric(5,2) NULL;
        IF COL_LENGTH(N'dbo.Cash_Memo_Sub_DInvestigation', N'Discount_Amount') IS NULL
            ALTER TABLE [dbo].[Cash_Memo_Sub_DInvestigation] ADD [Discount_Amount] numeric(18,2) NOT NULL
                CONSTRAINT [DF_Cash_Memo_Sub_DInvestigation_Discount_Amount] DEFAULT (0);
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        IF OBJECT_ID(N'dbo.DF_Cash_Memo_Sub_DInvestigation_Discount_Amount', N'D') IS NOT NULL
            ALTER TABLE [dbo].[Cash_Memo_Sub_DInvestigation] DROP CONSTRAINT [DF_Cash_Memo_Sub_DInvestigation_Discount_Amount];
        IF COL_LENGTH(N'dbo.Cash_Memo_Sub_DInvestigation', N'Discount_Amount') IS NOT NULL
            ALTER TABLE [dbo].[Cash_Memo_Sub_DInvestigation] DROP COLUMN [Discount_Amount];
        IF COL_LENGTH(N'dbo.Cash_Memo_Sub_DInvestigation', N'Discount_Percent') IS NOT NULL
            ALTER TABLE [dbo].[Cash_Memo_Sub_DInvestigation] DROP COLUMN [Discount_Percent];
        """);
}
