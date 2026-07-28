using System.Net;
using System.Net.Mail;
using Contentverse.Api.Infrastructure;
using Contentverse.Modules.Audit;
using Contentverse.Modules.Configuration;
using Contentverse.Modules.Identity;
using Contentverse.Modules.Licensing;
using Contentverse.Modules.Notifications;
using Contentverse.Modules.Tenancy;
using Contentverse.Platform.Time;

namespace Contentverse.Api;

internal static class SaasAdministrationEndpoints
{
    public static void MapSaasAdministrationEndpoints(
        this WebApplication app,
        IConfiguration configuration)
    {
        var group = app.MapGroup("/admin/saas")
            .RequireAuthorizationIfKeycloak(configuration);

        group.MapGet("/overview", async (
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            ISaasAdministrationRepository repository,
            ISystemClock clock,
            CancellationToken ct) =>
        {
            var admin = await ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            var subscription = await repository.GetSubscriptionAsync(
                tenant.Current.TenantId, clock.UtcNow, ct);
            if (subscription is null)
            {
                return Results.NotFound(new
                {
                    error = "SaasSubscriptionNotFound",
                    message = "The tenant has no active SaaS subscription projection."
                });
            }
            var members = await repository.ListMembersAsync(tenant.Current.TenantId, ct);
            var invitations = await repository.ListInvitationsAsync(
                tenant.Current.TenantId, clock.UtcNow, ct);
            return Results.Ok(new { subscription, members, invitations });
        });

        group.MapGet("/rooms", async (
            ITenantContextAccessor tenant, IIdentityResolver identity, IRoomRepository rooms, CancellationToken ct) =>
        {
            var admin = await ResolveTenantAdminAsync(tenant, identity, ct);
            return admin.User is null
                ? admin.Error!
                : Results.Ok(await rooms.ListAsync(tenant.Current.TenantId, ct));
        });

        group.MapGet("/rooms/overview", async (
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            ISaasAdministrationRepository repository,
            CancellationToken ct) =>
        {
            var admin = await ResolveTenantAdminAsync(tenant, identity, ct);
            return admin.User is null
                ? admin.Error!
                : Results.Ok(await repository.GetRoomOverviewAsync(tenant.Current.TenantId, ct));
        });

        group.MapGet("/audit", async (
            int? limit, ITenantContextAccessor tenant, IIdentityResolver identity,
            IAuditTrailReader audit, CancellationToken ct) =>
        {
            var admin = await ResolveTenantAdminAsync(tenant, identity, ct);
            return admin.User is null
                ? admin.Error!
                : Results.Ok(await audit.ListAsync(tenant.Current.TenantId, limit ?? 100, ct));
        });

        group.MapPost("/rooms", async (
            CreateSaasRoomRequest request,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IDeploymentRepository deployments,
            IRoomRepository rooms,
            IAuditTrail audit,
            CancellationToken ct) =>
        {
            var admin = await ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            ValidateRoom(request.DisplayName, request.Description);
            var deployment = (await deployments.ListAsync(tenant.Current.TenantId, ct))
                .FirstOrDefault(value => value.Status is DeploymentStatus.Active)
                ?? throw new InvalidOperationException("The tenant has no active deployment.");
            var roomCode = Slugify(request.DisplayName);
            var existing = await rooms.ListAsync(tenant.Current.TenantId, ct);
            var suffix = 2;
            var candidate = roomCode;
            while (existing.Any(room => string.Equals(room.RoomCode, candidate, StringComparison.OrdinalIgnoreCase)))
                candidate = $"{roomCode}-{suffix++}";
            var saved = await rooms.SaveAsync(new SaveRoomCommand(
                null, tenant.Current.TenantId, deployment.DeploymentId, candidate,
                request.DisplayName.Trim(), NormalizeDescription(request.Description),
                RoomDataIsolationMode.SharedDatabase, null, null, null, null, null, RoomStatus.Active), ct);
            await AuditAsync(audit, tenant.Current.TenantId, admin.User.UserId, AuditAction.RoomCreated,
                "Room", saved.RoomId.ToString(), new Dictionary<string, string> { ["roomCode"] = saved.RoomCode }, ct);
            return Results.Created($"/admin/saas/rooms/{saved.RoomId}", saved);
        });

        group.MapPut("/rooms/{roomId:guid}", async (
            Guid roomId, UpdateSaasRoomRequest request,
            ITenantContextAccessor tenant, IIdentityResolver identity, IRoomRepository rooms,
            IAuditTrail audit, CancellationToken ct) =>
        {
            var admin = await ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            ValidateRoom(request.DisplayName, request.Description);
            var current = await rooms.FindAsync(tenant.Current.TenantId, roomId, ct);
            if (current is null) return Results.NotFound();
            var saved = await rooms.SaveAsync(new SaveRoomCommand(
                current.RoomId, current.TenantId, current.DeploymentId, current.RoomCode,
                request.DisplayName.Trim(), NormalizeDescription(request.Description),
                current.DataIsolationMode, current.DatabaseProvider, current.DatabaseHost,
                current.DatabasePort, current.DatabaseName, current.ConnectionSecretReference,
                current.Status), ct);
            await AuditAsync(audit, tenant.Current.TenantId, admin.User.UserId, AuditAction.RoomUpdated,
                "Room", roomId.ToString(), new Dictionary<string, string>
                {
                    ["roomCode"] = saved.RoomCode,
                    ["displayName"] = saved.DisplayName
                }, ct);
            return Results.Ok(saved);
        });

        group.MapPut("/rooms/{roomId:guid}/status", async (
            Guid roomId, ChangeSaasRoomStatusRequest request,
            ITenantContextAccessor tenant, IIdentityResolver identity, IRoomRepository rooms,
            IAuditTrail audit, CancellationToken ct) =>
        {
            var admin = await ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            if (request.Status is not (RoomStatus.Active or RoomStatus.Archived))
                throw new ArgumentException("SaaS rooms can only be active or archived.");
            var current = await rooms.FindAsync(tenant.Current.TenantId, roomId, ct);
            if (current is null) return Results.NotFound();
            var saved = await rooms.SaveAsync(new SaveRoomCommand(
                current.RoomId, current.TenantId, current.DeploymentId, current.RoomCode,
                current.DisplayName, current.Description, current.DataIsolationMode, current.DatabaseProvider,
                current.DatabaseHost, current.DatabasePort, current.DatabaseName,
                current.ConnectionSecretReference, request.Status), ct);
            await AuditAsync(audit, tenant.Current.TenantId, admin.User.UserId,
                request.Status is RoomStatus.Archived ? AuditAction.RoomArchived : AuditAction.RoomRestored,
                "Room", roomId.ToString(), new Dictionary<string, string> { ["status"] = request.Status.ToString() }, ct);
            return Results.Ok(saved);
        });

        group.MapPost("/invitations", async (
            CreateSaasInvitationRequest request,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            ISaasAdministrationRepository repository,
            ITenantRepository tenants,
            IEmailNotificationQueue emailQueue,
            IAuditTrail audit,
            ISystemClock clock,
            CancellationToken ct) =>
        {
            var admin = await ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            ValidateEmail(request.Email);
            var storedTenant = await tenants.FindByIdAsync(tenant.Current.TenantId, ct)
                ?? throw new InvalidOperationException("The tenant does not exist.");
            var now = clock.UtcNow;
            var created = await repository.CreateInvitationAsync(
                new CreateSaasInvitationCommand(
                    tenant.Current.TenantId,
                    request.Email,
                    request.DisplayName,
                    request.ContentRole,
                    request.IsTenantAdministrator,
                    request.RoomAccessScope,
                    request.RoomIds?.ToHashSet() ?? [],
                    admin.User.CanonicalUserId!.Value,
                    now.AddDays(7)),
                now,
                ct);
            var invitation = created.Invitation;

            var notificationId = Guid.NewGuid();
            var webBaseUrl = configuration["Saas:WebBaseUrl"]?.TrimEnd('/')
                ?? throw new InvalidOperationException("Saas:WebBaseUrl is required.");
            await emailQueue.EnqueueAsync(
                new QueueEmailNotificationCommand(
                    notificationId,
                    tenant.Current.TenantId,
                    null,
                    admin.User.UserId,
                    $"saas-invitation-{invitation.InvitationId}",
                    null,
                    [invitation.Email],
                    [],
                    [],
                    $"Join {storedTenant.DisplayName} in Contentverse",
                    BuildInvitationEmail(
                        invitation.DisplayName,
                        storedTenant.DisplayName,
                        $"{webBaseUrl}/invite/{created.AcceptanceToken}"),
                    EmailBodyFormat.Html,
                    5,
                    now),
                ct);

            await AuditAsync(
                audit,
                tenant.Current.TenantId,
                admin.User.UserId,
                AuditAction.SaasMemberInvited,
                "SaasInvitation",
                invitation.InvitationId.ToString(),
                new Dictionary<string, string>
                {
                    ["contentRole"] = invitation.ContentRole?.ToString() ?? "None",
                    ["tenantAdministrator"] = invitation.IsTenantAdministrator.ToString(),
                    ["notificationId"] = notificationId.ToString()
                },
                ct);
            return Results.Created(
                $"/admin/saas/invitations/{invitation.InvitationId}",
                invitation);
        });

        group.MapDelete("/invitations/{invitationId:guid}", async (
            Guid invitationId,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            ISaasAdministrationRepository repository,
            IAuditTrail audit,
            ISystemClock clock,
            CancellationToken ct) =>
        {
            var admin = await ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            var invitation = await repository.RevokeInvitationAsync(
                tenant.Current.TenantId,
                invitationId,
                admin.User.CanonicalUserId!.Value,
                clock.UtcNow,
                ct);
            if (invitation is null) return Results.NotFound();
            await AuditAsync(
                audit,
                tenant.Current.TenantId,
                admin.User.UserId,
                AuditAction.SaasInvitationRevoked,
                "SaasInvitation",
                invitationId.ToString(),
                new Dictionary<string, string>(),
                ct);
            return Results.Ok(invitation);
        });

        group.MapPut("/members/{userId:guid}", async (
            Guid userId,
            UpdateSaasMemberRequest request,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            ISaasAdministrationRepository repository,
            IAuditTrail audit,
            ISystemClock clock,
            CancellationToken ct) =>
        {
            var admin = await ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            SaasMemberRecord member;
            try
            {
                member = await repository.UpdateMemberAsync(
                    new UpdateSaasMemberCommand(
                        tenant.Current.TenantId,
                        userId,
                        request.ContentRole,
                        request.IsTenantAdministrator,
                        request.RoomAccessScope,
                        request.RoomIds?.ToHashSet() ?? [],
                        request.Status,
                        request.ExpectedVersion,
                        admin.User.CanonicalUserId!.Value),
                    clock.UtcNow,
                    ct);
            }
            catch (KeyNotFoundException)
            {
                return Results.NotFound();
            }

            await AuditAsync(
                audit,
                tenant.Current.TenantId,
                admin.User.UserId,
                AuditAction.SaasMemberChanged,
                "SaasMembership",
                userId.ToString(),
                new Dictionary<string, string>
                {
                    ["contentRole"] = member.ContentRole?.ToString() ?? "None",
                    ["tenantAdministrator"] = member.IsTenantAdministrator.ToString(),
                    ["status"] = member.Status.ToString(),
                    ["version"] = member.Version.ToString()
                },
                ct);
            return Results.Ok(member);
        });
    }

