using Contentverse.Modules.Identity;

namespace Contentverse.Modules.Forms;

public static class FormPermissions
{
    public const string View = "forms.view";
    public const string Manage = "forms.manage";
    public const string Publish = "forms.publish";
    public const string ViewSubmissions = "forms.submissions.view";
    public const string RetrySubmissions = "forms.submissions.retry";
    public const string FeatureCode = "forms.external-intake";

    public static bool CanViewForms(this ApplicationUser user) =>
        user.CanAdministerTenant() || user.Permissions.Contains(View) || user.Permissions.Contains(Manage);

    public static bool CanManageForms(this ApplicationUser user) =>
        user.CanAdministerTenant() || user.Permissions.Contains(Manage);

    public static bool CanPublishForms(this ApplicationUser user) =>
        user.CanAdministerTenant() || user.Permissions.Contains(Publish);

    public static bool CanViewFormSubmissions(this ApplicationUser user) =>
        user.CanAdministerTenant() || user.Permissions.Contains(ViewSubmissions) ||
        user.Permissions.Contains(RetrySubmissions);

    public static bool CanRetryFormSubmissions(this ApplicationUser user) =>
        user.CanAdministerTenant() || user.Permissions.Contains(RetrySubmissions);
}
