using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace HPM.Web.Data.Migrations;

/// <summary>
/// A test's delivery as days after the bill and a time of day (4 days, 5:00 PM → 24 Dec 5 PM for a bill on 20 Dec).
/// Whole-day hours already set (96 h) move to days at the bill's own time, which gives the same due time.
/// </summary>
[DbContext(typeof(HpmDbContext))]
[Migration("20261220100000_AddServiceDeliveryDayTime")]
public sealed class AddServiceDeliveryDayTime : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(name: "Delivery_Days", table: "Service", type: "int", nullable: true);
        migrationBuilder.AddColumn<TimeSpan>(name: "Delivery_Time", table: "Service", type: "time(0)", nullable: true);
        migrationBuilder.Sql("""
            UPDATE [Service] SET [Delivery_Days] = [Delivery_Hours] / 24, [Delivery_Hours] = NULL
            WHERE [Delivery_Hours] >= 24 AND [Delivery_Hours] % 24 = 0;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            UPDATE [Service] SET [Delivery_Hours] = [Delivery_Days] * 24
            WHERE [Delivery_Hours] IS NULL AND [Delivery_Days] > 0 AND [Delivery_Time] IS NULL;
            """);
        migrationBuilder.DropColumn(name: "Delivery_Time", table: "Service");
        migrationBuilder.DropColumn(name: "Delivery_Days", table: "Service");
    }
}
