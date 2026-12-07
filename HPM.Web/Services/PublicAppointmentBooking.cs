using System.Globalization;
using System.Text.RegularExpressions;
using HPM.Web.Data;
using HPM.Web.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace HPM.Web.Services;

public sealed record PublicBookingInput(int DoctorId, DateTime Date, string Name, string Phone, int? Age, string? Sex, string? Address = null);
public sealed record PublicBookingReceipt(int Reference, int Serial, string Doctor, DateTime Date);

public sealed class PublicAppointmentBooking(IDbContextFactory<HpmDbContext> dbFactory)
{
    public static DateTime Today => DateTime.UtcNow.AddHours(6).Date;

    public static IQueryable<DoctorsProfile> AvailableDoctors(IQueryable<DoctorsProfile> doctors) =>
        doctors.Where(x => x.IsActive &&
            (x.Attachment == "Permanent" || x.Attachment == "Residential" || x.Attachment == "Contractual" ||
             x.Attachment == "Visiting" || x.Attachment == "Consultant" ||
             (x.ConsultationTime != null && x.ConsultationTime.Trim() != "") || x.ConsultationFee > 0));

    public static string NormalizePhone(string? phone)
    {
        var value = Regex.Replace(phone ?? "", @"[\s-]", "");
        if (value.StartsWith("+88", StringComparison.Ordinal)) value = value[3..];
        else if (value.StartsWith("880", StringComparison.Ordinal)) value = value[2..];
        return value;
    }

    public static string? Validate(PublicBookingInput input, DateTime today)
    {
        if (input.DoctorId <= 0) return "doctor";
        if (input.Date.Date < today.Date || input.Date.Date > today.Date.AddDays(90)) return "date";
        if (string.IsNullOrWhiteSpace(input.Name) || input.Name.Trim().Length is < 2 or > 100 || input.Name.Any(char.IsControl)) return "name";
        if (!Regex.IsMatch(NormalizePhone(input.Phone), @"\A01[3-9][0-9]{8}\z")) return "phone";
        if (input.Age is < 0 or > 130 || input.Sex is not (null or "" or "Male" or "Female" or "Other")) return "details";
        if (input.Address?.Length > 500 || input.Address?.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t')) == true) return "address";
        return null;
    }

    public async Task<PublicBookingReceipt> BookAsync(PublicBookingInput input, CancellationToken ct = default)
    {
        if (Validate(input, Today) is { } error) throw new BookingValidationException(error);
        var phone = NormalizePhone(input.Phone);
        PublicBookingReceipt? receipt = null;
        await using var strategyDb = await dbFactory.CreateDbContextAsync(ct);
        await strategyDb.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            var doctor = await AvailableDoctors(db.Doctors.AsNoTracking()).SingleOrDefaultAsync(x => x.ID == input.DoctorId, ct);
            if (doctor is null) throw new BookingValidationException("doctor");
            // Match the existing reception booking calendar, including consultation-text off days.
            if (Components.Pages.Appointments.IsDoctorOffDay(doctor, input.Date)) throw new BookingValidationException("off-day");
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            await SqlServerConcurrency.AcquireTransactionLockAsync(db, $"HPM:Appointment:{input.DoctorId}:{input.Date:yyyyMMdd}", ct);
            var start = input.Date.Date;
            var end = start.AddDays(1);
            var appointments = db.DoctorAppointments.Where(x => x.DoctorID == input.DoctorId && x.ApptDate >= start && x.ApptDate < end);
            if (await appointments.AnyAsync(x => (x.ContactNo == phone || x.ContactNo == "+88" + phone || x.ContactNo == "88" + phone) && x.Status != "Cancelled", ct))
                throw new BookingValidationException("duplicate");
            var entity = new DoctorAppointment
            {
                DoctorID = doctor.ID, ApptDate = start,
                ApptSLNO = (await appointments.MaxAsync(x => (int?)x.ApptSLNO, ct) ?? 0) + 1,
                Name = input.Name.Trim(), ContactNo = phone,
                Address = string.IsNullOrWhiteSpace(input.Address) ? null : input.Address.Trim(),
                Age = input.Age.HasValue ? input.Age.Value.ToString(CultureInfo.InvariantCulture) + "Y" : null,
                Sex = string.IsNullOrEmpty(input.Sex) ? null : input.Sex,
                Status = "Booked", EnteredBy = 0, TransDate = DateTime.UtcNow.AddHours(6)
            };
            db.DoctorAppointments.Add(entity);
            await db.SaveChangesAsync(ct);
            entity.PatientID = ClinicalEncounterWorkflow.FormatTempPatientId(entity.ID);
            db.AuditLogs.Add(new AuditLog { UserName = "public-booking", Action = "Create", EntityName = "PublicAppointment", EntityID = entity.ID.ToString(CultureInfo.InvariantCulture) });
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            receipt = new(entity.ID, entity.ApptSLNO, DoctorNameFormatter.FormatFullName(doctor.Title, doctor.Name), start);
        });
        return receipt!;
    }
}

public sealed class BookingValidationException(string code) : Exception(code)
{
    public string Code { get; } = code;
}
