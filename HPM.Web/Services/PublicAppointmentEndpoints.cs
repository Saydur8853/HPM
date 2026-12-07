using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.DataProtection;

namespace HPM.Web.Services;

public static class PublicAppointmentEndpoints
{
    private const string Purpose = "HPM.PublicAppointmentReceipt.v1";

    public static string ProtectReceipt(IDataProtectionProvider provider, PublicBookingReceipt receipt) =>
        provider.CreateProtector(Purpose).ToTimeLimitedDataProtector().Protect(JsonSerializer.Serialize(receipt), TimeSpan.FromMinutes(30));

    public static PublicBookingReceipt? ReadReceipt(IDataProtectionProvider provider, string? token)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 4096) return null;
        try { return JsonSerializer.Deserialize<PublicBookingReceipt>(provider.CreateProtector(Purpose).ToTimeLimitedDataProtector().Unprotect(token)); }
        catch (Exception ex) when (ex is CryptographicException or JsonException or FormatException) { return null; }
    }

    public static void MapPublicAppointmentBooking(this WebApplication app)
    {
        app.MapGet("/book-appointment/token", (HttpContext http, IAntiforgery antiforgery) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return Results.Json(new { requestToken = antiforgery.GetAndStoreTokens(http).RequestToken });
        }).AllowAnonymous();

        app.MapPost("/book-appointment/submit", async (HttpContext http, IAntiforgery antiforgery, PublicAppointmentBooking booking, IDataProtectionProvider protection, ILogger<PublicAppointmentBooking> logger) =>
        {
            try { await antiforgery.ValidateRequestAsync(http); }
            catch (AntiforgeryValidationException) { return Results.LocalRedirect("/book-appointment?error=expired"); }
            if (!http.Request.HasFormContentType || http.Request.ContentLength > 16384) return Results.BadRequest();
            var form = await http.Request.ReadFormAsync(http.RequestAborted);
            if (!string.IsNullOrWhiteSpace(form["CompanyWebsite"])) return Results.BadRequest();
            if (!int.TryParse(form["DoctorId"], out var doctorId)) return Results.LocalRedirect("/book-appointment?error=doctor");
            if (!DateTime.TryParseExact(form["Date"], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) return Results.LocalRedirect("/book-appointment?error=date");
            int? age = null;
            if (!string.IsNullOrWhiteSpace(form["Age"]))
            {
                if (!int.TryParse(form["Age"], out var parsedAge)) return Results.LocalRedirect("/book-appointment?error=details");
                age = parsedAge;
            }
            try
            {
                var receipt = await booking.BookAsync(new(doctorId, date, form["Name"].ToString(), form["Phone"].ToString(), age, form["Sex"].ToString(), form["Address"].ToString()), http.RequestAborted);
                return Results.LocalRedirect("/book-appointment?receipt=" + Uri.EscapeDataString(ProtectReceipt(protection, receipt)));
            }
            catch (BookingValidationException ex) { return Results.LocalRedirect("/book-appointment?error=" + Uri.EscapeDataString(ex.Code) + "&doctor=" + doctorId.ToString(CultureInfo.InvariantCulture)); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Public appointment booking failed");
                return Results.LocalRedirect("/book-appointment?error=unavailable&doctor=" + doctorId.ToString(CultureInfo.InvariantCulture));
            }
        }).AllowAnonymous().RequireRateLimiting("public-booking");
    }
}
