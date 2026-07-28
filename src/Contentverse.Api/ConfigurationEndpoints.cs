using System.Text.Json;
using Contentverse.Api.Infrastructure;
using Contentverse.Modules.Audit;
using Contentverse.Modules.Configuration;
using Contentverse.Modules.Identity;
using Contentverse.Modules.Tenancy;

namespace Contentverse.Api;

internal static class ConfigurationEndpoints
{
    public static void MapConfigurationEndpoints(this WebApplication app, IConfiguration configuration)
    {
        var group = app.MapGroup("/admin").RequireAuthorizationIfKeycloak(configuration);

        group.MapGet("/deployments", async (ITenantContextAccessor tenant, IIdentityResolver identity, IDeploymentRepository repository, CancellationToken ct) =>
        {
            var admin = await ResolveTenantAdminAsync(tenant, identity, ct);
            return admin.User is null ? admin.Error! : Results.Ok(await repository.ListAsync(tenant.Current.TenantId, ct));
        });

        group.MapPut("/deployments/{deploymentId}", async (string deploymentId, SaveDeploymentRequest request, ITenantContextAccessor tenant, IIdentityResolver identity, IDeploymentRepository repository, IAuditTrail audit, CancellationToken ct) =>
        {
            var admin = await ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            var saved = await repository.SaveAsync(new SaveDeploymentCommand(deploymentId, tenant.Current.TenantId, request.DisplayName, request.DeploymentMode, request.Status), ct);
            await AuditAsync(audit, tenant.Current.TenantId, admin.User.UserId, AuditAction.DeploymentSaved, "Deployment", deploymentId, ct);
            return Results.Ok(saved);
        });

        group.MapGet("/secret-references", async (ITenantContextAccessor tenant, IIdentityResolver identity, ISecretReferenceRepository repository, CancellationToken ct) =>
        {
            var admin = await ResolveTenantAdminAsync(tenant, identity, ct);
            return admin.User is null ? admin.Error! : Results.Ok(await repository.ListAsync(tenant.Current.TenantId, ct));
        });

        group.MapPut("/secret-references/{secretReference}", async (string secretReference, SaveSecretReferenceRequest request, ITenantContextAccessor tenant, IIdentityResolver identity, ISecretReferenceRepository repository, IAuditTrail audit, CancellationToken ct) =>
        {
            var admin = await ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            var saved = await repository.SaveAsync(new SaveSecretReferenceCommand(secretReference, tenant.Current.TenantId, request.Provider, request.Locator), ct);
            await AuditAsync(audit, tenant.Current.TenantId, admin.User.UserId, AuditAction.SecretReferenceSaved, "SecretReference", secretReference, ct, new Dictionary<string, string> { ["provider"] = saved.Provider });
            return Results.Ok(saved);
        });

        group.MapGet("/rooms", async (ITenantContextAccessor tenant, IIdentityResolver identity, IRoomRepository repository, CancellationToken ct) =>
        {
            var admin = await ResolveTenantAdminAsync(tenant, identity, ct);
            return admin.User is null ? admin.Error! : Results.Ok(await repository.ListAsync(tenant.Current.TenantId, ct));
        });

        group.MapPut("/rooms/{roomId:guid}", async (Guid roomId, SaveRoomRequest request, ITenantContextAccessor tenant, IIdentityResolver identity, IRoomRepository repository, IAuditTrail audit, CancellationToken ct) =>
        {
            var admin = await ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            var saved = await repository.SaveAsync(new SaveRoomCommand(roomId, tenant.Current.TenantId, request.DeploymentId, request.RoomCode, request.DisplayName, request.Description, request.DataIsolationMode, request.DatabaseProvider, request.DatabaseHost, request.DatabasePort, request.DatabaseName, request.ConnectionSecretReference, request.Status), ct);
            await AuditAsync(audit, tenant.Current.TenantId, admin.User.UserId, AuditAction.RoomSaved, "Room", roomId.ToString(), ct);
            return Results.Ok(saved);
        });

        group.MapGet("/configuration", async (ITenantContextAccessor tenant, IIdentityResolver identity, IConfigurationRepository repository, CancellationToken ct) =>
        {
            var admin = await ResolveTenantAdminAsync(tenant, identity, ct);
            return admin.User is null ? admin.Error! : Results.Ok(await repository.ListDefinitionsAsync(ct));
        });

        group.MapGet("/configuration/{settingKey}", async (string settingKey, string? deploymentId, Guid? roomId, ITenantContextAccessor tenant, IIdentityResolver identity, IConfigurationResolver resolver, CancellationToken ct) =>
        {
            var admin = await ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            var resolved = await resolver.ResolveAsync(tenant.Current.TenantId, deploymentId, roomId, settingKey, ct);
            return resolved is null ? Results.NotFound() : Results.Ok(resolved);
        });

        group.MapPut("/configuration/{settingKey}", async (string settingKey, SaveConfigurationRequest request, ITenantContextAccessor tenant, IIdentityResolver identity, IConfigurationRepository repository, IConfigurationResolver resolver, IAuditTrail audit, CancellationToken ct) =>
        {
            var admin = await ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            var saved = await repository.SaveAsync(new SaveConfigurationValueCommand(settingKey, tenant.Current.TenantId, request.Scope, request.DeploymentId, request.RoomId, request.Value, request.SecretReference, request.ExpectedVersion, admin.User.UserId), ct);
            resolver.InvalidateTenant(tenant.Current.TenantId);
            await AuditAsync(audit, tenant.Current.TenantId, admin.User.UserId, AuditAction.ConfigurationChanged, "Configuration", settingKey, ct, new Dictionary<string, string> { ["scope"] = request.Scope.ToString(), ["version"] = saved.Version.ToString() });
            return Results.Ok(saved);
        });

        group.MapDelete("/configuration/{settingKey}", async (string settingKey, ConfigurationScope scope, string? deploymentId, Guid? roomId, long? expectedVersion, ITenantContextAccessor tenant, IIdentityResolver identity, IConfigurationRepository repository, IConfigurationResolver resolver, IAuditTrail audit, CancellationToken ct) =>
        {
            var admin = await ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            var reset = await repository.ResetAsync(new ResetConfigurationValueCommand(
                settingKey, tenant.Current.TenantId, scope, deploymentId, roomId,
                expectedVersion, admin.User.UserId), ct);
            if (!reset) return Results.NotFound();
            resolver.InvalidateTenant(tenant.Current.TenantId);
            await AuditAsync(audit, tenant.Current.TenantId, admin.User.UserId,
                AuditAction.ConfigurationReset, "Configuration", settingKey, ct,
                new Dictionary<string, string> { ["scope"] = scope.ToString() });
            return Results.NoContent();
        });

        group.MapGet("/configuration/{settingKey}/history", async (string settingKey, int? limit, ITenantContextAccessor tenant, IIdentityResolver identity, IConfigurationRepository repository, IAuditTrail audit, CancellationToken ct) =>
        {
            var admin = await ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            var history = await repository.GetHistoryAsync(tenant.Current.TenantId, settingKey, limit ?? 50, ct);
            await AuditAsync(audit, tenant.Current.TenantId, admin.User.UserId, AuditAction.ConfigurationHistoryViewed, "Configuration", settingKey, ct);
            return Results.Ok(history);
        });

        group.MapGet("/email-profiles", async (ITenantContextAccessor tenant, IIdentityResolver identity, IEmailProfileRepository repository, CancellationToken ct) =>
        {
            var admin = await ResolveTenantAdminAsync(tenant, identity, ct);
            return admin.User is null ? admin.Error! : Results.Ok(await repository.ListAsync(tenant.Current.TenantId, ct));
        });

        group.MapGet("/email-profiles/effective", async (Guid? roomId, ITenantContextAccessor tenant, IIdentityResolver identity, IEmailProfileRepository repository, CancellationToken ct) =>
        {
            var admin = await ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            var profile = await repository.GetEffectiveAsync(tenant.Current.TenantId, roomId, ct);
            return profile is null ? Results.NotFound() : Results.Ok(profile);
        });

        group.MapPut("/email-profiles/{profileCode}", async (string profileCode, SaveEmailProfileRequest request, ITenantContextAccessor tenant, IIdentityResolver identity, IEmailProfileRepository repository, IConfigurationResolver resolver, IAuditTrail audit, CancellationToken ct) =>
        {
            var admin = await ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            var saved = await repository.SaveAsync(new SaveEmailProfileCommand(tenant.Current.TenantId, profileCode, request.DisplayName, request.SmtpHost, request.SmtpPort, request.SecurityMode, request.Username, request.PasswordSecretReference, request.SenderAddress, request.SenderName, request.IsEnabled, request.IsTenantDefault, request.ExpectedVersion, admin.User.UserId), ct);
            resolver.InvalidateTenant(tenant.Current.TenantId);
            await AuditAsync(audit, tenant.Current.TenantId, admin.User.UserId, AuditAction.EmailProfileSaved, "EmailProfile", saved.EmailProfileId.ToString(), ct, new Dictionary<string, string> { ["profileCode"] = profileCode, ["version"] = saved.Version.ToString() });
            return Results.Ok(saved);
        });

        group.MapPut("/rooms/{roomId:guid}/email-profile", async (Guid roomId, AssignEmailProfileRequest request, ITenantContextAccessor tenant, IIdentityResolver identity, IEmailProfileRepository repository, IConfigurationResolver resolver, IAuditTrail audit, CancellationToken ct) =>
        {
            var admin = await ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            await repository.AssignToRoomAsync(tenant.Current.TenantId, roomId, request.EmailProfileId, admin.User.UserId, ct);
            resolver.InvalidateTenant(tenant.Current.TenantId);
            await AuditAsync(audit, tenant.Current.TenantId, admin.User.UserId, AuditAction.EmailProfileAssigned, "Room", roomId.ToString(), ct, new Dictionary<string, string> { ["emailProfileId"] = request.EmailProfileId.ToString() });
            return Results.NoContent();
        });
    }

