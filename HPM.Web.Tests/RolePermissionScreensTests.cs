using System.Security.Claims;
using HPM.Web.Components.Pages;
using HPM.Web.Security;

namespace HPM.Web.Tests;

public sealed class RolePermissionScreensTests
{
    private static ClaimsPrincipal User(string role) =>
        new(new ClaimsIdentity([new Claim(ClaimTypes.Name, "t"), new Claim(ClaimTypes.Role, role)], "test"));

    [Fact]
    public void The_results_page_has_a_switch_for_each_screen()
    {
        var keys = PagePermissionCatalog.AllForType(typeof(DiagnosticResults)).Select(x => x.Key).ToList();
        Assert.Equal(["DiagnosticResults", "DiagnosticResults.Imaging", "DiagnosticResults.Special"], keys.OrderBy(x => x));
        Assert.Equal("DiagnosticResults.Imaging", PagePermissionCatalog.ForHref("/diagnostic/imaging-results?memoId=5")!.Key);
        Assert.Equal("DiagnosticResults.Special", PagePermissionCatalog.ForHref("/diagnostic/special-results")!.Key);
        Assert.Equal("DiagnosticResults", PagePermissionCatalog.ForHref("/diagnostic/pathology-results")!.Key);
        Assert.Equal("DiagnosticResults", PagePermissionCatalog.ForHref("/diagnostic/results")!.Key);
    }

    [Fact]
    public void Each_screen_follows_its_own_default()
    {
        var page = typeof(DiagnosticResults);
        var biochemist = User(RoleNames.Biochemist);
        Assert.True(RolePermissions.CanOpenPage(biochemist, page, "/diagnostic/pathology-results"));
        Assert.False(RolePermissions.CanOpenPage(biochemist, page, "/diagnostic/imaging-results"));
        Assert.False(RolePermissions.CanOpenPage(biochemist, page, "/diagnostic/special-results"));
        Assert.True(RolePermissions.CanOpenAnyScreen(biochemist, page));

        var lab = User(RoleNames.LabTechnician);
        Assert.True(RolePermissions.CanOpenPage(lab, page, "/diagnostic/imaging-results"));
        Assert.False(RolePermissions.CanOpenAnyScreen(User(RoleNames.Cashier), page));
    }

    [Fact]
    public void An_advertiser_campaigner_opens_only_the_discount_cards_page()
    {
        var campaigner = User(RoleNames.Campaigner);
        var pages = PagePermissionCatalog.All
            .Where(p => RolePermissions.CanOpenPage(campaigner, p.PageType, p.Route))
            .Select(p => p.Key).Distinct().ToList();
        Assert.Equal(["DiscountCards"], pages);
        Assert.True(RolePermissions.CanView(campaigner, "/discount-cards", ModuleAccess.DiscountCards));
        Assert.False(RolePermissions.CanView(campaigner, "/patients", ModuleAccess.PatientRegistration));
        Assert.Contains(RoleNames.Campaigner, RoleNames.All);
        Assert.True(HospitalLicenseService.StaffRoleAvailable(RoleNames.Campaigner, new HashSet<string> { LicensedModules.Registration }));
    }
}
