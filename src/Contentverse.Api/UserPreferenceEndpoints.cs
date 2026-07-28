using System.Text.Json;
using Contentverse.Api.Infrastructure;
using Contentverse.Modules.Audit;
using Contentverse.Modules.Identity;
using Contentverse.Modules.Tenancy;
using Contentverse.Modules.UserPreferences;

namespace Contentverse.Api;

internal static class UserPreferenceEndpoints
{
    public static void MapUserPreferenceEndpoints(this WebApplication app, IConfiguration configuration)
    {
        var group = app.MapGroup("/api/me/preferences").RequireAuthorizationIfKeycloak(configuration);

        group.MapGet("/", async (
            Guid? roomId,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IUserPreferenceResolver resolver,
            CancellationToken ct) =>
        {
            var user = await ResolveUserAsync(tenant, identity, ct);
            return user is null
                ? Results.Unauthorized()
                : Results.Ok(await resolver.ResolveAllAsync(user, roomId, ct));
        });

        group.MapPut("/{preferenceKey}", async (
            string preferenceKey,
            SaveUserPreferenceRequest request,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IUserPreferenceRepository repository,
            IUserPreferenceResolver resolver,
            IAuditTrail audit,
            CancellationToken ct) =>
        {
            var user = await ResolveUserAsync(tenant, identity, ct);
            if (user is null)
            {
                return Results.Unauthorized();
            }

            var saved = await repository.SaveAsync(
                user,
                new SaveUserPreferenceCommand(
                    tenant.Current.TenantId,
                    request.RoomId,
                    preferenceKey,
                    request.Value,
                    request.ExpectedVersion,
                    user.UserId),
                ct);
            resolver.InvalidateUser(tenant.Current.TenantId, user.UserId);
            await AuditAsync(
                audit, tenant.Current.TenantId, user.UserId, AuditAction.UserPreferenceChanged,
                preferenceKey, request.RoomId, saved.Version, ct);
            return Results.Ok(saved);
        });

        group.MapDelete("/{preferenceKey}", async (
            string preferenceKey,
            Guid? roomId,
            long? expectedVersion,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IUserPreferenceRepository repository,
            IUserPreferenceResolver resolver,
            IAuditTrail audit,
            CancellationToken ct) =>
        {
            var user = await ResolveUserAsync(tenant, identity, ct);
            if (user is null)
            {
                return Results.Unauthorized();
            }

            var reset = await repository.ResetAsync(
                user, tenant.Current.TenantId, roomId, preferenceKey, expectedVersion, user.UserId, ct);
            resolver.InvalidateUser(tenant.Current.TenantId, user.UserId);
            await AuditAsync(
                audit, tenant.Current.TenantId, user.UserId, AuditAction.UserPreferenceReset,
                preferenceKey, roomId, version: null, ct);
            return reset ? Results.NoContent() : Results.NotFound();
        });

        group.MapGet("/{preferenceKey}/history", async (
            string preferenceKey,
            Guid? roomId,
            int? limit,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IUserPreferenceRepository repository,
            IAuditTrail audit,
            CancellationToken ct) =>
        {
            var user = await ResolveUserAsync(tenant, identity, ct);
            if (user is null)
            {
                return Results.Unauthorized();
            }

            var history = await repository.GetHistoryAsync(
                user, tenant.Current.TenantId, roomId, preferenceKey, limit ?? 50, ct);
            await AuditAsync(
                audit, tenant.Current.TenantId, user.UserId, AuditAction.UserPreferenceHistoryViewed,
                preferenceKey, roomId, version: null, ct);
            return Results.Ok(history);
        });
    }

    private static async ValueTask<ApplicationUser?> ResolveUserAsync(
        ITenantContextAccessor tenant,
        IIdentityResolver identity,
        CancellationToken cancellationToken)
    {
        var resolved = await identity.ResolveCurrentUserAsync(tenant.Current, cancellationToken);
        return resolved.IsAuthenticated && resolved.User is { IsActive: true } ? resolved.User : null;
    }

    private static ValueTask AuditAsync(
        IAuditTrail audit,
        string tenantId,
        string userId,
        string action,
        string preferenceKey,
        Guid? roomId,
        long? version,
        CancellationToken cancellationToken)
    {
        var metadata = new Dictionary<string, string>();
        if (roomId is not null)
        {
            metadata["roomId"] = roomId.Value.ToString();
        }
        if (version is not null)
        {
            metadata["version"] = version.Value.ToString();
        }

        return audit.AppendAsync(
            new AuditEvent(
                Guid.NewGuid(), tenantId, userId, action, "UserPreference", preferenceKey,
                Succeeded: true, FailureReason: null, metadata, DateTimeOffset.UtcNow),
            cancellationToken);
    }

    internal sealed record SaveUserPreferenceRequest(Guid? RoomId, JsonElement Value, long? ExpectedVersion);
}