    private static async ValueTask<(ApplicationUser? User, IResult? Error)> ResolveTenantAdminAsync(ITenantContextAccessor tenant, IIdentityResolver identity, CancellationToken ct)
    {
        var resolved = await identity.ResolveCurrentUserAsync(tenant.Current, ct);
        if (!resolved.IsAuthenticated || resolved.User is null) return (null, Results.Unauthorized());
        return resolved.User.CanAdministerTenant()
            ? (resolved.User, null)
            : (null, Results.Json(new { error = "TenantAdminRequired", message = "TenantAdmin role is required." }, statusCode: StatusCodes.Status403Forbidden));
    }

    private static ValueTask AuditAsync(IAuditTrail audit, string tenantId, string userId, string action, string entityType, string entityId, CancellationToken ct, IReadOnlyDictionary<string, string>? metadata = null) =>
        audit.AppendAsync(new AuditEvent(Guid.NewGuid(), tenantId, userId, action, entityType, entityId, true, null, metadata ?? new Dictionary<string, string>(), DateTimeOffset.UtcNow), ct);

    internal sealed record SaveDeploymentRequest(string DisplayName, string DeploymentMode, DeploymentStatus Status);
    internal sealed record SaveSecretReferenceRequest(string Provider, string Locator);
    internal sealed record SaveRoomRequest(string DeploymentId, string RoomCode, string DisplayName, string? Description, RoomDataIsolationMode DataIsolationMode, string? DatabaseProvider, string? DatabaseHost, int? DatabasePort, string? DatabaseName, string? ConnectionSecretReference, RoomStatus Status);
    internal sealed record SaveConfigurationRequest(ConfigurationScope Scope, string? DeploymentId, Guid? RoomId, JsonElement? Value, string? SecretReference, long? ExpectedVersion);
    internal sealed record SaveEmailProfileRequest(string DisplayName, string SmtpHost, int SmtpPort, EmailSecurityMode SecurityMode, string? Username, string? PasswordSecretReference, string SenderAddress, string SenderName, bool IsEnabled, bool IsTenantDefault, long? ExpectedVersion);
    internal sealed record AssignEmailProfileRequest(Guid EmailProfileId);
}
