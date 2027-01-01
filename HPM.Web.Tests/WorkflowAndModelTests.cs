using HPM.Web.Data;
using HPM.Web.Data.Entities;
using HPM.Web.Security;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;

namespace HPM.Web.Tests;

public sealed class WorkflowAndModelTests
{
    [Theory]
    [InlineData(null, "InProcess", true)]
    [InlineData("Pending", "InProcess", true)]
    [InlineData("Pending", "Collected", true)]
    [InlineData("Collected", "Received", true)]
    [InlineData("Received", "InProcess", true)]
    [InlineData("Pending", "Scheduled", true)]
    [InlineData("Scheduled", "InProcess", true)]
    [InlineData("InProcess", "Completed", true)]
    [InlineData("Pending", "Completed", false)]
    [InlineData("Collected", "InProcess", true)]
    [InlineData("Collected", "Completed", true)]
    [InlineData("Received", "Completed", false)]
    [InlineData("Completed", "InProcess", false)]
    [InlineData("Completed", "Completed", false)]
    public void Diagnostic_status_transitions_are_forward_only(string? current, string next, bool expected) =>
        Assert.Equal(expected, DiagnosticWorkflow.CanAdvance(current, next));

    [Fact]
    public void Diagnostic_tests_route_explicitly_and_support_legacy_category_fallback()
    {
        var category = new ServiceCategory { ID = 200, Name = "Radiology & Imaging" };
        Assert.Equal(DiagnosticTestRouting.Imaging, DiagnosticTestRouting.Resolve(new Service { DiagnosticType = "Imaging" }));
        Assert.Equal(DiagnosticTestRouting.Pathology, DiagnosticTestRouting.Resolve(new Service { DiagnosticType = "Pathology" }, category));
        Assert.Equal(DiagnosticTestRouting.Imaging, DiagnosticTestRouting.Resolve(new Service(), category));
        Assert.Equal(DiagnosticTestRouting.Pathology, DiagnosticTestRouting.Resolve(new Service(), new ServiceCategory { ID = 8, Name = "Pathology" }));
    }

    [Fact]
    public void Materials_take_no_bill_discount()
    {
        var cbc = new Service { ID = 1, Name = "CBC", DiagnosticType = DiagnosticTestRouting.Pathology };
        var needle = new Service { ID = 2, Name = "Needle", DiagnosticType = DiagnosticTestRouting.Material };
        var tube = new Service { ID = 3, Name = "Tube Purple (EDTA)", DiagnosticType = DiagnosticTestRouting.Material };
        Assert.False(DiagnosticTestRouting.IsDiscountExcluded(cbc));
        Assert.True(DiagnosticTestRouting.IsDiscountExcluded(needle));

        // CBC 400 with an auto needle 20 and tube 20: 50% off the bill is 200, so the patient pays 240.
        var lines = new[] { (cbc, 400m), (needle, 20m), (tube, 20m) }
            .Select(x => new DiagnosticBillDiscount.Line(x.Item2, DiagnosticTestRouting.IsDiscountExcluded(x.Item1), null)).ToList();
        var r = DiagnosticBillDiscount.Calculate(lines, billPercent: 50m, billFixed: 0m);
        Assert.Equal(200m, r.TotalDiscount);
        Assert.Equal(new[] { 200m, 0m, 0m }, r.LineDiscounts);
        Assert.Equal(240m, 440m - r.TotalDiscount);
    }

    [Fact]
    public void Bill_discount_skips_tests_with_own_discount_or_not_applicable()
    {
        // ABG 1200 with its own 10%, CBC 400 and 600 take the bill's 5%, a Not Applicable test 1000 takes nothing.
        var lines = new List<DiagnosticBillDiscount.Line>
        {
            new(1200m, false, 10m),
            new(400m, false, null),
            new(600m, false, null),
            new(1000m, true, 15m),
        };
        var r = DiagnosticBillDiscount.Calculate(lines, billPercent: 5m, billFixed: 0m);
        Assert.Equal(120m, r.ItemDiscountTotal);
        Assert.Equal(1000m, r.DiscountableTotal);
        Assert.Equal(50m, r.BillDiscount);
        Assert.Equal(170m, r.TotalDiscount);
        Assert.Equal(new[] { 120m, 20m, 30m, 0m }, r.LineDiscounts);
        Assert.Equal(r.TotalDiscount, r.LineDiscounts.Sum());
    }

