using Xunit;

namespace HPM.Web.Tests;

/// <summary>
/// One-off data scripts against the old MSSQL$HPMDB instance (schema dumps, legacy data migration).
/// They are not tests and some of them write data, so a normal test run skips them.
/// Set HPM_RUN_LEGACY_SCRIPTS=1 to run one on purpose.
/// </summary>
public sealed class LegacyScriptFactAttribute : FactAttribute
{
    public LegacyScriptFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("HPM_RUN_LEGACY_SCRIPTS") != "1")
            Skip = "Legacy one-off script for the old MSSQL$HPMDB instance. Set HPM_RUN_LEGACY_SCRIPTS=1 to run it.";
    }
}
