namespace Asoftpro.LabGateway;

public sealed record LabDevice(string Id, string TabName, string Name, bool DriverAvailable);
public static class DeviceCatalog
{
    public static IReadOnlyList<LabDevice> All { get; } = Array.AsReadOnly(new[]
    {
        new LabDevice("ST200", "ST-200 Aqua", "ST-200 Aqua · Electrolyte", false),
        new LabDevice("FINECARE", "Finecare Plus", "Wondfo Finecare Plus · Immunofluorescence", false),
        new LabDevice("BW200", "BW-200", "Mindray BW-200 · Urine", false),
        new LabDevice("MAGLUMI800", "MAGLUMI 800", "MAGLUMI 800 · CLIA", true),
        new LabDevice("BS240", "BS-240", "Mindray BS-240 · Biochemistry", true),
        new LabDevice("BC760", "BC-760", "Mindray BC-760 · Hematology", true),
        new LabDevice(DicomReceiver.DeviceId, "Ultrasound", "Ultrasound / imaging · DICOM pictures", true)
    });
}
