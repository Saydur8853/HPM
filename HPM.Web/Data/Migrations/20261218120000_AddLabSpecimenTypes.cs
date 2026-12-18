using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace HPM.Web.Data.Migrations;

/// <summary>
/// The specimens the lab offers as quick choices (Whole Blood, Serum, Urine …), kept by the lab on the sample
/// collection page; and for each tube or pot the specimen taken into it, so auto tubes get "Whole Blood", not "EDTA".
/// </summary>
[DbContext(typeof(HpmDbContext))]
[Migration("20261218120000_AddLabSpecimenTypes")]
public sealed class AddLabSpecimenTypes : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "Specimen_Type",
            table: "Service",
            type: "nvarchar(100)",
            maxLength: 100,
            nullable: true);

        migrationBuilder.CreateTable(
            name: "Lab_Specimen_Type",
            columns: table => new
            {
                ID = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                Sort_Order = table.Column<int>(type: "int", nullable: false)
            },
            constraints: table => table.PrimaryKey("PK_Lab_Specimen_Type", x => x.ID));

        migrationBuilder.CreateIndex(
            name: "IX_Lab_Specimen_Type_Name",
            table: "Lab_Specimen_Type",
            column: "Name",
            unique: true);

        migrationBuilder.Sql("""
            INSERT INTO Lab_Specimen_Type (Name, Sort_Order) VALUES
            (N'Whole Blood', 1), (N'Serum', 2), (N'Plasma', 3), (N'Urine', 4), (N'Stool', 5), (N'Sputum', 6), (N'Swab', 7);
            """);

        // Tubes and pots already set up: the specimen follows the additive in the name.
        migrationBuilder.Sql("""
            EXEC(N'UPDATE Service SET Specimen_Type = CASE
                WHEN Name LIKE N''%(EDTA)%'' THEN N''Whole Blood''
                WHEN Name LIKE N''%(Serum)%'' THEN N''Serum''
                WHEN Name LIKE N''%(Fluoride)%'' OR Name LIKE N''%(Citrate)%'' OR Name LIKE N''%(Heparin)%'' THEN N''Plasma''
                ELSE N''Urine'' END
            WHERE Diagnostic_Type = N''Material'' AND Specimen_Type IS NULL
              AND (Name LIKE N''%(EDTA)%'' OR Name LIKE N''%(Serum)%'' OR Name LIKE N''%(Fluoride)%''
                OR Name LIKE N''%(Citrate)%'' OR Name LIKE N''%(Heparin)%'' OR Name LIKE N''%Urine%'')');
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "Lab_Specimen_Type");
        migrationBuilder.DropColumn(name: "Specimen_Type", table: "Service");
    }
}
