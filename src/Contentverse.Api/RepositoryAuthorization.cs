using Contentverse.Modules.Identity;
using Contentverse.Modules.Repository;

namespace Contentverse.Api;

internal static class RepositoryAuthorization
{
    internal static RepositoryPermissionPrincipal Principal(ApplicationUser user) => new(
        user.CanonicalUserId,
        user.CanAdministerTenant(),
        user.CanManageLicensing(),
        user.CanViewDocuments(),
        user.CanManageDocuments(),
        user.ExternalGroups);

    internal static DocumentAccessPrincipal DocumentPrincipal(ApplicationUser user) => new(
        user.UserId,
        user.CanonicalUserId,
        user.Roles,
        user.AccessProfiles.Select(value => value.AccessProfileId).ToArray(),
        user.ExternalGroups,
        user.CanAdministerTenant(),
        user.CanManageLicensing(),
        user.CanViewDocuments(),
        user.CanManageDocuments());

    internal static ValueTask<bool> HasPermissionAsync(
        IRepositoryPermissionRepository permissions,
        string tenantId,
        Guid roomId,
        Guid? folderId,
        ApplicationUser user,
        string permissionCode,
        CancellationToken cancellationToken) =>
        permissions.HasPermissionAsync(
            tenantId, roomId, folderId, Principal(user), permissionCode, cancellationToken);

    internal static IResult Denied(string permissionCode) => Results.Json(new
    {
        error = "RepositoryPermissionDenied",
        permission = permissionCode,
        message = "You do not have permission to perform this operation at this repository location."
    }, statusCode: StatusCodes.Status403Forbidden);
}
