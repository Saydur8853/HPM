using HPM.Web.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace HPM.Web.Tests;

public sealed class PublicAppointmentBookingTests
{
    [Fact]
    public void Public_directory_excludes_inactive_and_referral_only_doctors()
    {
        var doctors = new[]
        {
            new HPM.Web.Data.Entities.DoctorsProfile { ID = 1, Attachment = "Permanent" },
            new HPM.Web.Data.Entities.DoctorsProfile { ID = 2, Attachment = "Temporary" },
            new HPM.Web.Data.Entities.DoctorsProfile { ID = 3, Attachment = "Temporary", ConsultationTime = "5 PM - 8 PM" },
            new HPM.Web.Data.Entities.DoctorsProfile { ID = 4, Attachment = "Permanent", ConsultationFee = 600, IsActive = false }
        };
        Assert.Equal(new[] { 1, 3 }, PublicAppointmentBooking.AvailableDoctors(doctors.AsQueryable()).Select(x => x.ID).ToArray());
    }

    [Fact]
    public void Booking_link_has_a_Bangla_label() =>
        Assert.Equal("অ্যাপয়েন্টমেন্ট নিন", HPM.Web.Localization.TranslationDictionary.GetTranslation("Book Appointment", "bn"));

    private static readonly DateTime Today = new(2026, 12, 7);
    private static PublicBookingInput Valid => new(1, Today, "Test Patient", "01712345678", 32, "Female");

    [Fact]
    public void Address_accepts_multiline_text_and_rejects_oversized_or_control_character_input()
    {
        Assert.Null(PublicAppointmentBooking.Validate(Valid with { Address = "House 5, Road 2\r\nDhaka" }, Today));
        Assert.Null(PublicAppointmentBooking.Validate(Valid with { Address = new string('a', 500) }, Today));
        Assert.Equal("address", PublicAppointmentBooking.Validate(Valid with { Address = new string('a', 501) }, Today));
        Assert.Equal("address", PublicAppointmentBooking.Validate(Valid with { Address = "Dhaka\0" }, Today));
    }

    [Fact]
    public void Appointment_address_mapping_preserves_legacy_rows_without_an_address()
    {
        var options = new Microsoft.EntityFrameworkCore.DbContextOptionsBuilder<HPM.Web.Data.HpmDbContext>();
        options.UseSqlServer("Server=(localdb)\\mssqllocaldb;Database=HpmModelOnly;Trusted_Connection=True");
        using var db = new HPM.Web.Data.HpmDbContext(options.Options);
        var property = db.Model.FindEntityType(typeof(HPM.Web.Data.Entities.DoctorAppointment))!.FindProperty("Address")!;
        Assert.True(property.IsNullable);
        Assert.Equal(500, property.GetMaxLength());
    }

    [Theory]
    [InlineData("01712345678")]
    [InlineData("+8801712345678")]
    [InlineData("8801712345678")]
    [InlineData("01712-345678")]
    public void Accepts_local_and_international_Bangladesh_mobile_formats(string phone) =>
        Assert.Null(PublicAppointmentBooking.Validate(Valid with { Phone = phone }, Today));

    [Theory]
    [InlineData("0171234567")]
    [InlineData("01112345678")]
    [InlineData("017123456789")]
    [InlineData("017১২৩৪৫৬৭৮")]
    [InlineData("01712345678<script>")]
    public void Rejects_invalid_mobile_numbers(string phone) =>
        Assert.Equal("phone", PublicAppointmentBooking.Validate(Valid with { Phone = phone }, Today));

    [Fact]
    public void Enforces_booking_window_and_untrusted_patient_fields()
    {
        Assert.Equal("date", PublicAppointmentBooking.Validate(Valid with { Date = Today.AddDays(-1) }, Today));
        Assert.Equal("date", PublicAppointmentBooking.Validate(Valid with { Date = Today.AddDays(91) }, Today));
        Assert.Null(PublicAppointmentBooking.Validate(Valid with { Date = Today.AddDays(90) }, Today));
        Assert.Equal("name", PublicAppointmentBooking.Validate(Valid with { Name = new string('a', 101) }, Today));
        Assert.Equal("name", PublicAppointmentBooking.Validate(Valid with { Name = "\nPatient" }, Today));
        Assert.Equal("details", PublicAppointmentBooking.Validate(Valid with { Age = -1 }, Today));
        Assert.Equal("details", PublicAppointmentBooking.Validate(Valid with { Sex = "unexpected" }, Today));
    }

    [Fact]
    public void Confirmation_receipt_is_authenticated_and_rejects_tampering()
    {
        var provider = new EphemeralDataProtectionProvider();
        var receipt = new PublicBookingReceipt(42, 7, "Dr. Example", Today);
        var token = PublicAppointmentEndpoints.ProtectReceipt(provider, receipt);
        Assert.Equal(receipt, PublicAppointmentEndpoints.ReadReceipt(provider, token));
        Assert.Null(PublicAppointmentEndpoints.ReadReceipt(provider, token[..20] + "modified" + token[28..]));
        Assert.Null(PublicAppointmentEndpoints.ReadReceipt(provider, "invalid"));
        Assert.Null(PublicAppointmentEndpoints.ReadReceipt(new EphemeralDataProtectionProvider(), token));
    }
}
