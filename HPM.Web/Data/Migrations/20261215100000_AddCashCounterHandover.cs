using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace HPM.Web.Data.Migrations;

/// <summary>Cash counter collection summaries sent to Accounts, and who received them.</summary>
[DbContext(typeof(HpmDbContext))]
[Migration("20261215100000_AddCashCounterHandover")]
public sealed class AddCashCounterHandover : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        IF OBJECT_ID(N'dbo.Cash_Counter_Handover', N'U') IS NULL
        BEGIN
            CREATE TABLE [dbo].[Cash_Counter_Handover] (
                [ID] bigint IDENTITY(1,1) NOT NULL CONSTRAINT [PK_Cash_Counter_Handover] PRIMARY KEY,
                [Module] nvarchar(30) NOT NULL,
                [Business_Date] date NOT NULL,
                [Cashier_ID] int NOT NULL,
                [Cashier_Name] nvarchar(100) NULL,
                [Period_From] datetime NOT NULL,
                [Period_To] datetime NOT NULL,
                [Receipt_Count] int NOT NULL,
                [Gross_Total] numeric(18,2) NOT NULL,
                [Discount] numeric(18,2) NOT NULL,
                [Bill_Collected] numeric(18,2) NOT NULL,
                [Due_Collected] numeric(18,2) NOT NULL,
                [Refunded] numeric(18,2) NOT NULL,
                [Net_Collected] numeric(18,2) NOT NULL,
                [Cash_Amount] numeric(18,2) NOT NULL,
                [Non_Cash_Amount] numeric(18,2) NOT NULL,
                [Due_Outstanding] numeric(18,2) NOT NULL,
                [Method_Breakdown] nvarchar(400) NULL,
                [Status] nvarchar(20) NOT NULL,
                [Sent_At] datetime NOT NULL,
                [Send_Note] nvarchar(500) NULL,
                [Received_By] int NULL,
                [Received_By_Name] nvarchar(100) NULL,
                [Received_At] datetime NULL,
                [Received_Amount] numeric(18,2) NULL,
                [Receive_Note] nvarchar(500) NULL,
                [Returned_By] int NULL,
                [Returned_By_Name] nvarchar(100) NULL,
                [Returned_At] datetime NULL,
                [Return_Reason] nvarchar(500) NULL
            );
            CREATE INDEX [IX_Cash_Counter_Handover_Cashier_Date] ON [dbo].[Cash_Counter_Handover] ([Module], [Cashier_ID], [Business_Date]);
            CREATE INDEX [IX_Cash_Counter_Handover_Status] ON [dbo].[Cash_Counter_Handover] ([Status], [Sent_At]);
        END
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        IF OBJECT_ID(N'dbo.Cash_Counter_Handover', N'U') IS NOT NULL DROP TABLE [dbo].[Cash_Counter_Handover];
        """);
}
