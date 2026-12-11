using Contentverse.Modules.Identity;
using Contentverse.Modules.Repository;
using Contentverse.Modules.Tenancy;

namespace Contentverse.Api;

internal sealed class RepositoryDocumentPermissionFilter(string permissionCode) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var tenant = http.RequestServices.GetRequiredService<ITenantContextAccessor>();
        var identity = http.RequestServices.GetRequiredService<IIdentityResolver>();
        var documents = http.RequestServices.GetRequiredService<IDocumentRepository>();
        var documentAccess = http.RequestServices.GetRequiredService<IDocumentAccessPolicy>();
        var permissions = http.RequestServices.GetRequiredService<IRepositoryPermissionRepository>();
        var resolved = await identity.ResolveCurrentUserAsync(tenant.Current, http.RequestAborted);
        if (!resolved.IsAuthenticated || resolved.User is not { IsActive: true } user)
            return await next(context);

        Guid roomId;
        Guid? folderId;
        if (http.Request.RouteValues.TryGetValue("documentId", out var routeValue) &&
            Guid.TryParse(routeValue?.ToString(), out var documentId))
        {
            var document = await documents.FindByIdAsync(
                tenant.Current.TenantId, documentId, http.RequestAborted);
            if (document?.RoomId is not Guid documentRoom) return await next(context);
            var workflowTaskGrant = false;
            if (permissionCode.Equals(RepositoryPermissionCodes.Read, StringComparison.OrdinalIgnoreCase))
            {
                var editAuthorization = http.RequestServices.GetRequiredService<IDocumentEditAuthorizationService>();
                var decision = await editAuthorization.AuthorizeAsync(
                    tenant.Current.TenantId, documentId, user, http.RequestAborted);
                workflowTaskGrant = decision.Allowed &&
                    decision.Mode == DocumentEditAuthorizationMode.WorkflowTask;
            }
            if (!workflowTaskGrant && !await documentAccess.CanReadAsync(
                    tenant.Current.TenantId, documentId,
                    RepositoryAuthorization.DocumentPrincipal(user), http.RequestAborted))
                return RepositoryAuthorization.Denied(RepositoryPermissionCodes.Read);
            roomId = documentRoom;
            folderId = document.FolderId;
            if (workflowTaskGrant) return await next(context);
        }
        else if (http.Request.HasFormContentType)
        {
            var form = await http.Request.ReadFormAsync(http.RequestAborted);
            if (!Guid.TryParse(form["roomId"], out roomId)) return await next(context);
            folderId = Guid.TryParse(form["folderId"], out var parsedFolder) ? parsedFolder : null;
        }
        else
        {
            throw new InvalidOperationException(
                $"Repository permission filter '{permissionCode}' requires a documentId route value or repository form location.");
        }

        return await RepositoryAuthorization.HasPermissionAsync(
            permissions, tenant.Current.TenantId, roomId, folderId, user,
            permissionCode, http.RequestAborted)
            ? await next(context)
            : RepositoryAuthorization.Denied(permissionCode);
    }
}

internal static class RepositoryDocumentPermissionFilterExtensions
{
    internal static RouteGroupBuilder RequireRepositoryDocumentPermission(
        this RouteGroupBuilder group, string permissionCode) =>
        group.AddEndpointFilter(new RepositoryDocumentPermissionFilter(permissionCode));
}
