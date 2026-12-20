using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace HPM.Web.Data.Migrations;

/// <summary>
/// Role Permissions: Pathology, Imaging and Special results get a switch each. Imaging and Special start with the
/// overrides saved for the shared results page, so nobody gains or loses a screen on the day of the change.
/// </summary>
[DbContext(typeof(HpmDbContext))]
[Migration("20261220120000_SplitResultsPermissions")]
public sealed class SplitResultsPermissions : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        INSERT INTO Role_Page_Access (Role_Name, Page_Key, Is_Allowed, Updated_At, Updated_By)
        SELECT r.Role_Name, k.Page_Key, r.Is_Allowed, SYSUTCDATETIME(), 'system (results split)'
        FROM Role_Page_Access r
        CROSS JOIN (VALUES ('DiagnosticResults.Imaging'), ('DiagnosticResults.Special')) k(Page_Key)
        WHERE r.Page_Key = 'DiagnosticResults'
          AND NOT EXISTS (SELECT 1 FROM Role_Page_Access x WHERE x.Role_Name = r.Role_Name AND x.Page_Key = k.Page_Key);
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DELETE FROM Role_Page_Access WHERE Page_Key IN ('DiagnosticResults.Imaging', 'DiagnosticResults.Special');
        """);
}