    [Fact]
    public void Bill_discount_spreads_rounding_to_the_last_line()
    {
        var lines = new List<DiagnosticBillDiscount.Line> { new(100m, false, null), new(100m, false, null), new(100m, false, null) };
        var r = DiagnosticBillDiscount.Calculate(lines, 0m, 100m);
        Assert.Equal(100m, r.LineDiscounts.Sum());
        Assert.Equal(33.34m, r.LineDiscounts[2]);
    }

    [Fact]
    public void Return_refunds_what_was_paid_for_the_test()
    {
        // CBC 400 got the 10% bill discount (40); the Not Applicable test 1000 got none.
        var cbc = new CashMemoSubDInvestigation { TestID = 1, Rate = 400m, Quantity = 1, DiscountAmount = 40m };
        var na = new CashMemoSubDInvestigation { TestID = 2, Rate = 1000m, Quantity = 1, DiscountAmount = 0m };
        var items = new[] { cbc, na };
        Assert.Equal(1000m, DiagnosticBillDiscount.ReturnValue(items, 40m, new[] { (na, 1) }));
        Assert.Equal(360m, DiagnosticBillDiscount.ReturnValue(items, 40m, new[] { (cbc, 1) }));

        // Older bill without line discounts keeps the proportional rule: 1360 * 1000 / 1400.
        var oldCbc = new CashMemoSubDInvestigation { Rate = 400m, Quantity = 1 };
        var oldNa = new CashMemoSubDInvestigation { Rate = 1000m, Quantity = 1 };
        Assert.Equal(971.43m, DiagnosticBillDiscount.ReturnValue(new[] { oldCbc, oldNa }, 40m, new[] { (oldNa, 1) }));

        // Part of a multi-quantity line.
        var multi = new CashMemoSubDInvestigation { Rate = 500m, Quantity = 2, DiscountAmount = 100m };
        Assert.Equal(450m, DiagnosticBillDiscount.ReturnValue(new[] { multi }, 100m, new[] { (multi, 1) }));
    }

    [Fact]
    public void Not_applicable_discount_type_excludes_test_from_discounts()
    {
        var excluded = new Service { SaleRate = 1000m, DiscountType = DiagnosticTestRouting.DiscountNotApplicable, DiscountValue = 10m };
        Assert.True(DiagnosticTestRouting.IsDiscountExcluded(excluded));
        Assert.Equal(1000m, DiagnosticTestRouting.GetEffectiveSaleRate(excluded));
        Assert.False(DiagnosticTestRouting.IsDiscountExcluded(new Service { DiscountType = "Percent" }));
        Assert.False(DiagnosticTestRouting.IsDiscountExcluded(new Service()));
        Assert.False(DiagnosticTestRouting.IsDiscountExcluded(null));
    }

    [Theory]
    [InlineData(EncounterStatuses.Waiting, EncounterStatuses.InConsultation, true)]
    [InlineData(EncounterStatuses.InConsultation, EncounterStatuses.Completed, true)]
    [InlineData(EncounterStatuses.Waiting, EncounterStatuses.Completed, false)]
    [InlineData(EncounterStatuses.Completed, EncounterStatuses.InConsultation, false)]
    public void Clinical_encounter_status_transitions_are_controlled(string current, string next, bool expected) =>
        Assert.Equal(expected, ClinicalEncounterWorkflow.CanTransition(current, next));

