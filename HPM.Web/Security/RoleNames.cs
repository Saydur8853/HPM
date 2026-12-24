namespace HPM.Web.Security;

public static class RoleNames
{
    public const string AppOwner = "App Owner";
    public const string HospitalOwner = "Hospital Owner";
    public const string Administrator = "Administrator";
    public const string Reception = "Reception";
    public const string Cashier = "Cashier";
    public const string EmergencyOperator = "Emergency Operator";
    public const string OTOperator = "OT Operator";
    public const string IPDOperator = "IPD Operator";
    public const string Nurse = "Nurse";
    public const string Doctor = "Doctor";
    public const string LabTechnician = "Lab Technician";
    /// <summary>Same access as Lab Technician everywhere (separate title for biochemists).</summary>
    public const string Biochemist = "Biochemist";
    public const string PharmacyOperator = "Pharmacy Operator";
    public const string BloodBankOperator = "Blood Bank Operator";
    public const string Patient = "Patient";
    public const string Authorizer = "Authorizer";
    public const string StoreKeeper = "Store Keeper";
    public const string Accountant = "Accountant";
    public const string CanteenOperator = "Canteen Operator";
    public const string HROfficer = "HR Officer";
    /// <summary>Takes samples: only the Sample Collection page (tubes, labels, collected).</summary>
    public const string SampleCollector = "Sample Collector";
    /// <summary>Advertiser / campaigner: only the Discount Cards page (makes and hands out cards).</summary>
    public const string Campaigner = "Advertiser/Campaigner";

    public static readonly string[] All =
    [
        AppOwner,
        HospitalOwner,
        Administrator,
        Reception,
        Cashier,
        EmergencyOperator,
        OTOperator,
        IPDOperator,
        Nurse,
        Doctor,
        LabTechnician,
        Biochemist,
        PharmacyOperator,
        BloodBankOperator,
        Patient,
        Authorizer,
        StoreKeeper,
        Accountant,
        CanteenOperator,
        HROfficer,
        SampleCollector,
        Campaigner
    ];
}
