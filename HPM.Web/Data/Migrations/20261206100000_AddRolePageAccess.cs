using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HPM.Web.Data.Migrations
{
    /// <summary>
    /// Adds Role_Page_Access: administrator overrides of which role may open which page.
    /// Empty on creation, so every role keeps exactly the access it had before. Idempotent.
    /// </summary>
    [DbContext(typeof(HpmDbContext))]
    [Migration("20261206100000_AddRolePageAccess")]
    public partial class AddRolePageAccess : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                IF OBJECT_ID(N'dbo.Role_Page_Access', N'U') IS NULL
                    CREATE TABLE [dbo].[Role_Page_Access]
                    (
                        [Role_Name]  nvarchar(100) NOT NULL,
                        [Page_Key]   nvarchar(150) NOT NULL,
                        [Is_Allowed] bit           NOT NULL,
                        [Updated_At] datetime2     NOT NULL,
                        [Updated_By] nvarchar(100) NULL,
                        CONSTRAINT [PK_Role_Page_Access] PRIMARY KEY ([Role_Name], [Page_Key])
                    );
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("IF OBJECT_ID(N'dbo.Role_Page_Access', N'U') IS NOT NULL DROP TABLE [dbo].[Role_Page_Access];");
        }
    }
}
