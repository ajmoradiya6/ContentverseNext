using Contentverse.Api.Infrastructure;
using Contentverse.Modules.Configuration;
using Contentverse.Modules.Identity;
using Contentverse.Modules.Licensing;
using Contentverse.Modules.Repository;
using Contentverse.Modules.Tenancy;

namespace Contentverse.Api;

internal static class WorkspaceEndpoints
{
    public static void MapWorkspaceEndpoints(this WebApplication app, IConfiguration configuration)
    {
        app.MapGet("/api/workspace/bootstrap", async (
            ITenantContextAccessor tenantContext,
            ITenantRepository tenants,
            IRoomRepository rooms,
            IIdentityResolver identityResolver,
            ISaasAdministrationRepository saasAdministration,
            IRepositoryPermissionRepository repositoryPermissions,
            DeploymentProfile deploymentProfile,
            CancellationToken cancellationToken) =>
        {
            var requestTenant = tenantContext.Current;
            var tenant = await tenants.FindByIdAsync(requestTenant.TenantId, cancellationToken);
            if (tenant is null)
            {
                return Results.NotFound(new
                {
                    error = "TenantNotFound",
                    message = $"Tenant '{requestTenant.TenantId}' is not registered."
                });
            }

            deploymentProfile.EnsureTenantCompatible(tenant);

            var identity = await identityResolver.ResolveCurrentUserAsync(requestTenant, cancellationToken);
            if (!identity.IsAuthenticated || identity.User is not { IsActive: true } user)
            {
                return Results.Unauthorized();
            }

            var availableRooms = await rooms.ListAsync(requestTenant.TenantId, cancellationToken);
            if (deploymentProfile.AdministrationExperience == "Saas")
            {
                if (user.CanonicalUserId is null) return Results.Unauthorized();
                var accessible = await saasAdministration.ListAccessibleRoomIdsAsync(
                    requestTenant.TenantId, user.CanonicalUserId.Value, cancellationToken);
                availableRooms = availableRooms.Where(room => accessible.Contains(room.RoomId)).ToArray();
            }
            var visibleRooms = new List<RoomRecord>();
            foreach (var room in availableRooms.Where(value => value.Status == RoomStatus.Active))
                if (await RepositoryAuthorization.HasPermissionAsync(repositoryPermissions,
                        requestTenant.TenantId, room.RoomId, null, user,
                        RepositoryPermissionCodes.Browse, cancellationToken))
                    visibleRooms.Add(room);
            return Results.Ok(new
            {
                tenant,
                user,
                rooms = visibleRooms,
                administrationExperience = deploymentProfile.AdministrationExperience,
                capabilities = deploymentProfile.Capabilities
            });
        }).RequireAuthorizationIfKeycloak(configuration);
    }
}
