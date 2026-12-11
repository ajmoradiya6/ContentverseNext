namespace Contentverse.Modules.Identity;

public static class IdentityPermissions
{
    public const string TenantAdmin = "platform.tenant-admin";
    public const string LicensingManage = "licensing.manage";
    public const string DocumentsView = "documents.view";
    public const string DocumentsManage = "documents.manage";

    public static bool CanAdministerTenant(this ApplicationUser user) =>
        user.Permissions.Contains(TenantAdmin) || user.Roles.Contains("TenantAdmin");

    public static bool CanManageLicensing(this ApplicationUser user) =>
        user.Permissions.Contains(LicensingManage) || user.CanAdministerTenant();

    public static bool CanManageDocuments(this ApplicationUser user) =>
        user.Permissions.Contains(DocumentsManage) ||
        user.Roles.Contains("DocumentManager");

    public static bool CanViewDocuments(this ApplicationUser user) =>
        user.Permissions.Contains(DocumentsView) ||
        user.CanManageDocuments() ||
        user.CanAdministerTenant();
}
