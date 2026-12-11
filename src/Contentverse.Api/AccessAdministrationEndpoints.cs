using Contentverse.Api.Infrastructure;
using Contentverse.Modules.Audit;
using Contentverse.Modules.Identity;
using Contentverse.Modules.Licensing;
using Contentverse.Modules.Tenancy;
using Contentverse.Platform.Time;

namespace Contentverse.Api;

internal static class AccessAdministrationEndpoints
{
    public static void MapAccessAdministrationEndpoints(
        this WebApplication app,
        IConfiguration configuration)
    {
        var group = app.MapGroup("/admin/access")
            .RequireAuthorizationIfKeycloak(configuration);

        group.MapGet("/permissions", async (
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IAccessAdministrationRepository repository,
            ISystemClock clock,
            CancellationToken ct) =>
        {
            var admin = await ResolveLicensingAdminAsync(tenant, identity, ct);
            return admin.User is null
                ? admin.Error!
                : Results.Ok(await repository.ListPermissionsAsync(tenant.Current.TenantId, clock.UtcNow, ct));
        });

        group.MapGet("/seat-pools", async (
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IAccessAdministrationRepository repository,
            ISystemClock clock,
            CancellationToken ct) =>
        {
            var admin = await ResolveLicensingAdminAsync(tenant, identity, ct);
            return admin.User is null
                ? admin.Error!
                : Results.Ok(await repository.ListSeatPoolsAsync(tenant.Current.TenantId, clock.UtcNow, ct));
        });

        group.MapGet("/profiles", async (
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IAccessAdministrationRepository repository,
            CancellationToken ct) =>
        {
            var admin = await ResolveLicensingAdminAsync(tenant, identity, ct);
            return admin.User is null
                ? admin.Error!
                : Results.Ok(await repository.ListProfilesAsync(tenant.Current.TenantId, ct));
        });

        group.MapPut("/profiles/{profileCode}", async (
            string profileCode,
            SaveAccessProfileRequest request,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IAccessAdministrationRepository repository,
            IAuditTrail audit,
            ISystemClock clock,
            CancellationToken ct) =>
        {
            var admin = await ResolveLicensingAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            var saved = await repository.SaveProfileAsync(
                new SaveAccessProfileCommand(
                    tenant.Current.TenantId, profileCode, request.DisplayName, request.Description,
                    request.SeatPoolId, request.Priority, request.IsActive,
                    request.Permissions ?? [], request.ExpectedVersion, admin.User.UserId),
                clock.UtcNow,
                ct);
            await AuditAsync(
                audit, tenant.Current.TenantId, admin.User.UserId,
                AuditAction.AccessProfileSaved, "AccessProfile", saved.AccessProfileId.ToString(),
                new Dictionary<string, string>
                {
                    ["profileCode"] = saved.ProfileCode,
                    ["permissionCount"] = saved.Permissions.Count.ToString(),
                    ["version"] = saved.Version.ToString()
                }, ct);
            return Results.Ok(saved);
        });

        group.MapGet("/profiles/{accessProfileId:guid}/history", async (
            Guid accessProfileId,
            int? limit,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IAccessAdministrationRepository repository,
            CancellationToken ct) =>
        {
            var admin = await ResolveLicensingAdminAsync(tenant, identity, ct);
            return admin.User is null
                ? admin.Error!
                : Results.Ok(await repository.GetProfileHistoryAsync(
                    tenant.Current.TenantId, accessProfileId, limit ?? 50, ct));
        });

        group.MapGet("/group-mappings", async (
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IAccessAdministrationRepository repository,
            CancellationToken ct) =>
        {
            var admin = await ResolveLicensingAdminAsync(tenant, identity, ct);
            return admin.User is null
                ? admin.Error!
                : Results.Ok(await repository.ListGroupMappingsAsync(tenant.Current.TenantId, ct));
        });

        group.MapGet("/directory-sync", async (
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IDirectorySynchronizationRepository directory, CancellationToken ct) =>
        {
            var admin = await ResolveLicensingAdminAsync(tenant, identity, ct);
            return admin.User is null ? admin.Error! : Results.Ok(await directory.ListPoliciesAsync(tenant.Current.TenantId, ct));
        });

        group.MapPut("/directory-sync/{providerId}", async (
            string providerId, SaveDirectorySyncPolicyRequest request,
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IDirectorySynchronizationRepository directory, IAuditTrail audit, CancellationToken ct) =>
        {
            var admin = await ResolveLicensingAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            var saved = await directory.SavePolicyAsync(new(tenant.Current.TenantId, providerId,
                request.IsEnabled, request.MissingUserAction, request.GracePeriodDays,
                request.ReactivateWhenFound, request.ReleaseNamedSeat, request.ExpectedVersion,
                admin.User.UserId), ct);
            await AuditAsync(audit, tenant.Current.TenantId, admin.User.UserId,
                AuditAction.DirectorySyncPolicySaved, "DirectorySyncPolicy", providerId,
                new Dictionary<string, string> { ["enabled"] = saved.IsEnabled.ToString(),
                    ["missingUserAction"] = saved.MissingUserAction, ["gracePeriodDays"] = saved.GracePeriodDays.ToString(),
                    ["version"] = saved.Version.ToString() }, ct);
            return Results.Ok(saved);
        });

        group.MapGet("/directory-sync-runs", async (
            string? providerId, int? limit, ITenantContextAccessor tenant, IIdentityResolver identity,
            IDirectorySynchronizationRepository directory, CancellationToken ct) =>
        {
            var admin = await ResolveLicensingAdminAsync(tenant, identity, ct);
            return admin.User is null ? admin.Error! : Results.Ok(await directory.ListRunsAsync(
                tenant.Current.TenantId, providerId, limit ?? 50, ct));
        });

        group.MapPost("/directory-sync/{providerId}/snapshot", async (
            string providerId, ApplyDirectorySnapshotRequest request,
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IDirectorySynchronizationRepository directory, IAuditTrail audit, CancellationToken ct) =>
        {
            var admin = await ResolveLicensingAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            var users = (request.Users ?? []).Select(user => new DirectorySnapshotUser(
                user.Subject, user.DisplayName, user.Email, user.IsEnabled, user.Groups ?? [])).ToArray();
            var run = await directory.ApplySnapshotAsync(new(tenant.Current.TenantId, providerId,
                string.IsNullOrWhiteSpace(request.Source) ? "Administrator import" : request.Source,
                request.IsComplete, users, admin.User.UserId), ct);
            await AuditAsync(audit, tenant.Current.TenantId, admin.User.UserId,
                AuditAction.DirectorySnapshotApplied, "DirectorySyncRun", run.RunId.ToString(),
                new Dictionary<string, string> { ["providerId"] = providerId,
                    ["receivedUsers"] = run.ReceivedUsers.ToString(), ["createdUsers"] = run.CreatedUsers.ToString(),
                    ["suspendedUsers"] = run.SuspendedUsers.ToString(), ["isComplete"] = run.IsComplete.ToString() }, ct);
            return Results.Ok(run);
        });

        group.MapPut("/group-mappings/{mappingId:guid}", async (
            Guid mappingId,
            SaveExternalGroupMappingRequest request,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IAccessAdministrationRepository repository,
            IAuditTrail audit,
            CancellationToken ct) =>
        {
            var admin = await ResolveLicensingAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            var saved = await repository.SaveGroupMappingAsync(
                new SaveExternalGroupMappingCommand(
                    mappingId, tenant.Current.TenantId, request.ProviderId,
                    request.ExternalGroupId, request.ExternalGroupPath, request.AccessProfileId,
                    request.Priority, request.IsActive, request.ExpectedVersion, admin.User.UserId),
                ct);
            await AuditAsync(
                audit, tenant.Current.TenantId, admin.User.UserId,
                AuditAction.ExternalGroupMappingSaved, "ExternalGroupMapping", mappingId.ToString(),
                new Dictionary<string, string>
                {
                    ["providerId"] = saved.ProviderId,
                    ["profileCode"] = saved.ProfileCode,
                    ["version"] = saved.Version.ToString()
                }, ct);
            return Results.Ok(saved);
        });

        group.MapGet("/group-mappings/{mappingId:guid}/history", async (
            Guid mappingId,
            int? limit,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IAccessAdministrationRepository repository,
            CancellationToken ct) =>
        {
            var admin = await ResolveLicensingAdminAsync(tenant, identity, ct);
            return admin.User is null
                ? admin.Error!
                : Results.Ok(await repository.GetGroupMappingHistoryAsync(
                    tenant.Current.TenantId, mappingId, limit ?? 50, ct));
        });

        group.MapGet("/users", async (
            string? search,
            int? limit,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IAccessAdministrationRepository repository,
            CancellationToken ct) =>
        {
            var admin = await ResolveLicensingAdminAsync(tenant, identity, ct);
            return admin.User is null
                ? admin.Error!
                : Results.Ok(await repository.ListUsersAsync(
                    tenant.Current.TenantId, search, limit ?? 100, ct));
        });

        group.MapGet("/seat-pools/{seatPoolId:guid}/named-assignments", async (
            Guid seatPoolId,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IAccessAdministrationRepository repository,
            CancellationToken ct) =>
        {
            var admin = await ResolveLicensingAdminAsync(tenant, identity, ct);
            return admin.User is null
                ? admin.Error!
                : Results.Ok(await repository.ListNamedAssignmentsAsync(
                    tenant.Current.TenantId, seatPoolId, ct));
        });

        group.MapPost("/seat-pools/{seatPoolId:guid}/named-assignments/{userId:guid}", async (
            Guid seatPoolId,
            Guid userId,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IAccessAdministrationRepository repository,
            IAuditTrail audit,
            ISystemClock clock,
            CancellationToken ct) =>
        {
            var admin = await ResolveLicensingAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            var result = await repository.AssignNamedSeatAsync(
                tenant.Current.TenantId, seatPoolId, userId,
                admin.User.CanonicalUserId!.Value, clock.UtcNow, ct);
            await AuditAsync(
                audit, tenant.Current.TenantId, admin.User.UserId,
                AuditAction.NamedSeatAssigned, "NamedSeat", userId.ToString(),
                new Dictionary<string, string>
                {
                    ["seatPoolId"] = seatPoolId.ToString(),
                    ["reasonCode"] = result.ReasonCode
                }, ct, result.Assigned, result.Assigned ? null : result.ReasonCode);
            return result.Assigned
                ? Results.Ok(result)
                : Results.Json(result, statusCode: StatusCodes.Status409Conflict);
        });

        group.MapDelete("/seat-pools/{seatPoolId:guid}/named-assignments/{userId:guid}", async (
            Guid seatPoolId,
            Guid userId,
            string? reason,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IAccessAdministrationRepository repository,
            IAuditTrail audit,
            ISystemClock clock,
            CancellationToken ct) =>
        {
            var admin = await ResolveLicensingAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            var released = await repository.ReleaseNamedSeatAsync(
                tenant.Current.TenantId, seatPoolId, userId,
                admin.User.CanonicalUserId!.Value, clock.UtcNow,
                string.IsNullOrWhiteSpace(reason) ? "AdministratorReleased" : reason.Trim(), ct);
            if (!released) return Results.NotFound();
            await AuditAsync(
                audit, tenant.Current.TenantId, admin.User.UserId,
                AuditAction.NamedSeatReleased, "NamedSeat", userId.ToString(),
                new Dictionary<string, string> { ["seatPoolId"] = seatPoolId.ToString() }, ct);
            return Results.NoContent();
        });
    }

