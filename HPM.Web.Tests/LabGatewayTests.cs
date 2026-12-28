using Hpm.LabIntegration;
using HPM.Web.Data;
using HPM.Web.Data.Entities;
using HPM.Web.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace HPM.Web.Tests;

public sealed class LabGatewayTests
{
    private static readonly Guid GatewayId = Guid.Parse("881aab05-d7dc-4df7-98e5-0dcc1f109020");

    [Fact]
    public async Task Bc760_preset_keeps_manual_mappings_and_only_adds_unique_compatible_cbc_parameters()
    {
        var factory = await SeedAsync();
        await using (var db = factory.CreateDbContext())
        {
            (await db.Services.SingleAsync()).Name = "CBC, ESR";
            db.LabTestParameters.AddRange(
                new LabTestParameter { ServiceID = 32, ParameterName = "Total Leucocyte Count", Unit = "10^9/L" },
                new LabTestParameter { ServiceID = 32, ParameterName = "Haematocrit/PCV", Unit = "L/L" },
                new LabTestParameter { ServiceID = 32, ParameterName = "ESR (Westergren Method)", Unit = "mm in 1st hour" },
                new LabTestParameter { ServiceID = 32, ParameterName = "NRBC", Unit = "%" },
                new LabTestParameter { ServiceID = 32, ParameterName = "MCV", Unit = "fL" },
                new LabTestParameter { ServiceID = 32, ParameterName = "MCV", Unit = "fL" });
            await db.SaveChangesAsync();
        }

        var service = new LabGatewayService(factory);
        var outcome = await service.AddBc760CbcMappingsAsync(GatewayId, 32);
        Assert.Equal(2, outcome.Added);
        Assert.Equal(1, outcome.AlreadyMapped);
        Assert.Contains("Haematocrit/PCV", outcome.NeedsReview);
        Assert.Contains("MCV", outcome.NeedsReview);
        Assert.Equal(0, (await service.AddBc760CbcMappingsAsync(GatewayId, 32)).Added);

        await using var verify = factory.CreateDbContext();
        var mappings = await verify.LabGatewayMappings.ToListAsync();
        Assert.Equal(3, mappings.Count);
        Assert.Contains(mappings, x => x.TestCode == "HGB" && x.ParameterID == 7);
        var nrbc = Assert.Single(mappings, x => x.TestCode == "26461-4");
        Assert.Equal("/100WBC", nrbc.ExpectedUnit);
        Assert.Equal("%", nrbc.ReportUnit);
        var wbc = Assert.Single(mappings, x => x.TestCode == "6690-2");
        Assert.Equal("10^3/uL", wbc.ExpectedUnit);
        Assert.Equal("10^9/L", wbc.ReportUnit);
        Assert.Equal(1m, wbc.ValueFactor);
        Assert.Empty(verify.LabTestResults);
    }

    [Theory]
    [InlineData("CBC", true)]
    [InlineData("CBC, ESR", true)]
    [InlineData("CBC, ESR with Blood Film (A)", true)]
    [InlineData("Complete Blood Count (CBC) with ESR", true)]
    [InlineData("Blood Film", false)]
    [InlineData("ABCBCD", false)]
    [InlineData(null, false)]
    public void Every_cbc_family_report_can_use_the_bc760_preset(string? name, bool expected) =>
        Assert.Equal(expected, LabGatewayService.IsBc760CbcReport(name));

