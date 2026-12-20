using System.Collections.Frozen;
using System.Reflection;
using System.Security.Claims;
using HPM.Web.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Infrastructure;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Endpoints;
using Microsoft.EntityFrameworkCore;

namespace HPM.Web.Security;

/// <summary>A page whose access an administrator may change per role.</summary>
public sealed record PermissionPage(Type PageType, string Key, string Label, string Route, string Group, int GroupOrder, IReadOnlyList<string> DefaultRoles);

/// <summary>
/// Which pages appear on the Role Permissions screen. Built once from the page components:
/// a page is listed when its [Authorize(Roles = …)] rule names at least one staff role.
/// That rule is the page's default; administrators change it with overrides.
/// </summary>
public static class PagePermissionCatalog
{
    /// <summary>Roles whose page access can be changed. Administrator always keeps full access.</summary>
    public static readonly IReadOnlyList<string> EditableRoles =
    [
        RoleNames.Reception, RoleNames.Cashier, RoleNames.Authorizer, RoleNames.Doctor, RoleNames.Nurse,
        RoleNames.LabTechnician, RoleNames.Biochemist, RoleNames.IPDOperator, RoleNames.EmergencyOperator, RoleNames.OTOperator,
        RoleNames.BloodBankOperator, RoleNames.PharmacyOperator, RoleNames.StoreKeeper, RoleNames.CanteenOperator,
        RoleNames.Accountant, RoleNames.HROfficer, RoleNames.SampleCollector
    ];

    private static readonly FrozenSet<string> EditableRoleSet = EditableRoles.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>Security and owner screens are never handed to other roles from here.</summary>
    private static readonly FrozenSet<string> ProtectedPages = new[]
    {
        "UserAdmin", "RolePermissionsAdmin", "HospitalSettings", "AppOwnerDashboard", "AppOwnerInvoice", "AuditLogs", "BulkDataUpload"
    }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly Dictionary<string, string> Labels = new(StringComparer.Ordinal)
    {
        ["Patients"] = "Patient Registration",
        ["Appointments"] = "Doctor Appointment",
        ["PatientPortalQueries"] = "Patient Portal Queries",
        ["Tickets"] = "OPD Ticket",
        ["EmergencyServices"] = "OPD & Emergency Service",
        ["IpdAdmissions"] = "Patient Admission",
        ["IpdBedOccupancy"] = "Bed Occupancy & Transfer",
        ["IpdBedTurnover"] = "Bed Turnover (Cleaning)",
        ["IpdPatientServices"] = "Services & Charges",
        ["IpdMoneyReceipts"] = "Payments & Receipts",
        ["IpdMedicalDischargeOrders"] = "Medical Clearance",
        ["IpdDischargeBilling"] = "Final Billing & Discharge",
        ["DiagnosticBilling"] = "Investigation Billing",
        ["DiagnosticCashMemoReturns"] = "Cash Memo Return & Refund",
        ["DiagnosticSampleCollection"] = "Sample Collection",
        ["DiagnosticWorklist"] = "Lab Worklist",
        ["DiagnosticResults"] = "Pathology, Imaging & Special Results",
        ["DiagnosticTestMasters"] = "Investigations Setup",
        ["DiagnosticImagingWorklist"] = "Imaging & Special Worklist",
        ["DiagnosticOrders"] = "Doctor's Test Orders",
        ["DoctorDesk"] = "Doctor Desk",
        ["DoctorQueue"] = "Doctor Queue",
        ["DoctorFollowUps"] = "Doctor Follow-ups",
        ["DoctorMyEarnings"] = "Doctor's My Earnings",
        ["PharmacyPrescriptions"] = "Prescriptions & Medicine Indent",
        ["PatientDocuments"] = "Patient Documents",
        ["MedicalCertificates"] = "Medical Certificates",
        ["PharmacyPos"] = "Medicine Sale (POS)",
        ["PharmacySalesReturns"] = "Customer Return",
        ["PharmacyStock"] = "Pharmacy Stock & Expiry",
        ["PharmacyStockControl"] = "Pharmacy Transfer, Issue & Audit",
        ["PharmacyRequisition"] = "Purchase Requisition",
        ["PharmacyPurchases"] = "Purchase / Stock In",
        ["PharmacyReturnsPayments"] = "Supplier Due & Return",
        ["PharmacyMasters"] = "Medicine List & Setup",
        ["OperationSchedule"] = "OT Scheduling & Register",
        ["OperationTheatreNotes"] = "Surgeon's OT Note",
        ["OtCashMemos"] = "OT Billing & Cash Memo",
        ["NurseDesk"] = "Ward Desk, Stickers & Charts",
        ["BloodBank"] = "Blood Bank & Transfusion",
        ["CanteenSales"] = "Canteen Sales (POS)",
        ["CanteenChallanPage"] = "Canteen Stock Challan",
        ["CanteenProducts"] = "Canteen Products & Menu",
        ["CanteenDues"] = "Canteen Staff Dues",
        ["Accounts"] = "Accounts: Vouchers, Ledger & Day Closing",
        ["AccountsExpenses"] = "Expense & Payments",
        ["AccountsProfitLoss"] = "Profit & Loss",
        ["AccountsSetup"] = "Accounts Setup",
        ["AccountsCostCenters"] = "Cost Centers",
        ["AccountsFixedAssets"] = "Fixed Assets",
        ["AccountsMonthEnd"] = "Month-End Close",
        ["FinancialReports"] = "Financial Reports",
        ["Hrm"] = "HRM, Rostering & Payroll",
        ["StoreRequisitions"] = "Department Requisition",
        ["StoreIssuePage"] = "Issue to Department",
        ["StoreReturns"] = "Department Return",
        ["StoreStockPage"] = "Store Stock & Expiry",
        ["StoreStockControl"] = "Store Transfer & Stock Count",
        ["StoreChallanPage"] = "Goods Receive (GRN)",
        ["StoreReports"] = "Consumption Report",
        ["StoreProductsPage"] = "Item List & Setup",
        ["Reports"] = "Reports Hub",
        ["MisReports"] = "MIS Report"
    };

