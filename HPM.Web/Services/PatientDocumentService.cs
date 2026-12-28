using HPM.Web.Data;
using HPM.Web.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace HPM.Web.Services;

public sealed record PatientDocumentLine(string Description, decimal Quantity, decimal Rate);
public sealed record PatientDocumentBill(string Kind, string Reference, DateTime Date, decimal Gross, decimal Discount,
    decimal? Paid, decimal? Due, string? Note, List<PatientDocumentLine> Lines);
public sealed record PatientDocumentSample(string Code, long MemoId, DateTime Date, DateTime? CollectedAt,
    string Specimen, string Status, bool Legacy);
public sealed record PatientDocumentReport(long MemoId, DateTime Date, string Kind, string Tests, bool Available, string Status);
public sealed record PatientDocumentBundle(Registration Patient, List<PatientDocumentBill> Bills,
    List<PatientDocumentSample> Samples, List<PatientDocumentReport> Reports);
public sealed record PatientListFilter(string? Text, DateTime? From, DateTime? To, string? Sex);
public sealed record PatientDocumentCounts(int Info, int Bills, int Samples, int Reports, int Prescriptions = 0);

// Used only by the authorized staff document modal on Patient Registration.
public sealed class PatientDocumentService(IDbContextFactory<HpmDbContext> factory)
{
    public async Task<List<Registration>> SearchAsync(string text, CancellationToken ct = default)
    {
        var term = text.Trim();
        if (term.Length < 2 || term.Length > 100) return [];
        var phone = PublicAppointmentBooking.NormalizePhone(term);
        await using var db = await factory.CreateDbContextAsync(ct);
        return await db.Registrations.AsNoTracking()
            .Where(x => x.PatientID.Contains(term) || x.Name.Contains(term) || (x.Contact != null &&
                (x.Contact.Contains(term) || (phone.Length >= 4 && x.Contact.Replace(" ", "").Replace("-", "").Contains(phone)))))
            .OrderByDescending(x => x.PatientID == term).ThenByDescending(x => x.TransDate)
            .Take(21).SelectWithoutPhoto().ToListAsync(ct);
    }

    // Paged patient list for the document modal: newest registrations first, optionally filtered by ID, name or phone,
    // registration date range (inclusive days) and sex.
    public async Task<(List<Registration> Rows, int Total)> PageAsync(string? text, int page, int pageSize,
        DateTime? from = null, DateTime? to = null, string? sex = null, CancellationToken ct = default)
    {
        var term = CleanTerm(text);
        pageSize = Math.Clamp(pageSize, 1, 100);
        page = Math.Max(1, page);
        await using var db = await factory.CreateDbContextAsync(ct);
        var rows = Filter(db.Registrations.AsNoTracking(), new PatientListFilter(term, from, to, sex));
        var total = await rows.CountAsync(ct);
        var last = Math.Max(1, (int)Math.Ceiling(total / (double)pageSize));
        if (page > last) page = last;
        var list = await rows.OrderByDescending(x => x.PatientID == term).ThenByDescending(x => x.TransDate).ThenByDescending(x => x.ID)
            .Skip((page - 1) * pageSize).Take(pageSize).SelectWithoutPhoto().ToListAsync(ct);
        return (list, total);
    }

    private static string CleanTerm(string? text)
    {
        var term = (text ?? "").Trim();
        return term.Length > 100 ? term[..100] : term;
    }

    // The patient-list filter, shared by the paged list and the patient CSV export so both show the same patients.
    public static IQueryable<Registration> Filter(IQueryable<Registration> rows, PatientListFilter? filter)
    {
        if (filter is null) return rows;
        var term = CleanTerm(filter.Text);
        if (term.Length > 0)
        {
            var phone = PublicAppointmentBooking.NormalizePhone(term);
            var serialId = PatientIdGenerator.FromShortSerial(term);
            rows = rows.Where(x => x.PatientID.Contains(term) || x.PatientID == serialId || x.Name.Contains(term) || (x.Contact != null &&
                (x.Contact.Contains(term) || (phone.Length >= 4 && x.Contact.Replace(" ", "").Replace("-", "").Contains(phone)))));
        }
        if (filter.From is { } start) { var day = start.Date; rows = rows.Where(x => x.TransDate >= day); }
        if (filter.To is { } end) { var next = end.Date.AddDays(1); rows = rows.Where(x => x.TransDate < next); }
        if (!string.IsNullOrWhiteSpace(filter.Sex)) { var s = filter.Sex.Trim(); rows = rows.Where(x => x.Sex == s); }
        return rows;
    }

