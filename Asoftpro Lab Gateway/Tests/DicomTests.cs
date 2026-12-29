using Asoftpro.LabGateway;
using FellowOakDicom;
using FellowOakDicom.Imaging;
using FellowOakDicom.IO.Buffer;
using Xunit;

namespace Asoftpro.LabGateway.Tests;

// Ultrasound pictures received over DICOM become JPEGs a browser can show.
public sealed class DicomTests
{
    private static DicomFile Picture(int width, int height, int frames = 1, bool color = false)
    {
        var ds = new DicomDataset(DicomTransferSyntax.ExplicitVRLittleEndian)
        {
            { DicomTag.SOPClassUID, DicomUID.UltrasoundImageStorage },
            { DicomTag.SOPInstanceUID, DicomUIDGenerator.GenerateDerivedFromUUID() },
            { DicomTag.PatientID, "B00000123" },
            { DicomTag.PatientName, "RAHIMA^BEGUM" },
            { DicomTag.Modality, "US" },
            { DicomTag.Rows, (ushort)height },
            { DicomTag.Columns, (ushort)width },
            { DicomTag.BitsAllocated, (ushort)8 },
            { DicomTag.BitsStored, (ushort)8 },
            { DicomTag.HighBit, (ushort)7 },
            { DicomTag.PixelRepresentation, (ushort)0 },
            { DicomTag.SamplesPerPixel, (ushort)(color ? 3 : 1) },
            { DicomTag.PhotometricInterpretation, color ? PhotometricInterpretation.Rgb.Value : PhotometricInterpretation.Monochrome2.Value },
        };
        if (color) ds.Add(DicomTag.PlanarConfiguration, (ushort)0);
        if (frames > 1) ds.Add(DicomTag.NumberOfFrames, frames.ToString());
        var pixels = DicomPixelData.Create(ds, true);
        for (var f = 0; f < frames; f++)
        {
            var bytes = new byte[width * height * (color ? 3 : 1)];
            for (var i = 0; i < bytes.Length; i++) bytes[i] = (byte)((i * 7 + f * 40) % 256);
            pixels.AddFrame(new MemoryByteBuffer(bytes));
        }
        return new DicomFile(ds);
    }

    [Fact]
    public void A_grey_ultrasound_picture_becomes_a_jpeg()
    {
        var result = DicomJpeg.Convert(Picture(64, 48));
        Assert.Equal((64, 48, 1), (result.Width, result.Height, result.Frames));
        Assert.True(result.Jpeg.Length > 100);
        Assert.Equal(new byte[] { 0xFF, 0xD8, 0xFF }, result.Jpeg[..3]);
    }

    [Fact]
    public void A_colour_clip_gives_its_middle_frame()
    {
        var result = DicomJpeg.Convert(Picture(32, 32, frames: 5, color: true));
        Assert.Equal(5, result.Frames);
        Assert.Equal(new byte[] { 0xFF, 0xD8 }, result.Jpeg[..2]);
    }

    [Fact]
    public void A_file_without_a_picture_is_refused()
    {
        var ds = new DicomDataset { { DicomTag.SOPClassUID, DicomUID.BasicTextSRStorage }, { DicomTag.SOPInstanceUID, "1.2.3" }, { DicomTag.Modality, "SR" } };
        Assert.Throws<InvalidDataException>(() => DicomJpeg.Convert(new DicomFile(ds)));
    }

    [Fact]
    public void Ae_title_and_file_names_are_safe()
    {
        Assert.Equal("ASOFTPRO", DicomReceiver.AeTitleOf(new DeviceConnection()));
        Assert.Equal("USG_GW", DicomReceiver.AeTitleOf(new DeviceConnection { AeTitle = " usg_gw " }));
        Assert.Equal("1.2.840..__x", DicomReceiver.SafeFileName("1.2.840../\\x"));
        var bad = new DeviceConnection { BindAddress = "192.168.10.5", DeviceAddress = "192.168.10.9", Port = 11112, AeTitle = "BAD TITLE!" };
        Assert.Throws<ArgumentException>(() => bad.Validate(5432));
        bad.AeTitle = "HPM-USG_1";
        bad.Validate(5432);
    }
[Fact]
    public async Task The_machine_test_button_works_only_with_the_right_ae_title()
    {
        var port = 41000 + Random.Shared.Next(2000);
        var settings = new DeviceConnection { BindAddress = "127.0.0.1", DeviceAddress = "127.0.0.1", Port = port, AeTitle = "ASOFTPRO" };
        using var server = FellowOakDicom.Network.DicomServerFactory.Create<DicomReceiver.StoreScp>("127.0.0.1", port,
            userState: new DicomReceiver.Context(new GatewayConfig(), settings, (_, _) => { }));
        Assert.Null(server.Exception);

        async Task<FellowOakDicom.Network.DicomStatus?> EchoAsync(string calledAe)
        {
            FellowOakDicom.Network.DicomStatus? status = null;
            var client = FellowOakDicom.Network.Client.DicomClientFactory.Create("127.0.0.1", port, false, "USGMACHINE", calledAe);
            var echo = new FellowOakDicom.Network.DicomCEchoRequest { OnResponseReceived = (_, r) => status = r.Status };
            await client.AddRequestAsync(echo);
            try { await client.SendAsync(); }
            catch (FellowOakDicom.Network.DicomAssociationRejectedException) { return null; }
            return status;
        }

        Assert.Equal(FellowOakDicom.Network.DicomStatus.Success, await EchoAsync("ASOFTPRO"));
        Assert.Null(await EchoAsync("WRONGAE"));
    }
}