    private static readonly Lazy<(FrozenDictionary<Type, PermissionPage> ByType, FrozenDictionary<string, PermissionPage> ByPath, IReadOnlyList<PermissionPage> All)> Data = new(Build);

    public static IReadOnlyList<PermissionPage> All => Data.Value.All;

    public static PermissionPage? ForType(Type pageType) => Data.Value.ByType.GetValueOrDefault(pageType);

    /// <summary>The listed page a menu link opens, or null when the link is not to a listed page.</summary>
    public static PermissionPage? ForHref(string? href)
    {
        if (string.IsNullOrWhiteSpace(href)) return null;
        return Data.Value.ByPath.GetValueOrDefault(NormalizePath(href));
    }

    public static bool IsEditableRole(string role) => EditableRoleSet.Contains(role);

    private static string NormalizePath(string href)
    {
        var path = href.Split('?', '#')[0].Trim().TrimEnd('/').ToLowerInvariant();
        return path.Length == 0 ? "/" : path.StartsWith('/') ? path : "/" + path;
    }

    private static (FrozenDictionary<Type, PermissionPage>, FrozenDictionary<string, PermissionPage>, IReadOnlyList<PermissionPage>) Build()
    {
        var moduleOrder = LicensedModules.All.Select((m, i) => (m.Code, i)).ToDictionary(x => x.Code, x => x.i, StringComparer.OrdinalIgnoreCase);
        var byType = new Dictionary<Type, PermissionPage>();
        var byPath = new Dictionary<string, PermissionPage>(StringComparer.Ordinal);

        foreach (var type in typeof(PagePermissionCatalog).Assembly.GetTypes())
        {
            if (!typeof(IComponent).IsAssignableFrom(type) || type.IsAbstract || ProtectedPages.Contains(type.Name)) continue;
            var routes = type.GetCustomAttributes<RouteAttribute>(inherit: false).Select(r => r.Template).ToList();
            if (routes.Count == 0) continue;
            var roles = type.GetCustomAttributes<AuthorizeAttribute>(inherit: true)
                .SelectMany(a => (a.Roles ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                .Distinct(StringComparer.Ordinal).ToList();
            // Only pages already shared with staff roles; Administrator-only, owner and patient pages stay as they are.
            if (!roles.Any(EditableRoleSet.Contains) || roles.Contains(RoleNames.Patient) || roles.Contains(RoleNames.AppOwner)) continue;

            var module = LicensedModules.ForPage(type);
            var group = module is not null && LicensedModules.ByCode.TryGetValue(module, out var m) ? m.Name : "Other";
            var order = module is not null && moduleOrder.TryGetValue(module, out var o) ? o : int.MaxValue;
            var main = routes.FirstOrDefault(r => !r.Contains('{')) ?? routes[0];
            var page = new PermissionPage(type, type.Name, Labels.GetValueOrDefault(type.Name) ?? type.Name, main, group, order, roles);
            byType[type] = page;
            foreach (var route in routes.Where(r => !r.Contains('{')))
                byPath[NormalizePath(route)] = page;
        }

        var all = byType.Values.OrderBy(x => x.GroupOrder).ThenBy(x => x.Group).ThenBy(x => x.Label).ToList();
        return (byType.ToFrozenDictionary(), byPath.ToFrozenDictionary(StringComparer.Ordinal), all);
    }
}

/// <summary>
/// Answers "may this user open this page / see this menu link?" using the page defaults plus
/// the administrator's overrides from Role_Page_Access (kept in memory, reloaded on save).
/// </summary>
public static class RolePermissions
{
    private static volatile FrozenDictionary<string, bool> _overrides = FrozenDictionary<string, bool>.Empty;

    /// <summary>Raised after the overrides were reloaded, so open menus can redraw.</summary>
    public static event Action? Changed;

    private static string Key(string role, string pageKey) => role + "|" + pageKey;

    /// <summary>The stored override for one role and page, or null when the default applies.</summary>
    public static bool? Override(string role, string pageKey) =>
        _overrides.TryGetValue(Key(role, pageKey), out var allowed) ? allowed : null;

    public static async Task ReloadAsync(IDbContextFactory<HpmDbContext> dbFactory, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var rows = await db.RolePageAccesses.AsNoTracking().Select(x => new { x.RoleName, x.PageKey, x.IsAllowed }).ToListAsync(ct);
        _overrides = rows.ToFrozenDictionary(x => Key(x.RoleName, x.PageKey), x => x.IsAllowed, StringComparer.Ordinal);
        Changed?.Invoke();
    }

    /// <summary>Whether one role may open a listed page, given that page's default role list.</summary>
    public static bool RoleAllowed(string role, PermissionPage page, IReadOnlyList<string> defaultRoles) =>
        Override(role, page.Key) ?? defaultRoles.Contains(role);

    /// <summary>The page gate. Pages that are not listed are left to their own [Authorize] rule.</summary>
    public static bool CanOpenPage(ClaimsPrincipal user, Type pageType)
    {
        var page = PagePermissionCatalog.ForType(pageType);
        return page is null || Allowed(user, page, page.DefaultRoles);
    }

    /// <summary>The menu check: a link to a listed page follows the same rule as the page itself.</summary>
    public static bool CanView(ClaimsPrincipal user, string? href, IReadOnlyList<string> menuRoles)
    {
        var page = PagePermissionCatalog.ForHref(href);
        return page is null ? ModuleAccess.CanView(user, menuRoles) : Allowed(user, page, menuRoles);
    }

    private static bool Allowed(ClaimsPrincipal user, PermissionPage page, IReadOnlyList<string> defaultRoles)
    {
        if (user.Identity?.IsAuthenticated != true) return false;
        // Administrator (and any other role that is not editable) keeps the default rule untouched.
        foreach (var role in defaultRoles)
            if (!PagePermissionCatalog.IsEditableRole(role) && user.IsInRole(role)) return true;
        foreach (var role in PagePermissionCatalog.EditableRoles)
            if (user.IsInRole(role) && RoleAllowed(role, page, defaultRoles)) return true;
        return false;
    }
}

/// <summary>
/// Lets a role an administrator granted a page pass that page's [Authorize(Roles = …)] rule,
/// both on a full page load (endpoint) and inside the router. Removing access is enforced by
/// LicensedRouteView, which checks <see cref="RolePermissions.CanOpenPage"/> before showing a page.
/// </summary>
public sealed class RolePermissionAuthorizationHandler : AuthorizationHandler<RolesAuthorizationRequirement>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, RolesAuthorizationRequirement requirement)
    {
        var pageType = context.Resource switch
        {
            Microsoft.AspNetCore.Components.RouteData route => route.PageType,
            HttpContext http => http.GetEndpoint()?.Metadata.GetMetadata<ComponentTypeMetadata>()?.Type,
            _ => null
        };
        if (pageType is not null && PagePermissionCatalog.ForType(pageType) is not null && RolePermissions.CanOpenPage(context.User, pageType))
            context.Succeed(requirement);
        return Task.CompletedTask;
    }
}