    // Deleted patients, latest deletion first: the Patient IDs missing from the running serial and why.
    public async Task<(List<Registration> Rows, int Total)> DeletedPageAsync(string? text, int page, int pageSize, CancellationToken ct = default)
    {
        var term = (text ?? "").Trim();
        if (term.Length > 100) term = term[..100];
        pageSize = Math.Clamp(pageSize, 1, 100);
        await using var db = await factory.CreateDbContextAsync(ct);
        var rows = db.Registrations.IgnoreQueryFilters().AsNoTracking().Where(x => x.IsDeleted);
        if (term.Length > 0)
        {
            var serialId = PatientIdGenerator.FromShortSerial(term);
            rows = rows.Where(x => x.PatientID.Contains(term) || x.PatientID == serialId || x.Name.Contains(term) ||
                (x.Contact != null && x.Contact.Contains(term)) || (x.DeleteReason != null && x.DeleteReason.Contains(term)) ||
                (x.DeletedBy != null && x.DeletedBy.Contains(term)));
        }
        var total = await rows.CountAsync(ct);
        var last = Math.Max(1, (int)Math.Ceiling(total / (double)pageSize));
        page = Math.Clamp(page, 1, last);
        var list = await rows.OrderByDescending(x => x.DeletedAt).ThenByDescending(x => x.ID)
            .Skip((page - 1) * pageSize).Take(pageSize).SelectWithoutPhoto().ToListAsync(ct);
        return (list, total);
    }

    public static bool ReportReleased(CashMemoDInvestigation bill, IEnumerable<LabTestResult> results)
    {
        var active = results.Where(x => x.Status == "Active").ToList();
        return BillAllowsReportRelease(bill) && active.Count > 0 &&
            active.All(x => x.IsVerified && !string.IsNullOrWhiteSpace(x.ResultValue));
    }

    private static bool BillAllowsReportRelease(CashMemoDInvestigation bill)
    {
        var paid = bill.Paid >= bill.Total - bill.Discount - .01m;
        var authorized = bill.Remarks?.Contains("[AUTH_RELEASE]", StringComparison.OrdinalIgnoreCase) == true ||
            bill.Remarks?.Contains("Authorized Release", StringComparison.OrdinalIgnoreCase) == true;
        return !LabTrainingGuard.IsTraining(bill) && (paid || authorized);
    }

    private static async Task<IQueryable<PharmacyCashMemo>> LinkedPharmacyAsync(HpmDbContext db, string name,
        string? contact, List<string> admissionNumbers, CancellationToken ct)
    {
        var phone = PublicAppointmentBooking.NormalizePhone(contact);
        var phones = new[] { phone, "88" + phone, "+88" + phone };
        var matchingContacts = phone.Length == 11
            ? await db.Registrations.Where(x => x.Name == name).Select(x => x.Contact).ToListAsync(ct) : [];
        var uniqueContact = phone.Length == 11 && matchingContacts.Count(x => PublicAppointmentBooking.NormalizePhone(x) == phone) == 1;
        return db.PharmacyCashMemos.AsNoTracking().Where(x =>
            (x.PatientType == "2" && x.RegNo != null && admissionNumbers.Contains(x.RegNo)) ||
            (uniqueContact && x.PatientType != "2" && x.Name == name && x.Contact != null && phones.Contains(x.Contact.Replace(" ", "").Replace("-", ""))));
    }

