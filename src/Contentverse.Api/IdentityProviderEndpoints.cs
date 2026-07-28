using System.Text.Json;
using Contentverse.Api.Infrastructure;
using Contentverse.Modules.Audit;
using Contentverse.Modules.Identity;
using Contentverse.Modules.Tenancy;

namespace Contentverse.Api;

internal static class IdentityProviderEndpoints
{
    public static void MapIdentityProviderEndpoints(this WebApplication app, IConfiguration configuration)
    {
        var group = app.MapGroup("/admin/identity-providers")
            .RequireAuthorizationIfKeycloak(configuration);

        group.MapGet("/", async (
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IIdentityProviderRepository repository,
            CancellationToken ct) =>
        {
            var admin = await ResolveTenantAdminAsync(tenant, identity, ct);
            return admin is null
                ? TenantAdminRequired()
                : Results.Ok(await repository.ListAsync(tenant.Current.TenantId, ct));
        });

        group.MapPut("/{providerId}", async (
            string providerId,
            SaveIdentityProviderRequest request,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IIdentityProviderRepository repository,
            IAuditTrail audit,
            CancellationToken ct) =>
        {
            var admin = await ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin is null)
            {
                return TenantAdminRequired();
            }

            var saved = await repository.SaveAsync(
                new SaveIdentityProviderCommand(
                    providerId, tenant.Current.TenantId, request.Type, request.DisplayName,
                    request.AuthorityUrl, request.ClientId, request.ClientSecretReference,
                    request.Metadata, request.IsEnabled, request.ExpectedVersion, admin.UserId),
                ct);
            await AuditAsync(
                audit, tenant.Current.TenantId, admin.UserId, AuditAction.IdentityProviderSaved,
                providerId, new Dictionary<string, string>
                {
                    ["providerType"] = saved.Type.ToString(),
                    ["enabled"] = saved.IsEnabled.ToString(),
                    ["version"] = saved.Version.ToString()
                }, ct);
            return Results.Ok(saved);
        });

        group.MapGet("/{providerId}/history", async (
            string providerId,
            int? limit,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IIdentityProviderRepository repository,
            IAuditTrail audit,
            CancellationToken ct) =>
        {
            var admin = await ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin is null)
            {
                return TenantAdminRequired();
            }

            var history = await repository.GetHistoryAsync(
                tenant.Current.TenantId, providerId, limit ?? 50, ct);
            await AuditAsync(
                audit, tenant.Current.TenantId, admin.UserId,
                AuditAction.IdentityProviderHistoryViewed, providerId,
                new Dictionary<string, string>(), ct);
            return Results.Ok(history);
        });
    }

    private static async ValueTask<ApplicationUser?> ResolveTenantAdminAsync(
        ITenantContextAccessor tenant,
        IIdentityResolver identity,
        CancellationToken cancellationToken)
    {
        var resolved = await identity.ResolveCurrentUserAsync(tenant.Current, cancellationToken);
        return resolved.IsAuthenticated && resolved.User is { IsActive: true } user && user.CanAdministerTenant()
            ? user
            : null;
    }

    private static IResult TenantAdminRequired() => Results.Json(
        new { error = "TenantAdminRequired", message = "TenantAdmin role is required." },
        statusCode: StatusCodes.Status403Forbidden);

    private static ValueTask AuditAsync(
        IAuditTrail audit,
        string tenantId,
        string userId,
        string action,
        string providerId,
        IReadOnlyDictionary<string, string> metadata,
        CancellationToken cancellationToken) =>
        audit.AppendAsync(
            new AuditEvent(
                Guid.NewGuid(), tenantId, userId, action, "IdentityProvider", providerId,
                Succeeded: true, FailureReason: null, metadata, DateTimeOffset.UtcNow),
            cancellationToken);

    internal sealed record SaveIdentityProviderRequest(
        ExternalIdentityProviderType Type,
        string DisplayName,
        string? AuthorityUrl,
        string? ClientId,
        string? ClientSecretReference,
        JsonElement Metadata,
        bool IsEnabled,
        long? ExpectedVersion);
}
