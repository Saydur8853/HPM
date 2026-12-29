using Hpm.LabIntegration;
using HPM.Web.Data;
using HPM.Web.Data.Entities;
using HPM.Web.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace HPM.Web.Tests;

// Pictures of imaging tests: uploads, and DICOM pictures from the lab PC gateway matched to a bill.
public sealed class DiagnosticImageTests
{
    private static readonly byte[] TinyJpeg =
    [
        0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0x01, 0x01, 0x00, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00,
        0xFF, 0xC0, 0x00, 0x0B, 0x08, 0x02, 0x58, 0x03, 0x20, 0x01, 0x01, 0x11, 0x00, 0xFF, 0xD9,
    ]; // SOF0 says 800 x 600

    [Theory]
    [InlineData("B00000123", 123)]
    [InlineData("b123", 123)]
    [InlineData("R00000042", 42)]
    [InlineData(" 77 ", 77)]
    public void Bill_numbers_are_read_as_printed_or_bare(string text, long expected)
    {
        Assert.True(BillNumber.TryParse(text, out var id));
        Assert.Equal(expected, id);
    }

    [Theory]
    [InlineData("")]
    [InlineData("B0")]
    [InlineData("P26120001A")]
    [InlineData("SMP-1-2")]
    public void Other_text_is_not_a_bill_number(string text) => Assert.False(BillNumber.TryParse(text, out _));

    [Fact]
    public void The_test_is_the_only_imaging_test_or_the_only_one_of_the_picture_kind()
    {
        Assert.Equal(5, DiagnosticImageService.PickTest([(5, "Chest X-Ray PA")], "US", ""));
        var tests = new List<(int, string)> { (1, "X-Ray Chest PA View"), (2, "USG of Whole Abdomen"), (3, "USG of KUB") };
        Assert.Equal(1, DiagnosticImageService.PickTest(tests, "DX", ""));
        Assert.Null(DiagnosticImageService.PickTest(tests, "US", ""));                 // two ultrasounds: staff choose
        Assert.Equal(3, DiagnosticImageService.PickTest(tests, "US", "KUB"));          // the machine's study name decides
        Assert.Equal(2, DiagnosticImageService.PickTest(tests, "US", "Whole Abdomen"));
        Assert.Null(DiagnosticImageService.PickTest(tests, "", ""));
        Assert.Equal("US", DiagnosticImageService.KindOfName("Pelvis / TVS"));
        Assert.Equal("ECHO", DiagnosticImageService.KindOfName("Echocardiogram (Color Doppler)"));
        Assert.Equal("CT", DiagnosticImageService.KindOfName("CT Scan of Brain"));
        Assert.Null(DiagnosticImageService.KindOfName("Doctor Visit"));
    }

