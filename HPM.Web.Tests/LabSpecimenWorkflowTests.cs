using Hpm.LabIntegration;
using HPM.Web.Data;
using HPM.Web.Data.Entities;
using HPM.Web.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace HPM.Web.Tests;

public sealed class LabSpecimenWorkflowTests
{
    [Fact]
    public async Task Publishing_imported_results_preserves_values_and_opens_preview_without_navigation()
    {
        var f = await SeedAsync(); var specimens = new LabSpecimenService(f);
        var tube = await specimens.CreateAsync(5201, "Serum", [new(11, 1), new(12, 1)], 7);
        await specimens.TransitionAsync(tube, "Collect", 7); await specimens.TransitionAsync(tube, "Receive", 7);
        await ImportAsync(f, tube, "ALT", "25"); await ImportAsync(f, tube, "CREA", "1.0");
        await using var db = f.CreateDbContext();
        var bill = await db.EmergencyMemos.AsNoTracking().Include(x => x.Items).SingleAsync(x => x.ID == 5201);
        var before = await db.LabTestResults.AsNoTracking().OrderBy(x => x.ID).ToListAsync();
        var view = new HPM.Web.Components.Pages.DiagnosticResults();
        var type = view.GetType();
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        void Property(string name, object value) => type.GetProperty(name, flags)!.SetValue(view, value);
        void Field(string name, object value) => type.GetField(name, flags)!.SetValue(view, value);
        Property("DbFactory", f); Property("AuthStateProvider", new PublishAuth());
        Property("I18n", new HPM.Web.Localization.I18nService()); Property("Navigation", new PublishNav());
        Field("selectedMemo", bill); Field("orderItems", bill.Items); Field("allResults", before);
        Field("activeTestId", 41); Field("currentTestResults", before.Where(x => x.ServiceID == 41).ToList());
        var snapshot = (string)type.GetMethod("BuildDraftSnapshot", flags)!.Invoke(view, null)!;
        Field("draftSnapshot", snapshot); Field("selectedDoctorId", 5);
        Field("checkedByTechnologist", "Lab Technician"); // publishing needs Check By and Finalize By
        await (Task)type.GetMethod("PublishAsync", flags)!.Invoke(view, null)!;
        Assert.True((bool)type.GetField("showMachineReportPreview", flags)!.GetValue(view)!);
        Assert.False((bool)type.GetField("showReportPreview", flags)!.GetValue(view)!);
        var after = await db.LabTestResults.AsNoTracking().OrderBy(x => x.ID).ToListAsync();
        Assert.Equal(before.Select(x => (x.ID, x.ParameterID, x.SpecimenID, x.ResultValue, x.Unit)), after.Select(x => (x.ID, x.ParameterID, x.SpecimenID, x.ResultValue, x.Unit)));
        // Only the test open in the editor is published; the bill's other test stays a draft.
        Assert.All(after.Where(x => x.ServiceID == 41), x => { Assert.True(x.IsVerified); Assert.Equal(5, x.ReportedBy); Assert.NotNull(x.ReportedAt); });
        Assert.All(after.Where(x => x.ServiceID != 41), x => Assert.False(x.IsVerified));
    }