    public async Task<PatientDocumentCounts?> CountAsync(string patientId, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var patient = await db.Registrations.AsNoTracking().Where(x => x.PatientID == patientId)
            .Select(x => new { x.Name, x.Contact }).SingleOrDefaultAsync(ct);
        if (patient is null) return null;
        var admissions = await db.PatientAdmissions.AsNoTracking().Where(x => x.PatientID == patientId).Select(x => x.RegNo).ToListAsync(ct);
        var memos = db.EmergencyMemos.AsNoTracking().Where(x => x.PatientID == patientId ||
            (x.PatientID == null && x.RegNo != null && admissions.Contains(x.RegNo)));
        var billCount = await memos.CountAsync(ct);
        billCount += await db.OTCashMemos.CountAsync(x => x.PatientID == patientId ||
            (x.PatientID == null && x.RegNo != null && admissions.Contains(x.RegNo)), ct);
        billCount += await (await LinkedPharmacyAsync(db, patient.Name, patient.Contact, admissions, ct)).CountAsync(ct);
        billCount += await db.OPDTickets.CountAsync(x => x.RegNo == patientId, ct);
        billCount += await db.IpdFinalBills.CountAsync(x => admissions.Contains(x.RegNo), ct);
        billCount += await db.IpdMoneyReceipts.CountAsync(x => admissions.Contains(x.RegNo), ct);
        var memoIds = memos.Select(x => x.ID);
        var tubes = db.LabSpecimens.AsNoTracking().Where(x => x.PatientID == patientId && memoIds.Contains(x.MemoID));
        var sampleCount = await tubes.CountAsync(ct);
        sampleCount += await db.LabSampleCollections.CountAsync(x => memoIds.Contains(x.MemoID) && !tubes.Any(t => t.MemoID == x.MemoID), ct);

        // Only metadata and aggregated verification flags: no photos, invoice lines or report values.
        var reportBills = await memos.Where(x => x.ModuleID == 2 || x.ModuleID == 11)
            .Select(x => new CashMemoDInvestigation { ID = x.ID, PatientName = x.PatientName, Remarks = x.Remarks,
                Total = x.Total, Discount = x.Discount, Paid = x.Paid }).ToListAsync(ct);
        var candidates = reportBills.Where(BillAllowsReportRelease).Select(x => x.ID).ToList();
        var reportCount = 0;
        if (candidates.Count > 0)
        {
            var trainingMemos = await tubes.Where(x => candidates.Contains(x.MemoID) && x.SpecimenType.StartsWith("TEST ONLY"))
                .Select(x => x.MemoID).Distinct().ToListAsync(ct);
            var states = await db.LabTestResults.AsNoTracking().Where(x => candidates.Contains(x.MemoID) && x.Status == "Active")
                .GroupBy(x => x.MemoID).Select(g => new { MemoId = g.Key,
                    Invalid = g.Count(x => !x.IsVerified || x.ResultValue.Trim() == "") }).ToListAsync(ct);
            var released = states.Where(x => x.Invalid == 0 && !trainingMemos.Contains(x.MemoId)).Select(x => x.MemoId).ToList();
            if (released.Count > 0)
            {
                var pairs = await db.LabTestResults.AsNoTracking().Where(x => released.Contains(x.MemoID) && x.Status == "Active")
                    .Select(x => new { x.MemoID, x.ServiceID }).Distinct().ToListAsync(ct);
                var serviceIds = pairs.Select(x => x.ServiceID).Distinct().ToList();
                var services = await db.Services.AsNoTracking().Where(x => serviceIds.Contains(x.ID))
                    .Select(x => new Service { ID = x.ID, CategoryID = x.CategoryID, DiagnosticType = x.DiagnosticType }).ToDictionaryAsync(x => x.ID, ct);
                var categoryIds = services.Values.Where(x => x.CategoryID.HasValue).Select(x => x.CategoryID!.Value).Distinct().ToList();
                var categories = await db.ServiceCategories.AsNoTracking().Where(x => categoryIds.Contains(x.ID))
                    .Select(x => new ServiceCategory { ID = x.ID, Name = x.Name, SubID = x.SubID, DiagnosticType = x.DiagnosticType }).ToDictionaryAsync(x => x.ID, ct);
                string Kind(int id) => services.TryGetValue(id, out var service)
                    ? DiagnosticTestRouting.Resolve(service, service.CategoryID.HasValue ? categories.GetValueOrDefault(service.CategoryID.Value) : null) : "Other reports";
                reportCount = pairs.Select(x => (x.MemoID, Kind(x.ServiceID))).Distinct().Count();
            }
        }
        var prescriptionCount = await db.Prescriptions.CountAsync(x => x.PatientID == patientId, ct);
        return new(1, billCount, sampleCount, reportCount, prescriptionCount);
    }

