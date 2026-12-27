using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace HPM.Web.Data.Migrations;

/// <summary>
/// OPD ticket: how the fee was paid (Cash, bKash, Nagad, Card) and the transaction ID of a non-cash payment.
/// Older tickets have none and were all cash.
/// </summary>
[DbContext(typeof(HpmDbContext))]
[Migration("20261227090000_AddOpdTicketPaymentMethod")]
public sealed class AddOpdTicketPaymentMethod : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(name: "Payment_Method", table: "OPD_Ticket", type: "nvarchar(40)", maxLength: 40, nullable: true);
        migrationBuilder.AddColumn<string>(name: "Payment_Ref", table: "OPD_Ticket", type: "nvarchar(100)", maxLength: 100, nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "Payment_Ref", table: "OPD_Ticket");
        migrationBuilder.DropColumn(name: "Payment_Method", table: "OPD_Ticket");
    }
}