    [Fact]
    public async Task Publishing_an_edited_machine_value_and_clinical_comment_keeps_the_machine_original()
    {
        var f = await SeedAsync(); var specimens = new LabSpecimenService(f);
        var tube = await specimens.CreateAsync(5201, "Serum", [new(11, 1), new(12, 1)], 7);
        await specimens.TransitionAsync(tube, "Collect", 7); await specimens.TransitionAsync(tube, "Receive", 7);
        await ImportAsync(f, tube, "ALT", "25"); await ImportAsync(f, tube, "CREA", "1.0");
        await using var db = f.CreateDbContext();
        var bill = await db.EmergencyMemos.AsNoTracking().Include(x => x.Items).SingleAsync(x => x.ID == 5201);
        var before = await db.LabTestResults.AsNoTracking().OrderBy(x => x.ID).ToListAsync();
        Assert.All(before, x => Assert.Equal(x.ResultValue, x.MachineValue));
        var view = new HPM.Web.Components.Pages.DiagnosticResults();
        var type = view.GetType();
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        void Property(string name, object value) => type.GetProperty(name, flags)!.SetValue(view, value);
        void Field(string name, object value) => type.GetField(name, flags)!.SetValue(view, value);
        Property("DbFactory", f); Property("AuthStateProvider", new PublishAuth());
        Property("I18n", new HPM.Web.Localization.I18nService()); Property("Navigation", new PublishNav());
        var current = before.Where(x => x.ServiceID == 41).ToList();
        Field("selectedMemo", bill); Field("orderItems", bill.Items); Field("allResults", before);
        Field("activeTestId", 41); Field("currentTestResults", current);
        Field("draftSnapshot", (string)type.GetMethod("BuildDraftSnapshot", flags)!.Invoke(view, null)!); Field("selectedDoctorId", 5);
        Field("checkedByTechnologist", "Saddam");
        var edited = current.Single();
        var machine = edited.ResultValue;
        edited.ResultValue = "31"; edited.Flag = "High";
        const string comment = "First line\nSecond line";
        type.GetMethod("SetClinicalComment", flags)!.Invoke(view, [null, comment]);
        await (Task)type.GetMethod("PublishAsync", flags)!.Invoke(view, null)!;
        Assert.True((bool)type.GetField("showMachineReportPreview", flags)!.GetValue(view)!);
        var row = await db.LabTestResults.AsNoTracking().SingleAsync(x => x.ID == edited.ID);
        Assert.Equal("31", row.ResultValue); Assert.Equal("High", row.Flag);
        Assert.Equal(machine, row.MachineValue); Assert.Equal(7, row.EditedBy); Assert.NotNull(row.EditedAt);
        Assert.True(row.IsVerified);
        var savedComment = await db.LabTestResults.AsNoTracking().SingleAsync(x => x.ParameterName == "Clinical Comment");
        Assert.Equal(comment, savedComment.ResultValue);
        Assert.Equal(row.SpecimenID, savedComment.SpecimenID);
        Assert.Equal(row.ServiceID, savedComment.ServiceID);
        Assert.True(savedComment.IsVerified);
        Assert.Equal("Saddam", (await db.LabSampleCollections.AsNoTracking().SingleAsync(x => x.MemoID == 5201 && x.ServiceID == 41)).Technologist);
        var other = await db.LabTestResults.AsNoTracking().SingleAsync(x => x.ServiceID != 41);
        Assert.Equal(other.MachineValue, other.ResultValue); Assert.Null(other.EditedBy);
    }