    public async Task<PatientDocumentBundle?> LoadAsync(string patientId, CancellationToken ct = default, string section = "all")
    {
        if (section is not ("all" or "info" or "bills" or "samples" or "reports")) throw new ArgumentException("Unknown document section.", nameof(section));
        var loadBills = section is "all" or "bills";
        var loadSamples = section is "all" or "samples";
        var loadReports = section is "all" or "reports";
        await using var db = await factory.CreateDbContextAsync(ct);
        var patientQuery = db.Registrations.AsNoTracking().Where(x => x.PatientID == patientId);
        var patient = await (section is "info" or "all" ? patientQuery : patientQuery.SelectWithoutPhoto()).SingleOrDefaultAsync(ct);
        if (patient is null) return null;
        if (section == "info") return new(patient, [], [], []);
        // Never attach records using a name or a shared family telephone alone.
        var admissionNumbers = await db.PatientAdmissions.AsNoTracking().Where(x => x.PatientID == patientId)
            .Select(x => x.RegNo).ToListAsync(ct);
        var memoQuery = db.EmergencyMemos.AsNoTracking().AsQueryable();
        if (loadBills || loadReports) memoQuery = memoQuery.Include(x => x.Items);
        var memos = await memoQuery
            .Where(x => x.PatientID == patientId || (x.PatientID == null && x.RegNo != null && admissionNumbers.Contains(x.RegNo)))
            .OrderByDescending(x => x.TransDate).ToListAsync(ct);
        var ot = loadBills ? await db.OTCashMemos.AsNoTracking().Include(x => x.Items)
            .Where(x => x.PatientID == patientId || (x.PatientID == null && x.RegNo != null && admissionNumbers.Contains(x.RegNo)))
            .ToListAsync(ct) : [];
        // OPD pharmacy has no PatientID. Match BOTH name and contact, only when that registration is unique.
        var pharmacy = loadBills ? await (await LinkedPharmacyAsync(db, patient.Name, patient.Contact, admissionNumbers, ct))
            .Include(x => x.Items).ToListAsync(ct) : [];
        var tickets = loadBills ? await db.OPDTickets.AsNoTracking().Where(x => x.RegNo == patientId).ToListAsync(ct) : [];
        var finalBills = loadBills ? await db.IpdFinalBills.AsNoTracking().Where(x => admissionNumbers.Contains(x.RegNo)).ToListAsync(ct) : [];
        var receipts = loadBills ? await db.IpdMoneyReceipts.AsNoTracking().Where(x => admissionNumbers.Contains(x.RegNo)).ToListAsync(ct) : [];
        var ids = memos.Select(x => x.ID).ToList();
        var tubes = loadSamples || loadReports ? await db.LabSpecimens.AsNoTracking().Where(x => x.PatientID == patientId && ids.Contains(x.MemoID)).ToListAsync(ct) : [];
        var samples = loadSamples ? await db.LabSampleCollections.AsNoTracking().Where(x => ids.Contains(x.MemoID)).ToListAsync(ct) : [];
        var results = loadReports ? await db.LabTestResults.AsNoTracking().Where(x => ids.Contains(x.MemoID) && x.Status == "Active").ToListAsync(ct) : [];
        var serviceIds = memos.SelectMany(x => x.Items.Select(i => i.TestID))
            .Concat(ot.SelectMany(x => x.Items.Select(i => i.ServiceID)))
            .Concat(pharmacy.SelectMany(x => x.Items.Where(i => i.ServiceID.HasValue).Select(i => i.ServiceID!.Value)))
            .Concat(results.Select(x => x.ServiceID)).Concat(samples.Select(x => x.ServiceID)).Distinct().ToList();
        var services = await db.Services.AsNoTracking().Where(x => serviceIds.Contains(x.ID)).ToDictionaryAsync(x => x.ID, ct);
        var categoryIds = services.Values.Where(x => x.CategoryID.HasValue).Select(x => x.CategoryID!.Value).Distinct().ToList();
        var categories = await db.ServiceCategories.AsNoTracking().Where(x => categoryIds.Contains(x.ID)).ToDictionaryAsync(x => x.ID, ct);
        string Name(int id) => services.GetValueOrDefault(id)?.Name ?? $"Service #{id}";
        string Type(int id) => services.TryGetValue(id, out var service)
            ? DiagnosticTestRouting.Resolve(service, service.CategoryID.HasValue ? categories.GetValueOrDefault(service.CategoryID.Value) : null)
            : "Other reports";
        var bills = memos.Where(_ => loadBills).Select(x => new PatientDocumentBill(x.ModuleID is 2 or 11 ? "Diagnostic bills" : "Emergency bills",
            $"D{x.ID}", x.TransDate, x.Total, x.Discount, x.Paid, Math.Max(0, x.Total - x.Discount - x.Paid), x.PaymentMethod,
            x.Items.OrderBy(i => i.SLNo).Select(i => new PatientDocumentLine(Name(i.TestID), i.Quantity, i.Rate)).ToList())).ToList();
        bills.AddRange(ot.Select(x => new PatientDocumentBill("OT bills", $"OT-{x.ID}", x.TransDate, x.Total, x.Discount, null, null, null,
            x.Items.OrderBy(i => i.SLNO).Select(i => new PatientDocumentLine(Name(i.ServiceID), i.Quantity, i.Rate)).ToList())));
        bills.AddRange(pharmacy.Select(x => new PatientDocumentBill("Pharmacy bills", $"PH-{x.ID}", x.TransDate,
            x.Total ?? 0, x.Discount ?? 0, null, null, x.IsCredit == true ? "IPD bed bill" : x.PaymentMethod,
            x.Items.OrderBy(i => i.SLNO).Select(i => new PatientDocumentLine(i.ServiceID.HasValue ? Name(i.ServiceID.Value) : "Medicine",
                i.Quantity ?? 0, i.Rate ?? 0)).ToList())));
        bills.AddRange(tickets.Select(x => new PatientDocumentBill("OPD tickets", $"OPD-{x.ID}", x.TransDate, x.Total, 0, null, null, null,
            [new("OPD consultation", 1, x.Total)])));
        bills.AddRange(finalBills.Select(x => new PatientDocumentBill("IPD bills", $"IPD-{x.BillNo}", x.GeneratedAt, x.GrossAmount,
            x.DiscountAmount, x.ReceiptAmount + x.AppliedAdvanceAmount, x.BalanceDue, x.SettlementStatus,
            [new("Admission fee", 1, x.AdmissionFee), new("Bed charges", 1, x.BedCharges), new("Service charges", 1, x.ServiceCharges),
             new("Hospital charges", 1, x.HospitalCharges), new("Ambulance charges", 1, x.AmbulanceCharges)])));
        bills.AddRange(receipts.Select(x => new PatientDocumentBill("Money receipts", $"MR-{x.ID}", x.TransDate, x.Amount, 0, x.Amount, null, x.Against,
            [new(x.Against, 1, x.Amount)])));
        var sampleDocs = tubes.Where(_ => loadSamples).Select(x => new PatientDocumentSample(x.Barcode, x.MemoID, x.CollectedAt ?? x.CreatedAt,
            x.CollectedAt, x.SpecimenType, x.Status, false)).ToList();
        // Legacy SMP identifiers are order references, never tube barcodes.
        sampleDocs.AddRange(samples.Where(x => !tubes.Any(t => t.MemoID == x.MemoID)).Select(x =>
            new PatientDocumentSample($"SMP-{x.MemoID}-{x.ServiceID}", x.MemoID,
                x.CollectedAt ?? memos.First(m => m.ID == x.MemoID).TransDate, x.CollectedAt,
                $"{x.SpecimenType} · {Name(x.ServiceID)}", x.Status, true)));
        var reports = new List<PatientDocumentReport>();
        foreach (var memo in memos.Where(x => x.ModuleID is 2 or 11))
        {
            var ownResults = results.Where(x => x.MemoID == memo.ID).ToList();
            if (ownResults.Count == 0) continue;
            var training = tubes.Any(x => x.MemoID == memo.ID && x.SpecimenType.StartsWith("TEST ONLY", StringComparison.Ordinal));
            var available = !training && ReportReleased(memo, ownResults);
            foreach (var group in ownResults.GroupBy(x => Type(x.ServiceID)))
                reports.Add(new(memo.ID, ownResults.Max(x => x.ReportedAt) ?? memo.TransDate, group.Key,
                    string.Join(", ", group.Select(x => Name(x.ServiceID)).Distinct()), available,
                    training || LabTrainingGuard.IsTraining(memo) ? "Test record — not for clinical use" : available ? "Available" :
                        ownResults.All(x => x.IsVerified && !string.IsNullOrWhiteSpace(x.ResultValue)) ? "Payment due" : "Awaiting verification"));
        }
        return new(patient, bills.OrderByDescending(x => x.Date).ToList(), sampleDocs.OrderByDescending(x => x.Date).ToList(),
            reports.OrderByDescending(x => x.Date).ToList());
    }
}