    private static async ValueTask<(ApplicationUser? User, IResult? Error)> ResolveLicensingAdminAsync(
        ITenantContextAccessor tenant,
        IIdentityResolver identity,
        CancellationToken cancellationToken)
    {
        var resolved = await identity.ResolveCurrentUserAsync(tenant.Current, cancellationToken);
        if (!resolved.IsAuthenticated || resolved.User is null) return (null, Results.Unauthorized());
        if (!resolved.User.IsActive)
        {
            return (null, Results.Json(
                new { error = "UserInactive", message = "The canonical Contentverse user is inactive." },
                statusCode: StatusCodes.Status403Forbidden));
        }
        if (!resolved.User.CanManageLicensing())
        {
            return (null, Results.Json(
                new { error = "LicensingPermissionRequired", message = "Licensing administration permission is required." },
                statusCode: StatusCodes.Status403Forbidden));
        }
        if (resolved.User.CanonicalUserId is null)
        {
            return (null, Results.Json(
                new { error = "CanonicalIdentityRequired", message = "Canonical database identity is required for access administration." },
                statusCode: StatusCodes.Status503ServiceUnavailable));
        }
        return (resolved.User, null);
    }

    private static ValueTask AuditAsync(
        IAuditTrail audit,
        string tenantId,
        string userId,
        string action,
        string entityType,
        string entityId,
        IReadOnlyDictionary<string, string> metadata,
        CancellationToken cancellationToken,
        bool succeeded = true,
        string? failureReason = null) =>
        audit.AppendAsync(
            new AuditEvent(
                Guid.NewGuid(), tenantId, userId, action, entityType, entityId,
                succeeded, failureReason, metadata, DateTimeOffset.UtcNow),
            cancellationToken);

    internal sealed record SaveAccessProfileRequest(
        string DisplayName,
        string? Description,
        Guid? SeatPoolId,
        int Priority,
        bool IsActive,
        IReadOnlyList<string>? Permissions,
        long? ExpectedVersion);

    internal sealed record SaveExternalGroupMappingRequest(
        string ProviderId,
        string ExternalGroupId,
        string? ExternalGroupPath,
        Guid AccessProfileId,
        int Priority,
        bool IsActive,
        long? ExpectedVersion);

    internal sealed record SaveDirectorySyncPolicyRequest(
        bool IsEnabled, string MissingUserAction, int GracePeriodDays,
        bool ReactivateWhenFound, bool ReleaseNamedSeat, long? ExpectedVersion);

    internal sealed record ApplyDirectorySnapshotRequest(
        string? Source, bool IsComplete, IReadOnlyList<DirectorySnapshotUserRequest>? Users);

    internal sealed record DirectorySnapshotUserRequest(
        string Subject, string DisplayName, string Email, bool IsEnabled, IReadOnlyList<string>? Groups);
}