    [Fact]
    public async Task Plain_cbc_gets_copied_parameters_and_shares_analyzer_codes_with_cbc_esr()
    {
        var factory = await SeedAsync(); // service 32 "CBC" with Haemoglobin (manually mapped to HGB) and bill 1250
        await using (var db = factory.CreateDbContext())
        {
            db.Services.Add(new() { ID = 33, Name = "CBC, ESR" });
            db.LabTestParameters.AddRange(
                new LabTestParameter { ServiceID = 33, ParameterName = "Haemoglobin", Unit = "g/dL", ReferenceRange = "13-17", SortOrder = 1 },
                new LabTestParameter { ServiceID = 33, ParameterName = "ESR (Westergren Method)", Unit = "mm in 1st hour", SortOrder = 2, IsOptional = true },
                new LabTestParameter { ServiceID = 33, ParameterName = "Differential Leucocyte Count", SortOrder = 3, IsHeading = true },
                new LabTestParameter { ServiceID = 33, ParameterName = "Total Leucocyte Count", Unit = "10^9/L", ReferenceRange = "4 - 10", SortOrder = 4 });
            await db.SaveChangesAsync();
        }
        var service = new LabGatewayService(factory);
        Assert.Equal(2, (await service.AddBc760CbcMappingsAsync(GatewayId, 33)).Added); // Haemoglobin + TLC on CBC, ESR

        var copy = await service.CopyCbcParametersAsync(33, 32);
        Assert.Equal(2, copy.Added); // heading + TLC
        Assert.Equal(1, copy.AlreadyPresent); // Haemoglobin kept as it was
        Assert.Equal(1, copy.SkippedEsr); // plain CBC has no ESR
        Assert.Equal(0, (await service.CopyCbcParametersAsync(33, 32)).Added);
        await Assert.ThrowsAsync<ArgumentException>(() => service.CopyCbcParametersAsync(32, 32));

        // The same analyzer code may now serve both reports; the existing manual HGB mapping is kept.
        var outcome = await service.AddBc760CbcMappingsAsync(GatewayId, 32);
        Assert.Equal(1, outcome.Added); Assert.Equal(1, outcome.AlreadyMapped);
        await using (var db = factory.CreateDbContext())
        {
            Assert.Equal(new[] { 32, 33 }, await db.LabGatewayMappings.Where(x => x.TestCode == "6690-2").OrderBy(x => x.ServiceID).Select(x => x.ServiceID).ToArrayAsync());
            var copied = await db.LabTestParameters.Where(x => x.ServiceID == 32).OrderBy(x => x.SortOrder).ToListAsync();
            Assert.Equal(["Haemoglobin", "Differential Leucocyte Count", "Total Leucocyte Count"], copied.Select(x => x.ParameterName));
            Assert.True(copied[1].IsHeading); Assert.Equal("4 - 10", copied[2].ReferenceRange);
            Assert.Equal("11-16", copied[0].ReferenceRange);
        }

        // A WBC result for the plain CBC bill now lands on that bill's own report.
        var payload = Payload(); payload.TestCode = "6690-2"; payload.Unit = "10^3/uL"; payload.Value = "7.5";
        await service.ReceiveAsync(GatewayId, payload);
        long id;
        await using (var db = factory.CreateDbContext()) id = (await db.LabGatewayIncomingResults.SingleAsync()).ID;
        Assert.Contains("Imported as unverified", await service.ImportAsync(id, 7));
        await using var verify = factory.CreateDbContext();
        var result = await verify.LabTestResults.SingleAsync();
        Assert.Equal(32, result.ServiceID); Assert.Equal("Total Leucocyte Count", result.ParameterName); Assert.Equal("7.5", result.ResultValue);
    }

    [Fact]
    public async Task Unused_gateway_is_deleted_with_its_mappings_and_other_gateways_are_kept()
    {
        var factory = await SeedAsync();
        var unused = Guid.NewGuid();
        await using (var db = factory.CreateDbContext())
        {
            db.LabGatewayClients.Add(new() { ID = unused, Name = "Lab PC", TokenHash = new string('B', 64) });
            db.LabGatewayMappings.Add(new() { GatewayID = unused, DeviceID = "BC760", TestCode = "HGB", ParameterID = 7, ServiceID = 32, ExpectedUnit = "g/dL" });
            await db.SaveChangesAsync();
        }

        var outcome = await new LabGatewayService(factory).DeleteUnusedGatewayAsync(unused);

        Assert.Equal(1, outcome.MappingsRemoved);
        await using var verify = factory.CreateDbContext();
        Assert.Equal(GatewayId, (await verify.LabGatewayClients.SingleAsync()).ID);
        Assert.Equal(GatewayId, (await verify.LabGatewayMappings.SingleAsync()).GatewayID);
    }

