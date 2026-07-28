using Contentverse.Api.Infrastructure;
using Contentverse.Modules.Configuration;
using Contentverse.Modules.Identity;
using Contentverse.Modules.Licensing;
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
            return Results.Ok(new
            {
                tenant,
                user,
                rooms = availableRooms.Where(room => room.Status == RoomStatus.Active),
                administrationExperience = deploymentProfile.AdministrationExperience,
                capabilities = deploymentProfile.Capabilities
            });
        }).RequireAuthorizationIfKeycloak(configuration);
    }
}