    [Fact]
    public void Operational_roles_are_unique_and_include_lab_technician()
    {
        Assert.Contains(RoleNames.LabTechnician, RoleNames.All);
        Assert.Contains(RoleNames.BloodBankOperator, RoleNames.All);
        Assert.Equal(RoleNames.All.Length, RoleNames.All.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void Module_navigation_permissions_match_operational_roles()
    {
        var doctor = Principal(RoleNames.Doctor);
        Assert.False(ModuleAccess.CanView(doctor, ModuleAccess.PatientRegistration));
        Assert.False(ModuleAccess.CanView(doctor, ModuleAccess.Appointments));
        Assert.True(ModuleAccess.CanView(doctor, ModuleAccess.DoctorQueue));
        Assert.True(ModuleAccess.CanView(doctor, ModuleAccess.DiagnosticResults));
        Assert.True(ModuleAccess.CanView(doctor, ModuleAccess.PharmacyPrescriptions));

        var reception = Principal(RoleNames.Reception);
        Assert.True(ModuleAccess.CanView(reception, ModuleAccess.PatientRegistration));
        Assert.True(ModuleAccess.CanView(reception, ModuleAccess.Appointments));
        Assert.False(ModuleAccess.CanView(reception, ModuleAccess.Accounts));
        Assert.False(ModuleAccess.CanView(reception, ModuleAccess.PharmacyPos));

        var lab = Principal(RoleNames.LabTechnician);
        Assert.True(ModuleAccess.CanView(lab, ModuleAccess.DiagnosticWorklist));
        Assert.True(ModuleAccess.CanView(lab, ModuleAccess.DiagnosticResults));
        Assert.True(ModuleAccess.CanView(lab, ModuleAccess.BloodBank));
        Assert.False(ModuleAccess.CanView(lab, ModuleAccess.DiagnosticBilling));

        var bloodBank = Principal(RoleNames.BloodBankOperator);
        Assert.True(ModuleAccess.CanView(bloodBank, ModuleAccess.BloodBank));
        Assert.False(ModuleAccess.CanView(bloodBank, ModuleAccess.PharmacyStock));

        var pharmacy = Principal(RoleNames.PharmacyOperator);
        Assert.True(ModuleAccess.CanView(pharmacy, ModuleAccess.PharmacyPos));
        Assert.True(ModuleAccess.CanView(pharmacy, ModuleAccess.PharmacyStock));
        Assert.False(ModuleAccess.CanView(pharmacy, ModuleAccess.PatientRegistration));

        var cashier = Principal(RoleNames.Cashier);
        Assert.True(ModuleAccess.CanView(cashier, ModuleAccess.Accounts));
        Assert.True(ModuleAccess.CanView(cashier, ModuleAccess.DiagnosticBilling));
        Assert.False(ModuleAccess.CanView(cashier, ModuleAccess.PatientRegistration));

        var emergency = Principal(RoleNames.EmergencyOperator);
        Assert.True(ModuleAccess.CanView(emergency, ModuleAccess.EmergencyServices));
        Assert.False(ModuleAccess.CanView(emergency, ModuleAccess.OpdTickets));

        var ot = Principal(RoleNames.OTOperator);
        Assert.True(ModuleAccess.CanView(ot, ModuleAccess.OtCashMemos));
        Assert.False(ModuleAccess.CanView(ot, ModuleAccess.EmergencyServices));

        var ipd = Principal(RoleNames.IPDOperator);
        Assert.True(ModuleAccess.CanView(ipd, ModuleAccess.IpdAdmissions));
        Assert.True(ModuleAccess.CanView(ipd, ModuleAccess.IpdBilling));
        Assert.False(ModuleAccess.CanView(ipd, ModuleAccess.PatientRegistration));

        var nurse = Principal(RoleNames.Nurse);
        Assert.True(ModuleAccess.CanView(nurse, ModuleAccess.DoctorQueue));
        Assert.False(ModuleAccess.CanView(nurse, ModuleAccess.IpdBilling));

        var administrator = Principal(RoleNames.Administrator);
        Assert.All(
            new[] { ModuleAccess.PatientRegistration, ModuleAccess.IpdBilling, ModuleAccess.DiagnosticWorklist, ModuleAccess.PharmacyStock, ModuleAccess.Accounts },
            roles => Assert.True(ModuleAccess.CanView(administrator, roles)));
    }

    [Fact]
    public void Model_enforces_per_test_samples_and_batch_trace_uniqueness()
    {
        var options = new DbContextOptionsBuilder<HpmDbContext>()
            .UseSqlServer("Server=(localdb)\\mssqllocaldb;Database=PrimeHpmModelOnly;Trusted_Connection=True")
            .Options;
        using var db = new HpmDbContext(options);

        var sample = db.Model.FindEntityType(typeof(LabSampleCollection))!;
        Assert.Contains(sample.GetIndexes(), index => index.IsUnique
            && index.Properties.Select(x => x.Name).SequenceEqual([nameof(LabSampleCollection.MemoID), nameof(LabSampleCollection.ServiceID)]));
        Assert.NotNull(sample.FindProperty(nameof(LabSampleCollection.ReceivedAt)));
        Assert.NotNull(sample.FindProperty(nameof(LabSampleCollection.ProcessingStartedAt)));
        Assert.NotNull(sample.FindProperty(nameof(LabSampleCollection.CompletedAt)));
        Assert.NotNull(db.Model.FindEntityType(typeof(Service))!.FindProperty(nameof(Service.DiagnosticType)));

        var allocation = db.Model.FindEntityType(typeof(PharmacySaleBatchAllocation))!;
        Assert.Contains(allocation.GetIndexes(), index => index.IsUnique
            && index.Properties.Select(x => x.Name).SequenceEqual([nameof(PharmacySaleBatchAllocation.CashMemoItemID), nameof(PharmacySaleBatchAllocation.StockBalanceID)]));

        var requisition = db.Model.FindEntityType(typeof(PurchaseRequisition))!;
        Assert.Equal("Purchase_Requisition", requisition.GetTableName());
        Assert.Contains(requisition.GetIndexes(), index => index.IsUnique
            && index.Properties.Select(x => x.Name).SequenceEqual([nameof(PurchaseRequisition.RequisitionNo)]));
        Assert.Contains(requisition.GetIndexes(), index =>
            index.Properties.Select(x => x.Name).SequenceEqual([nameof(PurchaseRequisition.StoreID), nameof(PurchaseRequisition.TransDate)]));

        var requisitionItem = db.Model.FindEntityType(typeof(PurchaseRequisitionItem))!;
        Assert.Equal("Purchase_Requisition_Sub", requisitionItem.GetTableName());
        Assert.Contains(requisitionItem.GetIndexes(), index => index.IsUnique
            && index.Properties.Select(x => x.Name).SequenceEqual([nameof(PurchaseRequisitionItem.RequisitionID), nameof(PurchaseRequisitionItem.SLNO)]));

        var appUser = db.Model.FindEntityType(typeof(AppUser))!;
        Assert.NotNull(appUser.FindProperty(nameof(AppUser.MustChangePassword)));
        Assert.Contains(appUser.GetIndexes(), index => index.IsUnique
            && index.Properties.Select(x => x.Name).SequenceEqual([nameof(AppUser.DoctorProfileID)]));

        var encounter = db.Model.FindEntityType(typeof(PatientEncounter))!;
        Assert.Contains(encounter.GetIndexes(), index => index.IsUnique
            && index.Properties.Select(x => x.Name).SequenceEqual([nameof(PatientEncounter.AppointmentID)]));
        Assert.Contains(encounter.GetIndexes(), index => index.IsUnique
            && index.Properties.Select(x => x.Name).SequenceEqual([nameof(PatientEncounter.TicketID)]));

        var prescription = db.Model.FindEntityType(typeof(Prescription))!;
        Assert.Contains(prescription.GetIndexes(), index => index.IsUnique
            && index.Properties.Select(x => x.Name).SequenceEqual([nameof(Prescription.EncounterID)]));

        var diagnosticOrderItem = db.Model.FindEntityType(typeof(DiagnosticOrderItem))!;
        Assert.Contains(diagnosticOrderItem.GetIndexes(), index => index.IsUnique
            && index.Properties.Select(x => x.Name).SequenceEqual([nameof(DiagnosticOrderItem.OrderID), nameof(DiagnosticOrderItem.ServiceID)]));

        var diagnosticOrder = db.Model.FindEntityType(typeof(DiagnosticOrder))!;
        Assert.Contains(diagnosticOrder.GetIndexes(), index => index.IsUnique
            && index.Properties.Select(x => x.Name).SequenceEqual([nameof(DiagnosticOrder.BilledMemoID)]));

        var dischargeOrder = db.Model.FindEntityType(typeof(IpdMedicalDischargeOrder))!;
        Assert.Contains(dischargeOrder.GetIndexes(), index => index.IsUnique
            && index.Properties.Select(x => x.Name).SequenceEqual([nameof(IpdMedicalDischargeOrder.AdmissionID)]));

        var finalBill = db.Model.FindEntityType(typeof(IpdFinalBill))!;
        Assert.Contains(finalBill.GetIndexes(), index => index.IsUnique
            && index.Properties.Select(x => x.Name).SequenceEqual([nameof(IpdFinalBill.MedicalDischargeOrderID)]));

        var bed = db.Model.FindEntityType(typeof(BedCabin))!;
        Assert.NotNull(bed.FindProperty(nameof(BedCabin.Status)));
        var turnover = db.Model.FindEntityType(typeof(BedTurnover))!;
        Assert.Contains(turnover.GetIndexes(), index => index.IsUnique
            && index.Properties.Select(x => x.Name).SequenceEqual([nameof(BedTurnover.BedCabinID)]));

        var department = db.Model.FindEntityType(typeof(Department))!;
        Assert.NotNull(department.FindProperty(nameof(Department.IsActive)));
        Assert.Contains(department.GetIndexes(), index => index.IsUnique
            && index.Properties.Select(x => x.Name).SequenceEqual([nameof(Department.Name)]));

        var ticketType = db.Model.FindEntityType(typeof(TicketType))!;
        Assert.NotNull(ticketType.FindProperty(nameof(TicketType.IsActive)));
        Assert.Contains(ticketType.GetIndexes(), index => index.IsUnique
            && index.Properties.Select(x => x.Name).SequenceEqual([nameof(TicketType.Name)]));
    }

    [Fact]
    public void Blood_bank_model_enforces_traceability_and_single_component_reservation()
    {
        var options = new DbContextOptionsBuilder<HpmDbContext>()
            .UseSqlServer("Server=(localdb)\\mssqllocaldb;Database=PrimeHpmBloodBankModelOnly;Trusted_Connection=True")
            .Options;
        using var db = new HpmDbContext(options);

        var donor = db.Model.FindEntityType(typeof(BloodDonor))!;
        Assert.Equal("Blood_Donor", donor.GetTableName());
        Assert.Contains(donor.GetIndexes(), x => x.IsUnique && x.Properties.Select(p => p.Name).SequenceEqual([nameof(BloodDonor.DonorNo)]));

        var screening = db.Model.FindEntityType(typeof(BloodScreening))!;
        Assert.Contains(screening.GetIndexes(), x => x.IsUnique && x.Properties.Select(p => p.Name).SequenceEqual([nameof(BloodScreening.DonationID)]));

        var component = db.Model.FindEntityType(typeof(BloodComponent))!;
        Assert.Contains(component.GetIndexes(), x => x.IsUnique && x.Properties.Select(p => p.Name).SequenceEqual([nameof(BloodComponent.ComponentNo)]));

        var crossMatch = db.Model.FindEntityType(typeof(BloodCrossMatch))!;
        Assert.Contains(crossMatch.GetIndexes(), x => x.IsUnique
            && x.Properties.Select(p => p.Name).SequenceEqual([nameof(BloodCrossMatch.ComponentID)])
            && x.GetFilter() == "[Result] = N'Compatible'");

        var issue = db.Model.FindEntityType(typeof(BloodIssue))!;
        Assert.Contains(issue.GetIndexes(), x => x.IsUnique && x.Properties.Select(p => p.Name).SequenceEqual([nameof(BloodIssue.CrossMatchID)]));
    }

    [Fact]
    public void BarcodeQrService_Generates_Valid_Code128_And_QrCode_Svgs()
    {
        var service = new HPM.Web.Services.BarcodeQrService();

        // 1D Code-128 Barcode
        var barcodeSvg = service.GenerateBarcodeSvg("REG-000123", barHeight: 40);
        Assert.False(string.IsNullOrWhiteSpace(barcodeSvg));
        Assert.Contains("<svg", barcodeSvg);
        Assert.Contains("<rect", barcodeSvg);
        Assert.Contains("REG-000123", barcodeSvg);

        // 2D QR Code
        var qrSvg = service.GenerateQrSvg("HPM:PAT|123|REG-000123|John Doe", pixelsPerModule: 3);
        Assert.False(string.IsNullOrWhiteSpace(qrSvg));
        Assert.Contains("<svg", qrSvg);

        // Payloads
        // The patient card QR is plain readable text, so any phone camera shows who the card belongs to.
        var patPayload = service.GeneratePatientQrPayload(123, "REG-000123", "John Doe", "01700000000");
        Assert.StartsWith("Name   : John Doe", patPayload);
        Assert.Contains("PID    : REG-000123", patPayload);
        Assert.Contains("Phone  : 01700000000", patPayload);
        Assert.DoesNotContain("Blood", patPayload);

        var ipdPayload = service.GenerateWristbandQrPayload(45, "I2600001", "Jane Doe", "32y/F", "O+", "Bed-101", "Dr. Smith");
        Assert.StartsWith("HPM:WB|", ipdPayload);
        Assert.Contains("Bed-101", ipdPayload);

        var tubePayload = service.GenerateLabTubeQrPayload("SMP-9901", 1001, "John Doe", "CBC, RBS");
        Assert.StartsWith("HPM:TUBE|", tubePayload);

        var labPayload = service.GenerateLabQrPayload(1001, "P001", "John Doe", "SMP-1001", "https://hospital.com");
        Assert.Equal("https://hospital.com/portal/report/1001", labPayload);

        var dcPayload = service.GenerateDischargeQrPayload(45, "I2600001", "Jane Doe", 15000, true);
        Assert.StartsWith("HPM:DC|", dcPayload);
        Assert.Contains("CLEARED", dcPayload);
    }

    internal sealed class TestAuthenticationStateProvider : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() =>
            Task.FromResult(new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity())));
    }

    private static ClaimsPrincipal Principal(string role) =>
        new(new ClaimsIdentity([new Claim(ClaimTypes.Name, "test"), new Claim(ClaimTypes.Role, role)], "Test"));
}