    [Fact]
    public void Dicom_dates_and_picture_sizes_are_read()
    {
        Assert.Equal(new DateTime(2026, 12, 29, 10, 5, 7), DiagnosticImageService.ParseDicomDateTime("20261229", "100507.123"));
        Assert.Equal(new DateTime(2026, 12, 29), DiagnosticImageService.ParseDicomDateTime("20261229", ""));
        Assert.Null(DiagnosticImageService.ParseDicomDateTime("2026-12-29", "1005"));
        Assert.Equal(ImageFormat.Jpeg, ImageFormat.Detect(TinyJpeg));
        Assert.Equal((800, 600), ImageFormat.Size(TinyJpeg));
        Assert.Null(ImageFormat.Detect("GIF89a"u8.ToArray()));
        var png = new byte[24]; new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }.CopyTo(png, 0);
        png[19] = 0x40; png[23] = 0x20; // 64 x 32
        Assert.Equal((64, 32), ImageFormat.Size(png));
    }

    [Fact]
    public async Task A_machine_picture_finds_its_bill_by_bill_number_or_pid_and_is_stored_once()
    {
        var factory = new Factory();
        await using (var db = factory.CreateDbContext())
        {
            db.Services.AddRange(
                new Service { ID = 10, Name = "USG of Whole Abdomen", DiagnosticType = DiagnosticTestRouting.Imaging },
                new Service { ID = 11, Name = "CBC", DiagnosticType = DiagnosticTestRouting.Pathology },
                new Service { ID = 12, Name = "X-Ray Chest PA", DiagnosticType = DiagnosticTestRouting.Imaging });
            db.EmergencyMemos.Add(new CashMemoDInvestigation { ID = 123, PatientName = "Rahima", PatientID = "P0001", TransDate = DateTime.Now,
                Items = [new() { TestID = 10, SLNo = 1 }, new() { TestID = 11, SLNo = 2 }] });
            db.EmergencyMemos.Add(new CashMemoDInvestigation { ID = 124, PatientName = "Karim", PatientID = "P0002", TransDate = DateTime.Now,
                Items = [new() { TestID = 10, SLNo = 1 }, new() { TestID = 12, SLNo = 2 }] });
            await db.SaveChangesAsync();
        }
        var images = new DiagnosticImageService(factory);
        var gateway = Guid.NewGuid();
        GatewayImageRequest Picture(string patientId, string modality = "US") => new()
        {
            EventId = Guid.NewGuid(), DeviceId = "USG1", PatientId = patientId, PatientName = "RAHIMA^BEGUM", Modality = modality,
            SopInstanceUid = "1.2.3." + Guid.NewGuid().ToString("N")[..8], StudyDate = "20261229", StudyTime = "101500",
            JpegBase64 = Convert.ToBase64String(TinyJpeg),
        };

        var first = Picture("B00000123");
        Assert.True(first.IsValid());
        Assert.Equal("Stored", (await images.ReceiveFromGatewayAsync(gateway, first)).Status);
        Assert.Equal("Stored", (await images.ReceiveFromGatewayAsync(gateway, first)).Status); // resent after a lost receipt
        var onTest = await images.ListAsync(123, 10);
        var stored = Assert.Single(onTest);
        Assert.Equal(DiagnosticImageSources.Dicom, stored.Source);
        Assert.Equal((800, 600), (stored.Width, stored.Height));
        Assert.Equal("RAHIMA BEGUM", stored.DevicePatientName);
        Assert.Equal(new DateTime(2026, 12, 29, 10, 15, 0), stored.AcquiredAt);

        await images.ReceiveFromGatewayAsync(gateway, Picture("P0002", "DX"));   // PID: Karim's bill, the X-ray
        Assert.Single(await images.ListAsync(124, 12));

        await images.ReceiveFromGatewayAsync(gateway, Picture("nobody"));        // no match: waits to be attached
        var waiting = Assert.Single(await images.UnassignedAsync());
        Assert.Null(waiting.MemoID);
        await images.AssignAsync(waiting.ID, 124, 10, "tech");
        Assert.Empty(await images.UnassignedAsync());
        Assert.Single(await images.ListAsync(124, 10));
        await Assert.ThrowsAsync<ArgumentException>(() => images.AssignAsync(stored.ID, 123, 12, "tech")); // X-ray is not on that bill

        var bytes = await images.GetBytesAsync(stored.ID);
        Assert.Equal(TinyJpeg, bytes!.Value.Bytes);
    }

    [Fact]
    public async Task Uploads_accept_pictures_only_and_can_be_hidden_moved_and_deleted()
    {
        var factory = new Factory();
        await using (var db = factory.CreateDbContext())
        {
            db.EmergencyMemos.Add(new CashMemoDInvestigation { ID = 7, PatientName = "A", TransDate = DateTime.Now, Items = [new() { TestID = 10, SLNo = 1 }] });
            await db.SaveChangesAsync();
        }
        var images = new DiagnosticImageService(factory);
        await Assert.ThrowsAsync<ArgumentException>(() => images.UploadAsync(7, 10, "report.pdf", "%PDF-1.4"u8.ToArray(), "tech"));
        var a = await images.UploadAsync(7, 10, "../../liver<1>.jpeg", TinyJpeg, "tech");
        var b = await images.UploadAsync(7, 10, "kidney.jpg", TinyJpeg, "tech");
        Assert.Equal("liver_1.jpg", a.FileName);

        await images.MoveAsync(b.ID, -1);
        Assert.Equal([b.ID, a.ID], (await images.ListAsync(7, 10)).Select(x => x.ID));
        await images.SetShowOnReportAsync(a.ID, false, "tech");
        await images.SetCaptionAsync(b.ID, "  Right kidney  ", "tech");
        var list = await images.ListAsync(7, 10);
        Assert.False(list.Single(x => x.ID == a.ID).ShowOnReport);
        Assert.Equal("Right kidney", list.Single(x => x.ID == b.ID).Caption);
        await images.DeleteAsync(a.ID, "tech");
        Assert.Single(await images.ListAsync(7, 10));
        Assert.Null(await images.GetBytesAsync(a.ID));
        Assert.Equal(1, (await images.CountsAsync(7))[10]);
    }

    private sealed class Factory : IDbContextFactory<HpmDbContext>
    {
        private readonly DbContextOptions<HpmDbContext> options = new DbContextOptionsBuilder<HpmDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options;
        public HpmDbContext CreateDbContext() => new(options);
    }
}