    private sealed class PublishAuth : Microsoft.AspNetCore.Components.Authorization.AuthenticationStateProvider
    {
        public override Task<Microsoft.AspNetCore.Components.Authorization.AuthenticationState> GetAuthenticationStateAsync() => Task.FromResult(new Microsoft.AspNetCore.Components.Authorization.AuthenticationState(new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity([
            new(System.Security.Claims.ClaimTypes.NameIdentifier, "7"), new(System.Security.Claims.ClaimTypes.Role, HPM.Web.Security.RoleNames.Administrator)], "Fixture"))));
    }
    private sealed class PublishNav : Microsoft.AspNetCore.Components.NavigationManager
    {
        public PublishNav() => Initialize("http://localhost/", "http://localhost/diagnostic/pathology-results?memoId=5201");
        protected override void NavigateToCore(string uri, bool forceLoad) => throw new InvalidOperationException("Publishing must open the inline preview, not navigate away.");
    }

    [Fact]
    public async Task Unknown_source_training_results_cannot_be_verified_or_released_even_by_administrator()
    {
        var f = await SeedAsync();
        await using (var db = f.CreateDbContext())
        {
            (await db.EmergencyMemos.SingleAsync(x => x.ID == 5201)).Remarks = LabTrainingGuard.Marker + " unknown source replay";
            await db.SaveChangesAsync();
        }
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => new LabReportReleaseService(f).VerifyAsync(5201, [41], 5, 7, true));
        Assert.Contains("TEST ONLY", failure.Message);
        await using var check = f.CreateDbContext();
        await Assert.ThrowsAsync<InvalidOperationException>(() => LabReportReleaseService.ValidateAsync(check, 5201, [41], true));
    }

    [Fact]
    public async Task Removing_bill_training_note_does_not_remove_persisted_training_specimen_guard()
    {
        var f = await SeedAsync();
        await new LabSpecimenService(f).CreateAsync(5201, "TEST ONLY - BC760 source sample 1", [new(11, 1)], 7);
        await using var db = f.CreateDbContext();
        Assert.True(await LabTrainingGuard.IsTrainingAsync(db, 5201));
        await Assert.ThrowsAsync<InvalidOperationException>(() => LabTrainingGuard.EnsureClinicalReleaseAllowedAsync(db, 5201));
        Assert.False(await LabTrainingGuard.IsTrainingAsync(db, 5278));
    }

    [Fact]
    public async Task One_tube_routes_different_tests_to_the_original_bill_and_preserves_event_provenance()
    {
        var f = await SeedAsync(); var specimens = new LabSpecimenService(f);
        var tube = await specimens.CreateAsync(5201, "Serum", [new(11, 1), new(12, 1)], 7);
        await specimens.TransitionAsync(tube, "Collect", 7); await specimens.TransitionAsync(tube, "Receive", 8);
        await ImportAsync(f, tube, "ALT", "25"); await ImportAsync(f, tube, "CREA", "1.0");
        await using var db = f.CreateDbContext();
        var rows = await db.LabTestResults.OrderBy(x => x.ServiceID).ToListAsync();
        Assert.Equal(2, rows.Count); Assert.All(rows, x => { Assert.Equal(5201, x.MemoID); Assert.Equal(tube, x.SpecimenID); Assert.NotNull(x.ParameterID); Assert.False(x.IsVerified); });
        Assert.Equal(new long?[] { 11, 12 }, rows.Select(x => x.MemoItemID));
        Assert.DoesNotContain(rows, x => x.MemoID == 5278);
        Assert.Equal(3, await db.LabSpecimenEvents.CountAsync());
    }

    [Fact]
    public async Task Unreceived_rejected_replaced_and_legacy_ids_cannot_supply_new_tube_results()
    {
        var f = await SeedAsync(); var s = new LabSpecimenService(f);
        var old = await s.CreateAsync(5201, "Serum", [new(11, 1)], 7);
        Assert.Contains("not received", await TryImportAsync(f, await CodeAsync(f, old), "ALT", "25"));
        await s.TransitionAsync(old, "Collect", 7); await s.TransitionAsync(old, "Receive", 8);
        Assert.Contains("Legacy barcode is blocked", await TryImportAsync(f, "SMP-5201-41", "ALT", "25"));
        await s.TransitionAsync(old, "Reject", 7, "Insufficient sample");
        var replacement = await s.CreateAsync(5201, "Serum", [new(11, 1)], 7, replacesId: old);
        Assert.NotEqual(old, replacement);
        await s.TransitionAsync(replacement, "Collect", 7); await s.TransitionAsync(replacement, "Receive", 8);
        Assert.Contains("not received", await TryImportAsync(f, await CodeAsync(f, old), "ALT", "99"));
        await ImportAsync(f, replacement, "ALT", "25");
        await using var db = f.CreateDbContext(); Assert.Equal("25", (await db.LabTestResults.SingleAsync()).ResultValue);
        Assert.Equal("Replaced", (await db.LabSpecimens.SingleAsync(x => x.ID == old)).Status);
        Assert.NotNull((await db.LabSpecimens.SingleAsync(x => x.ID == old)).CollectedAt);
    }

    [Fact]
    public async Task Aliquot_links_to_parent_and_parent_rejection_blocks_delayed_child_results()
    {
        var f = await SeedAsync(); var s = new LabSpecimenService(f);
        var parent = await s.CreateAsync(5201, "Serum", [new(11, 1), new(12, 1)], 7);
        await s.TransitionAsync(parent, "Collect", 7); await s.TransitionAsync(parent, "Receive", 8);
        var child = await s.CreateAsync(5201, "Serum aliquot", [new(12, 1)], 7, parentId: parent);
        await s.TransitionAsync(child, "Receive", 8);
        await s.TransitionAsync(parent, "Reject", 7, "Specimen compromised");
        Assert.Contains("not received", await TryImportAsync(f, await CodeAsync(f, child), "CREA", "1"));
        await using var db = f.CreateDbContext(); Assert.Empty(await db.LabTestResults.ToListAsync());
    }

    [Fact]
    public async Task Repeated_occurrences_remain_distinct_and_ambiguous_overlap_is_held()
    {
        var f = await SeedAsync(); await using (var db = f.CreateDbContext()) { (await db.EmergencyMemoItems.SingleAsync(x => x.ID == 11)).Quantity = 2; await db.SaveChangesAsync(); }
        var s = new LabSpecimenService(f);
        var first = await s.CreateAsync(5201, "Serum", [new(11, 1)], 7);
        var second = await s.CreateAsync(5201, "Serum", [new(11, 2)], 7);
        foreach (var id in new[] { first, second }) { await s.TransitionAsync(id, "Collect", 7); await s.TransitionAsync(id, "Receive", 8); }
        await ImportAsync(f, first, "ALT", "25"); await ImportAsync(f, second, "ALT", "28");
        await using var verify = f.CreateDbContext(); Assert.Equal(new int?[] { 1, 2 }, (await verify.LabTestResults.OrderBy(x => x.Occurrence).ToListAsync()).Select(x => x.Occurrence));
        Assert.Contains("already exists", await TryImportAsync(f, await CodeAsync(f, first), "ALT", "30"));
    }

    [Fact]
    public async Task Changed_patient_wrong_bill_and_duplicate_active_assignment_are_rejected()
    {
        var f = await SeedAsync(); var s = new LabSpecimenService(f);
        await Assert.ThrowsAsync<InvalidOperationException>(() => s.CreateAsync(5201, "Serum", [new(13, 1)], 7));
        var tube = await s.CreateAsync(5201, "Serum", [new(11, 1)], 7);
        await Assert.ThrowsAsync<InvalidOperationException>(() => s.CreateAsync(5201, "Serum", [new(11, 1)], 7));
        await s.TransitionAsync(tube, "Collect", 7); await s.TransitionAsync(tube, "Receive", 8);
        await using (var db = f.CreateDbContext()) { (await db.EmergencyMemos.SingleAsync(x => x.ID == 5201)).PatientID = "OTHER"; await db.SaveChangesAsync(); }
        Assert.Contains("identity", await TryImportAsync(f, await CodeAsync(f, tube), "ALT", "25"));
    }

    [Fact]
    public async Task Incomplete_unverified_or_returned_reports_cannot_be_finalized()
    {
        var f = await SeedAsync(); var s = new LabSpecimenService(f); var release = new LabReportReleaseService(f);
        var tube = await s.CreateAsync(5201, "Serum", [new(11, 1), new(12, 1)], 7);
        await s.TransitionAsync(tube, "Collect", 7); await s.TransitionAsync(tube, "Receive", 8);
        await ImportAsync(f, tube, "ALT", "25");
        await Assert.ThrowsAsync<InvalidOperationException>(() => release.VerifyAsync(5201, [41, 42], 5, 7, true));
        await using (var db = f.CreateDbContext()) Assert.All(await db.LabTestResults.ToListAsync(), x => Assert.False(x.IsVerified));
        await ImportAsync(f, tube, "CREA", "1.0");
        await using (var db = f.CreateDbContext()) await Assert.ThrowsAsync<InvalidOperationException>(() => LabReportReleaseService.ValidateAsync(db, 5201, [41, 42], true));
        await release.VerifyAsync(5201, [41], 5, 7, true);
        await using (var db = f.CreateDbContext()) { Assert.True((await db.LabTestResults.SingleAsync(x => x.ServiceID == 41)).IsVerified); Assert.False((await db.LabTestResults.SingleAsync(x => x.ServiceID == 42)).IsVerified); }
        await release.VerifyAsync(5201, [42], 5, 7, true);
        await using (var db = f.CreateDbContext()) await LabReportReleaseService.ValidateAsync(db, 5201, [41, 42], true);
    }

    [Fact]
    public async Task Lab_staff_verify_only_as_their_own_linked_signatory()
    {
        var f = await SeedAsync(); var s = new LabSpecimenService(f); var release = new LabReportReleaseService(f);
        var tube = await s.CreateAsync(5201, "Serum", [new(11, 1)], 7);
        await s.TransitionAsync(tube, "Collect", 7); await s.TransitionAsync(tube, "Receive", 8);
        await ImportAsync(f, tube, "ALT", "25");
        await using (var db = f.CreateDbContext())
        {
            db.LabConsultants.Add(new LabConsultant { ID = 31, Name = "Biochemist One", Is_Active = true });
            db.LabConsultants.Add(new LabConsultant { ID = 32, Name = "Someone Else", Is_Active = true });
            db.Users.Add(new HPM.Web.Security.AppUser { Id = 70, UserName = "bio", LabConsultantID = 31 });
            db.Users.Add(new HPM.Web.Security.AppUser { Id = 71, UserName = "tech" });
            await db.SaveChangesAsync();
        }
        // No linked signatory, or someone else's signatory: refused.
        await Assert.ThrowsAsync<InvalidOperationException>(() => release.VerifyAsync(5201, [41], -31, 71, false));
        await Assert.ThrowsAsync<InvalidOperationException>(() => release.VerifyAsync(5201, [41], -32, 70, false));
        await using (var db = f.CreateDbContext()) Assert.False((await db.LabTestResults.SingleAsync(x => x.ServiceID == 41)).IsVerified);
        // Own linked signatory: verified and signed as that consultant.
        await release.VerifyAsync(5201, [41], -31, 70, false);
        await using (var check = f.CreateDbContext())
        {
            var row = await check.LabTestResults.SingleAsync(x => x.ServiceID == 41);
            Assert.True(row.IsVerified); Assert.Equal(-31, row.ReportedBy);
        }
    }

    [Fact]
    public async Task Lab_staff_who_sign_for_others_may_finalize_in_another_consultants_name()
    {
        var f = await SeedAsync(); var s = new LabSpecimenService(f); var release = new LabReportReleaseService(f);
        var tube = await s.CreateAsync(5201, "Serum", [new(11, 1)], 7);
        await s.TransitionAsync(tube, "Collect", 7); await s.TransitionAsync(tube, "Receive", 8);
        await ImportAsync(f, tube, "ALT", "25");
        await using (var db = f.CreateDbContext())
        {
            db.LabConsultants.Add(new LabConsultant { ID = 32, Name = "Someone Else", Is_Active = true });
            db.Users.Add(new HPM.Web.Security.AppUser { Id = 71, UserName = "tech" });
            await db.SaveChangesAsync();
        }
        // A lab technician with no signatory of their own picks another consultant: published in that name.
        await release.VerifyAsync(5201, [41], -32, 71, false, anySigner: true);
        await using var check = f.CreateDbContext();
        var row = await check.LabTestResults.SingleAsync(x => x.ServiceID == 41);
        Assert.True(row.IsVerified); Assert.Equal(-32, row.ReportedBy);
    }

    [Theory]
    [InlineData("2612080001", true)] [InlineData("100000000001", true)] [InlineData("100000000001\n", false)]
    [InlineData("010000000001", false)] [InlineData("261208001", false)] [InlineData("P000125", false)] [InlineData("SMP-5201-41", false)]
    public void Numeric_tube_ids_require_exact_unique_format(string value, bool valid) => Assert.Equal(valid, LabTubeCode.IsTubeCode(value));

    [Fact]
    public async Task New_tubes_get_a_running_number_that_is_never_reused()
    {
        var f = await SeedAsync(); var s = new LabSpecimenService(f);
        var first = await s.CreateAsync(5201, "Serum", [new(11, 1)], 7);
        Assert.Equal("1000000001", await CodeAsync(f, first));

        // The last tube is deleted: its number is not given to the next tube, so the gap shows.
        await using (var db = f.CreateDbContext())
        {
            db.LabSpecimenTests.RemoveRange(db.LabSpecimenTests.Where(x => x.SpecimenID == first));
            db.LabSpecimenEvents.RemoveRange(db.LabSpecimenEvents.Where(x => x.SpecimenID == first));
            db.LabSpecimens.Remove(await db.LabSpecimens.SingleAsync(x => x.ID == first));
            await db.SaveChangesAsync();
        }
        var second = await s.CreateAsync(5201, "Serum", [new(11, 1)], 7);
        Assert.Equal("1000000002", await CodeAsync(f, second));
        Assert.True(LabTubeCode.IsTubeCode("1000000002"));
        Assert.Throws<InvalidOperationException>(() => LabTubeCode.Running(LabTubeCode.MaxRunningSerial + 1));
    }

    [Fact]
    public async Task Multiple_occurrences_on_one_tube_are_held_instead_of_guessing()
    {
        var f = await SeedAsync(); await using (var db = f.CreateDbContext()) { (await db.EmergencyMemoItems.SingleAsync(x => x.ID == 11)).Quantity = 2; await db.SaveChangesAsync(); }
        var s = new LabSpecimenService(f); var tube = await s.CreateAsync(5201, "Serum", [new(11, 1), new(11, 2)], 7);
        await s.TransitionAsync(tube, "Collect", 7); await s.TransitionAsync(tube, "Receive", 8);
        Assert.Contains("Ambiguous", await TryImportAsync(f, await CodeAsync(f, tube), "ALT", "25"));
        await using var verify = f.CreateDbContext(); Assert.Empty(await verify.LabTestResults.ToListAsync());
    }

    [Fact]
    public async Task Missing_final_status_needs_explicit_suitability_confirmation_and_keeps_audit_detail()
    {
        var f = await SeedAsync(); var s = new LabSpecimenService(f);
        var tube = await s.CreateAsync(5201, "Serum", [new(11, 1)], 7);
        await s.TransitionAsync(tube, "Collect", 7); await s.TransitionAsync(tube, "Receive", 8);
        var gateway = new LabGatewayService(f);
        var payload = new GatewayResultRequest { EventId = Guid.NewGuid(), DeviceId = "BS240", SampleId = await CodeAsync(f, tube), TestCode = "ALT", Value = "25", Unit = "U/L" };
        await gateway.ReceiveAsync(Gateway, payload);
        long id; await using (var db = f.CreateDbContext()) id = (await db.LabGatewayIncomingResults.SingleAsync()).ID;
        Assert.Contains("explicitly acknowledge", await gateway.ImportAsync(id, 7));
        Assert.Contains("no final status", await gateway.ImportAsync(id, 7, confirmMissingStatus: true));
        await using var verify = f.CreateDbContext(); Assert.False((await verify.LabTestResults.SingleAsync()).IsVerified);
        Assert.Equal(7, (await verify.LabGatewayIncomingResults.SingleAsync()).ReviewedBy);
    }

    [Fact]
    public async Task Report_opening_preserves_machine_source_and_existing_editable_draft()
    {
        var f = await SeedAsync(); var specimens = new LabSpecimenService(f);
        var tube = await specimens.CreateAsync(5201, "Serum", [new(11, 1)], 7);
        await specimens.TransitionAsync(tube, "Collect", 7);
        await specimens.TransitionAsync(tube, "Receive", 8);
        var barcode = await CodeAsync(f, tube);
        var gateway = new LabGatewayService(f);
        await using (var db = f.CreateDbContext())
        {
            var map = await db.LabGatewayMappings.SingleAsync(x => x.TestCode == "ALT");
            map.ExpectedUnit = "ukat/L"; map.ReportUnit = "U/L"; map.ValueFactor = 60;
            db.LabTestResults.Add(new() { MemoID = 5201, ServiceID = 41, ParameterID = 1, ParameterName = "ALT", ResultValue = "42", Unit = "U/L" });
            await db.SaveChangesAsync();
        }
        await gateway.ReceiveAsync(Gateway, new() { EventId = Guid.NewGuid(), DeviceId = "BS240", SampleId = barcode, TestCode = "ALT", Value = "0.5", Unit = "ukat/L", SourceStatus = "F" });
        Assert.Equal(new long[] { 5201 }, await gateway.BillsWithMachineResultsAsync([5201, 5278]));
        var arrival = Assert.Single(await gateway.TubesWithMachineResultsAsync([5201, 5278]));
        Assert.Equal((5201L, barcode, "BS240", 1), (arrival.MemoID, arrival.Barcode, arrival.Devices, arrival.Results));
        Assert.Empty((await gateway.FillReportDraftAsync(5201, 41, 7)).Runs);
        await gateway.FillReportDraftAsync(5201, 41, 7);

        await using var verify = f.CreateDbContext();
        var result = await verify.LabTestResults.Include(x => x.MachineSourceResult).SingleAsync();
        Assert.Equal("42", result.ResultValue);
        Assert.Equal("30", result.MachineValue);
        Assert.Equal("0.5", result.MachineSourceResult!.Value);
        Assert.Equal("ukat/L", result.MachineSourceResult.Unit);
        Assert.Equal(tube, result.SpecimenID);
        Assert.False(result.IsVerified);
        result.ResultValue = "45";
        await verify.SaveChangesAsync();
        Assert.Equal("0.5", (await verify.LabGatewayIncomingResults.SingleAsync()).Value);
    }

    [Fact]
    public async Task Report_opening_imports_the_latest_machine_run_even_without_final_status()
    {
        var f = await SeedAsync(); var specimens = new LabSpecimenService(f);
        var tube = await specimens.CreateAsync(5201, "Serum", [new(11, 1)], 7);
        await specimens.TransitionAsync(tube, "Collect", 7);
        await specimens.TransitionAsync(tube, "Receive", 8);
        var barcode = await CodeAsync(f, tube);
        var gateway = new LabGatewayService(f);
        await gateway.ReceiveAsync(Gateway, new() { EventId = Guid.NewGuid(), DeviceId = "BS240", SampleId = barcode, TestCode = "ALT", Value = "20", Unit = "U/L", SourceStatus = "F", CompletedAtRaw = "20261212110000" });
        await gateway.ReceiveAsync(Gateway, new() { EventId = Guid.NewGuid(), DeviceId = "BS240", SampleId = barcode, TestCode = "ALT", Value = "25", Unit = "U/L", CompletedAtRaw = "20261212120000" });
        Assert.Empty((await gateway.FillReportDraftAsync(5201, 41, 7)).Runs);
        Assert.Empty((await gateway.FillReportDraftAsync(5201, 41, 7)).Runs);
        await using var db = f.CreateDbContext();
        var result = await db.LabTestResults.SingleAsync();
        Assert.Equal("25", result.ResultValue);
        Assert.False(result.IsVerified);
        Assert.Equal("Received", (await db.LabGatewayIncomingResults.SingleAsync(x => x.Value == "20")).Status);
    }

    [Fact]
    public async Task Report_opening_imports_every_parameter_of_a_chemistry_run_stamped_per_test()
    {
        var f = await SeedAsync(); var specimens = new LabSpecimenService(f);
        await using (var seed = f.CreateDbContext())
        {
            seed.LabTestParameters.AddRange(new LabTestParameter { ID = 3, ServiceID = 41, ParameterName = "Triglycerides", Unit = "mg/dL" },
                new LabTestParameter { ID = 4, ServiceID = 41, ParameterName = "HDL", Unit = "mg/dL" });
            seed.LabGatewayMappings.AddRange(new LabGatewayMapping { GatewayID = Gateway, DeviceID = "BS240", TestCode = "TG", ParameterID = 3, ServiceID = 41, ExpectedUnit = "mg/dL" },
                new LabGatewayMapping { GatewayID = Gateway, DeviceID = "BS240", TestCode = "HDL", ParameterID = 4, ServiceID = 41, ExpectedUnit = "mg/dL" });
            await seed.SaveChangesAsync();
        }
        var tube = await specimens.CreateAsync(5201, "Serum", [new(11, 1)], 7);
        await specimens.TransitionAsync(tube, "Collect", 7);
        await specimens.TransitionAsync(tube, "Receive", 8);
        var barcode = await CodeAsync(f, tube);
        var gateway = new LabGatewayService(f);
        // BS-240 stamps each test with its own completion time.
        await gateway.ReceiveAsync(Gateway, new() { EventId = Guid.NewGuid(), DeviceId = "BS240", SampleId = barcode, TestCode = "ALT", Value = "38", Unit = "U/L", SourceStatus = "F", CompletedAtRaw = "20261222160012" });
        await gateway.ReceiveAsync(Gateway, new() { EventId = Guid.NewGuid(), DeviceId = "BS240", SampleId = barcode, TestCode = "TG", Value = "173", Unit = "mg/dL", SourceStatus = "F", CompletedAtRaw = "20261222160423" });
        await gateway.ReceiveAsync(Gateway, new() { EventId = Guid.NewGuid(), DeviceId = "BS240", SampleId = barcode, TestCode = "HDL", Value = "60", Unit = "mg/dL", SourceStatus = "F", CompletedAtRaw = "20261222160517" });

        await gateway.FillReportDraftAsync(5201, 41, 7);

        await using var db = f.CreateDbContext();
        var values = await db.LabTestResults.Where(x => x.MemoID == 5201 && x.ServiceID == 41).ToDictionaryAsync(x => x.ParameterName, x => x.ResultValue);
        Assert.Equal("38", values["ALT"]);
        Assert.Equal("173", values["Triglycerides"]);
        Assert.Equal("60", values["HDL"]);
        Assert.All(await db.LabGatewayIncomingResults.ToListAsync(), x => Assert.Equal("Imported", x.Status));
    }

    [Fact]
    public void Machine_runs_split_on_a_repeated_test_code_or_a_long_gap()
    {
        var gw = Guid.NewGuid();
        LabGatewayIncomingResult Row(long id, string code, string at) => new() { ID = id, GatewayID = gw, DeviceID = "BS240", SampleID = "1000000029", TestCode = code, CompletedAtRaw = at };
        var tc = Row(1, "TC", "20261222160012"); var tg = Row(2, "TG", "20261222160423"); var hdl = Row(3, "HDL", "20261222160517");
        var rerun = Row(4, "TG", "20261222161500"); var late = Row(5, "LDL", "20261222190000");
        var key = LabGatewayService.MachineRunKeys([tc, tg, hdl, rerun, late]);
        Assert.Equal(key(tc), key(tg));
        Assert.Equal(key(tc), key(hdl));
        Assert.NotEqual(key(tc), key(rerun));
        Assert.NotEqual(key(rerun), key(late));
    }

    [Fact]
    public async Task Parent_with_imported_aliquot_values_cannot_be_rejected_and_parameter_rename_does_not_allow_overwrite()
    {
        var f = await SeedAsync(); var s = new LabSpecimenService(f);
        var parent = await s.CreateAsync(5201, "Serum", [new(11, 1)], 7);
        await s.TransitionAsync(parent, "Collect", 7); await s.TransitionAsync(parent, "Receive", 8);
        var child = await s.CreateAsync(5201, "Aliquot", [new(11, 1)], 7, parentId: parent);
        await s.TransitionAsync(child, "Receive", 8); await ImportAsync(f, child, "ALT", "25");
        await Assert.ThrowsAsync<InvalidOperationException>(() => s.TransitionAsync(parent, "Reject", 7, "Requires reconciliation"));
        await using (var db = f.CreateDbContext()) { (await db.LabTestParameters.SingleAsync(x => x.ID == 1)).ParameterName = "ALT renamed"; await db.SaveChangesAsync(); }
        Assert.Contains("already exists", await TryImportAsync(f, await CodeAsync(f, child), "ALT", "99"));
        await using var verify = f.CreateDbContext(); Assert.Equal("25", (await verify.LabTestResults.SingleAsync()).ResultValue);
    }

    [Fact]
    public void Specimen_migration_contains_only_additive_feature_schema()
    {
        var migration = new HPM.Web.Data.Migrations.AddLabSpecimenWorkflow();
        Assert.Equal(4, migration.UpOperations.OfType<Microsoft.EntityFrameworkCore.Migrations.Operations.CreateTableOperation>().Count());
        var columns = migration.UpOperations.OfType<Microsoft.EntityFrameworkCore.Migrations.Operations.AddColumnOperation>().ToList();
        Assert.Equal(5, columns.Count); Assert.All(columns, x => { Assert.True(x.IsNullable); Assert.Contains(x.Table, new[] { "Lab_Test_Result", "Lab_Gateway_Incoming_Result" }); });
        Assert.DoesNotContain(migration.UpOperations, x => x is Microsoft.EntityFrameworkCore.Migrations.Operations.DropTableOperation or Microsoft.EntityFrameworkCore.Migrations.Operations.DropColumnOperation);
        Assert.All(migration.UpOperations.OfType<Microsoft.EntityFrameworkCore.Migrations.Operations.CreateTableOperation>(), x => Assert.StartsWith("Lab_", x.Name));
    }

    private static async Task ImportAsync(Factory f, long tube, string code, string value) => Assert.Contains("Imported as unverified", await TryImportAsync(f, await CodeAsync(f, tube), code, value));
    private static async Task<string> CodeAsync(Factory f, long tube)
    {
        await using var db = f.CreateDbContext(); return await db.LabSpecimens.Where(x => x.ID == tube).Select(x => x.Barcode).SingleAsync();
    }
    private static async Task<string> TryImportAsync(Factory f, string barcode, string code, string value)
    {
        var gateway = new LabGatewayService(f); var payload = new GatewayResultRequest { EventId = Guid.NewGuid(), DeviceId = "BS240", SampleId = barcode, TestCode = code, Unit = code == "ALT" ? "U/L" : "mg/dL", Value = value, SourceStatus = "F" };
        await gateway.ReceiveAsync(Gateway, payload);
        await using var db = f.CreateDbContext(); var id = await db.LabGatewayIncomingResults.Where(x => x.EventID == payload.EventId).Select(x => x.ID).SingleAsync();
        return await gateway.ImportAsync(id, 7);
    }
    private static readonly Guid Gateway = Guid.Parse("881aab05-d7dc-4df7-98e5-0dcc1f109020");
    internal static async Task<Factory> SeedAsync()
    {
        var f = new Factory(); await using var db = f.CreateDbContext();
        db.Registrations.Add(new() { PatientID = "P000125", Name = "Test Rahim", Sex = "Male" });
        db.Services.AddRange(new Service { ID = 41, Name = "ALT", DiagnosticType = "Pathology" }, new Service { ID = 42, Name = "Creatinine", DiagnosticType = "Pathology" });
        db.Doctors.Add(new() { ID = 5, Name = "Test verifier" });
        db.EmergencyMemos.AddRange(new CashMemoDInvestigation { ID = 5201, ModuleID = 2, PatientID = "P000125", PatientName = "Test Rahim", Items = [new() { ID = 11, TestID = 41, Quantity = 1 }, new() { ID = 12, TestID = 42, Quantity = 1 }] },
            new CashMemoDInvestigation { ID = 5278, ModuleID = 2, PatientID = "P000125", PatientName = "Test Rahim", Items = [new() { ID = 13, TestID = 41, Quantity = 1 }] });
        db.LabTestParameters.AddRange(new LabTestParameter { ID = 1, ServiceID = 41, ParameterName = "ALT", Unit = "U/L" }, new LabTestParameter { ID = 2, ServiceID = 42, ParameterName = "Creatinine", Unit = "mg/dL" });
        db.LabGatewayClients.Add(new() { ID = Gateway, Name = "Test", TokenHash = new string('A', 64) });
        db.LabGatewayMappings.AddRange(new LabGatewayMapping { GatewayID = Gateway, DeviceID = "BS240", TestCode = "ALT", ParameterID = 1, ServiceID = 41, ExpectedUnit = "U/L" },
            new LabGatewayMapping { GatewayID = Gateway, DeviceID = "BS240", TestCode = "CREA", ParameterID = 2, ServiceID = 42, ExpectedUnit = "mg/dL" });
        await db.SaveChangesAsync(); return f;
    }
    internal sealed class Factory : IDbContextFactory<HpmDbContext>
    {
        private readonly string name = Guid.NewGuid().ToString();
        public string Name => name;
        // Shared root so a context built with other options (e.g. an interceptor) sees the same data.
        public static readonly Microsoft.EntityFrameworkCore.Storage.InMemoryDatabaseRoot Root = new();
        public HpmDbContext CreateDbContext() => new(new DbContextOptionsBuilder<HpmDbContext>().UseInMemoryDatabase(name, Root).ConfigureWarnings(x => x.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options);
    }
}