    internal static async ValueTask<(ApplicationUser? User, IResult? Error)> ResolveTenantAdminAsync(
        ITenantContextAccessor tenant,
        IIdentityResolver identity,
        CancellationToken cancellationToken)
    {
        var resolved = await identity.ResolveCurrentUserAsync(tenant.Current, cancellationToken);
        if (!resolved.IsAuthenticated || resolved.User is null)
        {
            return (null, Results.Unauthorized());
        }
        if (!resolved.User.IsActive)
        {
            return (null, Results.Json(
                new { error = "UserInactive", message = "The SaaS membership is not active." },
                statusCode: StatusCodes.Status403Forbidden));
        }
        if (!resolved.User.CanAdministerTenant())
        {
            return (null, Results.Json(
                new { error = "TenantAdministratorRequired", message = "Tenant-administrator access is required." },
                statusCode: StatusCodes.Status403Forbidden));
        }
        if (resolved.User.CanonicalUserId is null)
        {
            return (null, Results.Json(
                new { error = "CanonicalIdentityRequired", message = "Canonical identity is required." },
                statusCode: StatusCodes.Status503ServiceUnavailable));
        }
        return (resolved.User, null);
    }

    private static void ValidateEmail(string email)
    {
        if (string.IsNullOrWhiteSpace(email)) throw new ArgumentException("Email is required.");
        try
        {
            var parsed = new MailAddress(email.Trim());
            if (!string.Equals(parsed.Address, email.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("A single valid email address is required.");
            }
        }
        catch (FormatException)
        {
            throw new ArgumentException("A valid email address is required.");
        }
    }

    private static string BuildInvitationEmail(
        string? displayName,
        string tenantName,
        string acceptanceUrl)
    {
        var greeting = string.IsNullOrWhiteSpace(displayName)
            ? "Hello"
            : $"Hello {WebUtility.HtmlEncode(displayName.Trim())}";
        return $"""
            <p>{greeting},</p>
            <p>You have been invited to {WebUtility.HtmlEncode(tenantName)} in Contentverse.</p>
            <p><a href="{WebUtility.HtmlEncode(acceptanceUrl)}">Accept invitation</a> and sign in with this verified email address.</p>
            <p>This invitation expires in 7 days.</p>
            """;
    }

    private static ValueTask AuditAsync(
        IAuditTrail audit,
        string tenantId,
        string userId,
        string action,
        string entityType,
        string entityId,
        IReadOnlyDictionary<string, string> metadata,
        CancellationToken cancellationToken) =>
        audit.AppendAsync(
            new AuditEvent(
                Guid.NewGuid(),
                tenantId,
                userId,
                action,
                entityType,
                entityId,
                true,
                null,
                metadata,
                DateTimeOffset.UtcNow),
            cancellationToken);

    internal sealed record CreateSaasInvitationRequest(
        string Email,
        string? DisplayName,
        SaasContentRole? ContentRole,
        bool IsTenantAdministrator,
        SaasRoomAccessScope RoomAccessScope,
        IReadOnlyList<Guid>? RoomIds);

    internal sealed record UpdateSaasMemberRequest(
        SaasContentRole? ContentRole,
        bool IsTenantAdministrator,
        SaasRoomAccessScope RoomAccessScope,
        IReadOnlyList<Guid>? RoomIds,
        SaasMembershipStatus Status,
        long ExpectedVersion);

    internal sealed record CreateSaasRoomRequest(string DisplayName, string? Description);
    internal sealed record UpdateSaasRoomRequest(string DisplayName, string? Description);
    internal sealed record ChangeSaasRoomStatusRequest(RoomStatus Status);

    private static void ValidateRoom(string displayName, string? description)
    {
        if (string.IsNullOrWhiteSpace(displayName) || displayName.Trim().Length < 2)
            throw new ArgumentException("Room name must contain at least two characters.");
        if (displayName.Trim().Length > 200)
            throw new ArgumentException("Room name cannot exceed 200 characters.");
        if (description?.Trim().Length > 500)
            throw new ArgumentException("Room description cannot exceed 500 characters.");
    }

    private static string? NormalizeDescription(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string Slugify(string value)
    {
        var slug = new string(value.Trim().ToLowerInvariant()
            .Select(character => char.IsLetterOrDigit(character) ? character : '-').ToArray());
        while (slug.Contains("--", StringComparison.Ordinal)) slug = slug.Replace("--", "-", StringComparison.Ordinal);
        slug = slug.Trim('-');
        return string.IsNullOrWhiteSpace(slug) ? $"room-{Guid.NewGuid():N}"[..13] : slug[..Math.Min(slug.Length, 80)];
    }
}
