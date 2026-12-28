using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace HPM.Web.Data.Migrations;

/// <summary>
/// Blood tests and the auto needle for OPD diagnostic bills. Needs_Blood is pre-ticked from the test name and lab
/// department for the lab to review in Investigations Setup; the needle items become Materials (billed, never
/// sent to the lab) and the item named "Needle" is the default auto needle.
/// </summary>
[DbContext(typeof(HpmDbContext))]
[Migration("20261216160000_AddServiceNeedsBloodAndAutoNeedle")]
public sealed class AddServiceNeedsBloodAndAutoNeedle : Migration
{
    private const string NeedleNames = "('needle','vacuum needle','flash back needle')";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "Needs_Blood",
            table: "Service",
            type: "bit",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<bool>(
            name: "Is_Auto_Needle",
            table: "Service",
            type: "bit",
            nullable: false,
            defaultValue: false);

        // n is the name in lower case with a space either side, so [^a-z] can mark a word edge.
        migrationBuilder.Sql("""
            UPDATE s SET Needs_Blood = CASE
              WHEN n LIKE '%stool%'
                   OR n LIKE '%urin%' OR n LIKE '%needle%' OR n LIKE '%fecal%' OR n LIKE '%faecal%' OR n LIKE '%transfusion%'
                   OR n LIKE '%charge%' THEN 0
              WHEN n LIKE '%blood%'
                   OR n LIKE '%serum%' OR n LIKE '%plasma%' OR n LIKE '%transglutaminase%' THEN 1
              WHEN n LIKE '%fluid%'
                   OR n LIKE '%csf%' OR n LIKE '%swab%' OR n LIKE '%semen%' OR n LIKE '%sperm%' OR n LIKE '%sputum%'
                   OR n LIKE '%tissue%' OR n LIKE '%scraping%' OR n LIKE '%smear%' OR n LIKE '%nail%' OR n LIKE '%hair%'
                   OR n LIKE '%[^a-z]pus[^a-z]%' OR n LIKE '%hvs%' OR n LIKE '%biopsy%' OR n LIKE '%slide%' OR n LIKE '%skin%'
                   OR n LIKE '%ssf%' OR n LIKE '%aspirat%' OR n LIKE '%discharge%' OR n LIKE '%wound%' OR n LIKE '%cytology%'
                   OR n LIKE '%resect%' OR n LIKE '%gram stain%' OR n LIKE '%fung%' OR n LIKE '%afb%' OR n LIKE '%fnac%'
                   OR n LIKE '%specimen%' OR n LIKE '%placenta%' OR n LIKE '%uter%' OR n LIKE '%appendi%' OR n LIKE '%gall%'
                   OR n LIKE '%node%' OR n LIKE '%catheter%' OR n LIKE '%[^a-z]tip[^a-z]%' OR n LIKE '%[^a-z]pap[^a-z]%' OR n LIKE '%vagin%'
                   OR n LIKE '%urethral%' OR n LIKE '%throat%' OR n LIKE '%nasal%' OR n LIKE '%[^a-z]ear[^a-z]%' OR n LIKE '%[^a-z]eye[^a-z]%'
                   OR n LIKE '%conjunctiv%' OR n LIKE '%cervi%' OR n LIKE '%endometri%' OR n LIKE '%breast%' OR n LIKE '%[^a-z]cyst%'
                   OR n LIKE '%polyp%' OR n LIKE '%[^a-z]mass[^a-z]%' OR n LIKE '%lump%' OR n LIKE '%ectomy%' OR n LIKE '%sweat%'
                   OR n LIKE '%saliva%' OR n LIKE '%calculi%' OR n LIKE '%stone%' OR n LIKE '%water%' OR n LIKE '%[^a-z]bal[^a-z]%'
                   OR n LIKE '%bronch%' OR n LIKE '%ascit%' OR n LIKE '%pleural%' OR n LIKE '%synovial%' OR n LIKE '%pericard%'
                   OR n LIKE '%peritone%' OR n LIKE '%[^a-z]tube[^a-z]%' OR n LIKE '%lavage%' OR n LIKE '%suction%' OR n LIKE '%lesion%'
                   OR n LIKE '%[^a-z]p/s[^a-z]%' OR n LIKE '%iui%' OR n LIKE '%insemination%' OR n LIKE '%respiratory panel%' OR n LIKE '%covid%'
                   OR n LIKE '%sars%' OR n LIKE '%hpv%' OR n LIKE '%caloric%' OR n LIKE '%dope%' OR n LIKE '%alcohol%'
                   OR n LIKE '%amphetamine%' OR n LIKE '%benzo%' OR n LIKE '%cannab%' OR n LIKE '%cocaine%' OR n LIKE '%morphine%'
                   OR n LIKE '%opiate%' OR n LIKE '%bence%' OR n LIKE '%histopath%' OR n LIKE '%ihc%' OR n LIKE '%immunohisto%'
                   OR n LIKE '%guide book%' OR n LIKE '%id card%' OR n LIKE '%exercise%' OR n LIKE '%therap%' OR n LIKE '%traction%'
                   OR n LIKE '%infrared%' OR n LIKE '%uroflow%' OR n LIKE '%endoscop%' OR n LIKE '%plasty%' OR n LIKE '%[^a-z]ctg[^a-z]%'
                   OR n LIKE '%nitrus%' OR n LIKE '%vaccine%' OR n LIKE '%package%' OR n LIKE '%adjustment%' OR n LIKE '%copy%'
                   OR n LIKE '%l.node%' OR n LIKE '%tuberculin test%' OR n LIKE '%pregnancy test (p/t)%' OR n LIKE '% investigation %' OR n LIKE '%gist%'
                   OR n LIKE '%ki-67%' OR n LIKE '%her2%' OR n LIKE '%synaptophysin%' OR n LIKE '%[^a-z]cd1%' OR n LIKE '%[^a-z]cd2%'
                   OR n LIKE '%[^a-z]cd3%' OR n LIKE '%[^a-z]cd9%' OR n LIKE '%[^a-z]ck %' OR n LIKE '%pan ck%' OR n LIKE '%[^a-z]p53[^a-z]%'
                   OR n LIKE '%[^a-z]p63[^a-z]%' OR n LIKE '%s100%' OR n LIKE '%gata3%' OR n LIKE '%hmb45%' OR n LIKE '%mlh1%'
                   OR n LIKE '%msh2%' OR n LIKE '%msh6%' OR n LIKE '%pms2%' OR n LIKE '%myo d1%' OR n LIKE '%pax8%'
                   OR n LIKE '%ttf1%' OR n LIKE '%wt1%' OR n LIKE '%bone marrow%' OR n LIKE '%calprotectin%' OR n LIKE '%h. pylori antigen%'
                   OR n LIKE '%via (visual%' OR n LIKE '%liquor%' OR n LIKE '%joint%'
                   OR n IN (' er ',' pr ',' ph ',' tube ') THEN 0
              WHEN Dept IN ('Clinical Pathology','Microbiology','Histopathology') THEN 0
              ELSE 1 END
            FROM Service s
            LEFT JOIN Lab_Report_Setting l ON l.ServiceID = s.ID
            CROSS APPLY (SELECT LOWER(' ' + ISNULL(s.Name, '') + ' ') AS n, ISNULL(l.Department, '') AS Dept) x
            WHERE s.Diagnostic_Type = 'Pathology';
            """);

        migrationBuilder.Sql($"""
            UPDATE Service SET Diagnostic_Type = 'Material', Needs_Blood = 0
            WHERE Diagnostic_Type = 'Pathology' AND LOWER(LTRIM(RTRIM(Name))) IN {NeedleNames};

            UPDATE Service SET Is_Auto_Needle = 1
            WHERE ID = (SELECT MIN(ID) FROM Service WHERE Diagnostic_Type = 'Material' AND LOWER(LTRIM(RTRIM(Name))) = 'needle');
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql($"""
            UPDATE Service SET Diagnostic_Type = 'Pathology'
            WHERE Diagnostic_Type = 'Material' AND LOWER(LTRIM(RTRIM(Name))) IN {NeedleNames};
            """);

        migrationBuilder.DropColumn(name: "Is_Auto_Needle", table: "Service");
        migrationBuilder.DropColumn(name: "Needs_Blood", table: "Service");
    }
}