    [Fact]
    public async Task Gateway_that_sent_results_cannot_be_deleted()
    {
        var factory = await SeedAsync();
        var service = new LabGatewayService(factory);
        await service.ReceiveAsync(GatewayId, Payload());

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => service.DeleteUnusedGatewayAsync(GatewayId));

        Assert.Contains("Disable it instead", error.Message);
        await using var verify = factory.CreateDbContext();
        Assert.Single(verify.LabGatewayClients);
        Assert.Single(verify.LabGatewayIncomingResults);
        Assert.False(LabGatewayService.CanDeleteGateway(DateTime.UtcNow, hasReceivedResults: false));
        Assert.True(LabGatewayService.CanDeleteGateway(null, hasReceivedResults: false));
    }

    [Fact]
    public async Task Result_is_matched_to_bill_and_parameter_and_imported_unverified_only_once()
    {
        var factory = await SeedAsync(); var service = new LabGatewayService(factory); var payload = Payload(); payload.Flag = "H^^A^^^^";
        await service.ReceiveAsync(GatewayId, payload); await service.ReceiveAsync(GatewayId, payload);
        long id;
        await using (var db = factory.CreateDbContext()) { id = (await db.LabGatewayIncomingResults.SingleAsync()).ID; Assert.Empty(db.LabTestResults); }
        Assert.Contains("Imported as unverified", await service.ImportAsync(id, 7));
        Assert.Contains("already imported", await service.ImportAsync(id, 7));
        await using var verify = factory.CreateDbContext(); var result = await verify.LabTestResults.SingleAsync();
        Assert.Equal(1250, result.MemoID); Assert.Equal(32, result.ServiceID); Assert.Equal("Haemoglobin", result.ParameterName);
        Assert.Equal("12.1", result.ResultValue); Assert.Equal("High", result.Flag); Assert.False(result.IsVerified); Assert.Null(result.ReportedBy);
        var incoming = await verify.LabGatewayIncomingResults.SingleAsync(); Assert.Equal(7, incoming.ReviewedBy); Assert.Equal("Imported", incoming.Status);
        Assert.Contains("Haemoglobin", incoming.Detail);
        Assert.Equal("PATIENT-A", (await verify.EmergencyMemos.SingleAsync(x => x.ID == result.MemoID)).PatientID);
    }

    [Fact]
    public async Task Reused_event_with_changed_value_is_rejected_and_original_preserved()
    {
        var factory = await SeedAsync(); var service = new LabGatewayService(factory); var payload = Payload();
        await service.ReceiveAsync(GatewayId, payload); payload.Value = "999";
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ReceiveAsync(GatewayId, payload));
        await using var db = factory.CreateDbContext(); Assert.Equal("12.1", (await db.LabGatewayIncomingResults.SingleAsync()).Value);
    }

    [Theory]
    [InlineData("patient-only", "Unknown sample format")]
    [InlineData("missing-bill", "existing billed test")]
    [InlineData("wrong-test", "existing billed test")]
    [InlineData("missing-mapping", "No machine test mapping")]
    [InlineData("wrong-unit", "Analyzer unit differs")]
    [InlineData("report-unit-changed", "Report parameter unit changed")]
    [InlineData("not-collected", "collection has not been recorded")]
    [InlineData("verified", "completed or verified")]
    [InlineData("existing-value", "already exists")]
    [InlineData("preliminary", "not final")]
    [InlineData("disabled", "Gateway is disabled")]
    public async Task Unsafe_imports_remain_in_inbox_and_do_not_change_existing_results(string scenario, string expected)
    {
        var factory = await SeedAsync(); var service = new LabGatewayService(factory); var payload = Payload();
        if (scenario == "patient-only") payload.SampleId = "PATIENT-A";
        if (scenario == "missing-bill") payload.SampleId = "SMP-9999-32";
        if (scenario == "wrong-test") payload.SampleId = "SMP-1250-99";
        if (scenario == "missing-mapping") payload.TestCode = "UNKNOWN";
        if (scenario == "wrong-unit") payload.Unit = "g/L";
        if (scenario == "preliminary") payload.SourceStatus = "P";
        if (scenario is "patient-only" or "missing-bill" or "wrong-test")
        {
            await using var oldInbox = factory.CreateDbContext();
            oldInbox.LabGatewayIncomingResults.Add(new()
            {
                GatewayID = GatewayId, EventID = payload.EventId, SampleID = payload.SampleId,
                DeviceID = payload.DeviceId, TestCode = payload.TestCode, Value = payload.Value
            });
            await oldInbox.SaveChangesAsync();
        }
        else await service.ReceiveAsync(GatewayId, payload);
        long id;
        await using (var db = factory.CreateDbContext())
        {
            id = (await db.LabGatewayIncomingResults.SingleAsync()).ID;
            if (scenario == "not-collected") (await db.LabSampleCollections.SingleAsync()).CollectedAt = null;
            if (scenario == "disabled") (await db.LabGatewayClients.SingleAsync()).Enabled = false;
            if (scenario == "report-unit-changed") (await db.LabTestParameters.SingleAsync()).Unit = "g/L";
            if (scenario is "verified" or "existing-value") db.LabTestResults.Add(new() { MemoID = 1250, ServiceID = 32, ParameterName = "Haemoglobin", ResultValue = "OLD", IsVerified = scenario == "verified" });
            await db.SaveChangesAsync();
        }
        Assert.Contains(expected, await service.ImportAsync(id, 7));
        await using var verify = factory.CreateDbContext();
        Assert.Equal("Needs attention", (await verify.LabGatewayIncomingResults.SingleAsync()).Status);
        Assert.DoesNotContain(await verify.LabTestResults.ToListAsync(), x => x.ResultValue == "12.1");
    }

    [Theory]
    [InlineData("2")]
    [InlineData("2612090001")]
    [InlineData("PATIENT-A")]
    [InlineData("SMP-9999-32")]
    [InlineData("SMP-1250-99")]
    public async Task Unregistered_sample_is_rejected_before_writing_to_the_inbox(string sample)
    {
        var factory = await SeedAsync();
        var service = new LabGatewayService(factory);
        var payload = Payload();
        payload.SampleId = sample;

        var error = await Assert.ThrowsAsync<ArgumentException>(() => service.ReceiveAsync(GatewayId, payload));
        Assert.Equal(nameof(GatewayResultRequest.SampleId), error.ParamName);
        await using var db = factory.CreateDbContext();
        Assert.Empty(await db.LabGatewayIncomingResults.ToListAsync());
    }

    [Fact]
    public async Task Registered_tube_can_receive_results_before_collection_and_mapping()
    {
        var factory = await SeedAsync();
        var payload = Payload();
        payload.SampleId = "2612090001";
        payload.TestCode = "UNMAPPED";
        await using (var db = factory.CreateDbContext())
        {
            db.LabSpecimens.Add(new() { Barcode = payload.SampleId, MemoID = 1250, PatientID = "PATIENT-A", SpecimenType = "Whole blood" });
            await db.SaveChangesAsync();
        }

        var service = new LabGatewayService(factory);
        Assert.Equal("Stored", (await service.ReceiveAsync(GatewayId, payload)).Status);
        Assert.Equal("Stored", (await service.ReceiveAsync(GatewayId, payload)).Status);
        await using var verify = factory.CreateDbContext();
        Assert.Equal(payload.SampleId, (await verify.LabGatewayIncomingResults.SingleAsync()).SampleID);
        Assert.Empty(await verify.LabTestResults.ToListAsync());
    }

    [Fact]
    public async Task Mapping_can_be_added_after_arrival_and_rejected_results_cannot_be_imported()
    {
        var factory = await SeedAsync(); var service = new LabGatewayService(factory); var payload = Payload(); payload.TestCode = "NEW";
        await service.ReceiveAsync(GatewayId, payload);
        long id;
        await using (var db = factory.CreateDbContext()) { id = (await db.LabGatewayIncomingResults.SingleAsync()).ID; }
        Assert.Contains("No machine test mapping", await service.ImportAsync(id, 7));
        await using (var db = factory.CreateDbContext()) { (await db.LabGatewayMappings.SingleAsync()).TestCode = "NEW"; await db.SaveChangesAsync(); }
        Assert.Contains("Imported as unverified", await service.ImportAsync(id, 7));
        payload.EventId = Guid.NewGuid(); await service.ReceiveAsync(GatewayId, payload);
        await using (var db = factory.CreateDbContext()) { id = await db.LabGatewayIncomingResults.MaxAsync(x => x.ID); }
        await service.RejectAsync(id, 8, "Analyzer rerun; keep first result.");
        Assert.Contains("already rejected", await service.ImportAsync(id, 7));
    }

    [Theory]
    [InlineData("SMP-1250-32", true)] [InlineData("PATIENT-A", false)] [InlineData("SMP-1250", false)]
    [InlineData("SMP-0-32", false)] [InlineData("SMP-1250-32\n", false)] [InlineData("SMP-9223372036854775808-32", false)]
    public void Sample_matching_requires_complete_order_barcode(string sample, bool valid) => Assert.Equal(valid, LabSampleCode.TryParse(sample, out _, out _));

    [Fact]
    public void Credentials_and_payload_limits_are_checked()
    {
        var token = new string('A', 64); Assert.True(LabGatewayService.TokenMatches(token, LabGatewayService.HashToken(token)));
        Assert.False(LabGatewayService.TokenMatches(new string('B', 64), LabGatewayService.HashToken(token)));
        var payload = Payload(); payload.Value = new string('x', 4001); Assert.False(payload.IsValid());
        payload.Value = ""; Assert.False(payload.IsValid()); payload.Value = "12"; payload.EventId = Guid.Empty; Assert.False(payload.IsValid());
    }

    [Fact]
    public async Task Bc760_extra_parameters_filter_audit_codes_insert_for_one_report_only_and_group_properly()
    {
        var factory = await SeedAsync();
        await using (var db = factory.CreateDbContext())
        {
            db.LabTestParameters.AddRange(
                new LabTestParameter { ID = 8, ServiceID = 32, ParameterName = "Total Leucocyte Count", Unit = "10^9/L", SortOrder = 2 },
                new LabTestParameter { ID = 9, ServiceID = 32, ParameterName = "Platelet Count", Unit = "10^9/L", SortOrder = 3 },
                new LabTestParameter { ID = 10, ServiceID = 32, ParameterName = "ESR", Unit = "mm", SortOrder = 4, IsOptional = true });
            await db.SaveChangesAsync();
        }

        var service = new LabGatewayService(factory);
        foreach (var (code, val, unit, range) in new[]
        {
            ("16358", "Review", "", "^"),
            ("09999", "Review", "", "^"),
            ("51584-1", "0.02", "10^3/uL", "0.00^999.99"),
            ("32207-3", "15.4", "", "15.0^17.0"),
            ("10002", "0.187", "%", "0.108^0.282")
        })
        {
            var req = Payload();
            req.TestCode = code;
            req.Value = val;
            req.Unit = unit;
            req.ReferenceRange = range;
            await service.ReceiveAsync(GatewayId, req);
        }

        var draft = await service.FillReportDraftAsync(1250, 32, reviewer: 7);
        Assert.Null(draft.Notice);
        Assert.NotNull(draft.ExtraParameters);
        Assert.Equal(["IMG#", "PDW", "PCT"], draft.ExtraParameters!.Select(x => x.Name).ToArray());
        Assert.Equal("WBC", draft.ExtraParameters.Single(x => x.Name == "IMG#").Group);
        Assert.Equal("Platelets", draft.ExtraParameters.Single(x => x.Name == "PDW").Group);
        Assert.Equal("15.0 - 17.0", draft.ExtraParameters.Single(x => x.Name == "PDW").ReferenceRange);

        var added = await service.IncludeExtraMachineParametersAsync(1250, 32, draft.ExtraParameters.Select(x => x.IncomingId).ToArray(), reviewer: 7);
        Assert.Equal(3, added);

        await using (var db = factory.CreateDbContext())
        {
            // Master layout untouched (only original 4 parameters).
            Assert.Equal(4, await db.LabTestParameters.CountAsync(x => x.ServiceID == 32));
            var stored = await db.LabTestResults.Where(x => x.MemoID == 1250 && x.ServiceID == 32).ToListAsync();
            Assert.Equal(3, stored.Count);
            Assert.All(stored, r => Assert.Null(r.ParameterID));

            // Group ordering puts IMG# after WBC and PDW/PCT after Platelets (before ESR).
            var templates = await db.LabTestParameters.Where(x => x.ServiceID == 32).OrderBy(x => x.SortOrder).ToListAsync();
            var combined = templates.Select(t => new LabTestResult { ParameterID = t.ID, ParameterName = t.ParameterName }).Concat(stored).ToList();
            var ordered = LabGatewayService.OrderResultsWithRelatedGroups(templates, combined).Select(x => x.ParameterName).ToArray();
            Assert.Equal(["Haemoglobin", "Total Leucocyte Count", "IMG#", "Platelet Count", "PDW", "PCT", "ESR"], ordered);

            // Removal restores incoming row to Received.
            var pdwId = stored.Single(x => x.ParameterName == "PDW").ID;
            Assert.True(await service.RemoveExtraMachineParameterAsync(pdwId, reviewer: 7));
        }

        var afterRemove = await service.FillReportDraftAsync(1250, 32, reviewer: 7);
        Assert.Equal(["PDW"], afterRemove.ExtraParameters!.Select(x => x.Name).ToArray());
    }

    [Fact]
    public async Task Machine_unit_overrides_report_unit_for_unconverted_values_and_falls_back_when_blank()
    {
        var factory = await SeedAsync();
        await using (var db = factory.CreateDbContext())
        {
            db.LabTestParameters.AddRange(
                new LabTestParameter { ID = 8, ServiceID = 32, ParameterName = "Total Leucocyte Count", Unit = "10^9/L", ReferenceRange = "4 - 11" },
                new LabTestParameter { ID = 9, ServiceID = 32, ParameterName = "RDW-SD", Unit = "fL", ReferenceRange = "37 - 54" });
            db.LabGatewayMappings.AddRange(
                new LabGatewayMapping { GatewayID = GatewayId, DeviceID = "BC760", TestCode = "WBC", ParameterID = 8, ServiceID = 32, ExpectedUnit = "10^3/uL", ReportUnit = "10^9/L" },
                new LabGatewayMapping { GatewayID = GatewayId, DeviceID = "BC760", TestCode = "RDW-SD", ParameterID = 9, ServiceID = 32, ExpectedUnit = "", ReportUnit = "fL" });
            await db.SaveChangesAsync();
        }

        var service = new LabGatewayService(factory);
        var wbcReq = Payload(); wbcReq.TestCode = "WBC"; wbcReq.Value = "7.24"; wbcReq.Unit = "10^3/uL";
        var rdwReq = Payload(); rdwReq.TestCode = "RDW-SD"; rdwReq.Value = "45.0"; rdwReq.Unit = "";
        await service.ReceiveAsync(GatewayId, wbcReq);
        await service.ReceiveAsync(GatewayId, rdwReq);
        await service.FillReportDraftAsync(1250, 32, reviewer: 7);

        await using var check = factory.CreateDbContext();
        var wbc = await check.LabTestResults.SingleAsync(x => x.MemoID == 1250 && x.ParameterID == 8);
        var rdw = await check.LabTestResults.SingleAsync(x => x.MemoID == 1250 && x.ParameterID == 9);
        Assert.Equal("10^3/uL", wbc.Unit);
        Assert.Equal("fL", rdw.Unit);
    }

    [Fact]
    public void Differential_count_check_flags_non_100_on_cbc_and_ignores_absolute_counts()
    {
        var rows = new List<LabTestResult>
        {
            new() { ParameterName = "Differential Leucocyte Count", Flag = "Header" },
            new() { ParameterName = "Neutrophil", ResultValue = "63", Unit = "%" },
            new() { ParameterName = "Lymphocyte", ResultValue = "22.6", Unit = "%" },
            new() { ParameterName = "Monocyte", ResultValue = "07", Unit = "%" },
            new() { ParameterName = "Eosinophil", ResultValue = "06", Unit = "%" },
            new() { ParameterName = "Basophil", ResultValue = "00", Unit = "%" },
            new() { ParameterName = "Absolute Leucocyte Count", Flag = "Header" },
            new() { ParameterName = "Absolute Neutrophil", ResultValue = "4.62", Unit = "10^3/uL" },
            new() { ParameterName = "IMG%", ResultValue = "0.5", Unit = "%" }
        };

        var check = LabReportRules.EvaluateDifferentialCount("CBC, ESR", rows);
        Assert.True(check.Applies);
        Assert.False(check.IsHundred);
        Assert.Equal(98.6m, check.Total);
        Assert.Equal(5, check.Items.Count);
        Assert.Equal(64.4m, check.SuggestedNeutrophil);
        Assert.Equal(24.0m, check.SuggestedLymphocyte);
        Assert.Equal(63.7m, check.SplitNeutrophil);
        Assert.Equal(23.3m, check.SplitLymphocyte);
        Assert.Equal(100.0m, check.SplitNeutrophil!.Value + check.SplitLymphocyte!.Value + 7m + 6m + 0m);

        rows[1].ResultValue = "64.4";
        var ok = LabReportRules.EvaluateDifferentialCount("CBC (Complete Blood Count) with ESR", rows);
        Assert.True(ok.Applies);
        Assert.True(ok.IsHundred);
        Assert.Equal(100.0m, ok.Total);

        var nonCbc = LabReportRules.EvaluateDifferentialCount("Uric Acid", rows);
        Assert.False(nonCbc.Applies);
    }

    internal static GatewayResultRequest Payload() => new() { EventId = Guid.NewGuid(), DeviceId = "BC760", SampleId = "SMP-1250-32", TestCode = "HGB", Value = "12.1", Unit = "g/dL", Flag = "H", SourceStatus = "F" };
    private static async Task<TestFactory> SeedAsync()
    {
        var factory = new TestFactory(); await using var db = factory.CreateDbContext();
        db.LabGatewayClients.Add(new() { ID = GatewayId, Name = "Lab PC", TokenHash = new string('A', 64) });
        db.Services.Add(new() { ID = 32, Name = "CBC" });
        db.LabTestParameters.Add(new() { ID = 7, ServiceID = 32, ParameterName = "Haemoglobin", Unit = "g/dL", ReferenceRange = "11-16" });
        db.LabGatewayMappings.Add(new() { GatewayID = GatewayId, DeviceID = "BC760", TestCode = "HGB", ParameterID = 7, ServiceID = 32, ExpectedUnit = "g/dL" });
        db.EmergencyMemos.Add(new() { ID = 1250, PatientID = "PATIENT-A", PatientName = "Test Patient", Items = [new() { TestID = 32, Quantity = 1 }] });
        db.EmergencyMemos.Add(new() { ID = 1251, PatientID = "PATIENT-A", PatientName = "Test Patient", Items = [new() { TestID = 32, Quantity = 1 }] });
        db.LabSampleCollections.Add(new() { MemoID = 1250, ServiceID = 32, CollectedAt = DateTime.Now, Status = "Collected" });
        await db.SaveChangesAsync(); return factory;
    }
    private sealed class TestFactory : IDbContextFactory<HpmDbContext>
    {
        private readonly string name = Guid.NewGuid().ToString();
        public HpmDbContext CreateDbContext() => new(new DbContextOptionsBuilder<HpmDbContext>().UseInMemoryDatabase(name)
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options);
    }
}
