using System.Security.Claims;
using Contentverse.Api.Infrastructure;
using Contentverse.Modules.Audit;
using Contentverse.Modules.Identity;
using Contentverse.Modules.Licensing;
using Contentverse.Modules.Tenancy;
using Contentverse.Platform.Deployment;
using Contentverse.Platform.Time;

namespace Contentverse.Api;

internal static class SaasOnboardingEndpoints
{
    public static void MapSaasOnboardingEndpoints(
        this WebApplication app,
        IConfiguration configuration)
    {
        app.MapGet("/api/saas/invitations/{token}", async (
            string token,
            ISaasAdministrationRepository repository,
            ISystemClock clock,
            CancellationToken ct) =>
        {
            var invitation = await repository.FindInvitationAsync(token, clock.UtcNow, ct);
            return invitation is null ? Results.NotFound() : Results.Ok(invitation);
        });

        app.MapPost("/api/saas/invitations/{token}/accept", async (
            string token,
            ClaimsPrincipal principal,
            IIdentityResolver identity,
            ISaasAdministrationRepository invitations,
            ISaasOrganizationRepository organizations,
            IAuditTrail audit,
            ISystemClock clock,
            CancellationToken ct) =>
        {
            var preview = await invitations.FindInvitationAsync(token, clock.UtcNow, ct);
            if (preview is null) return Results.NotFound();
            if (preview.Status is not SaasInvitationStatus.Pending)
            {
                return Results.Conflict(new
                {
                    error = "InvitationNotPending",
                    message = "This invitation is no longer available."
                });
            }

            var tenant = new TenantContext(
                preview.TenantId, preview.TenantName, DeploymentMode.Saas);
            var resolved = await identity.ResolveCurrentUserAsync(tenant, ct);
            if (!resolved.IsAuthenticated || resolved.User is null) return Results.Unauthorized();
            if (!resolved.User.EmailVerified)
            {
                return Results.Json(
                    new
                    {
                        error = "VerifiedEmailRequired",
                        message = "Verify your email address before accepting this invitation."
                    },
                    statusCode: StatusCodes.Status403Forbidden);
            }
            if (resolved.User.CanonicalUserId is not Guid userId)
            {
                return Results.Json(
                    new
                    {
                        error = "CanonicalIdentityRequired",
                        message = "The Contentverse identity could not be created."
                    },
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            }

            var member = await invitations.AcceptInvitationAsync(
                token, userId, resolved.User.Email, clock.UtcNow, ct);
            await audit.AppendAsync(
                new AuditEvent(
                    Guid.NewGuid(),
                    preview.TenantId,
                    userId.ToString(),
                    "saas.invitation.accepted",
                    "SaasInvitation",
                    preview.InvitationId.ToString(),
                    true,
                    null,
                    new Dictionary<string, string>
                    {
                        ["contentRole"] = member.ContentRole?.ToString() ?? "None",
                        ["tenantAdministrator"] = member.IsTenantAdministrator.ToString()
                    },
                    clock.UtcNow),
                ct);

            var external = ReadPrincipal(principal, configuration);
            var memberships = await organizations.ListForExternalIdentityAsync(
                external.ProviderId, external.Subject, ct);
            return Results.Ok(memberships.Single(value =>
                string.Equals(value.TenantId, preview.TenantId, StringComparison.Ordinal)));
        }).RequireAuthorizationIfKeycloak(configuration);

        app.MapGet("/api/saas/organizations", async (
            ClaimsPrincipal principal,
            ISaasOrganizationRepository repository,
            CancellationToken ct) =>
        {
            var external = ReadPrincipal(principal, configuration);
            return Results.Ok(await repository.ListForExternalIdentityAsync(
                external.ProviderId, external.Subject, ct));
        }).RequireAuthorizationIfKeycloak(configuration);

        app.MapGet("/api/saas/organizations/{tenantId}", async (
            string tenantId,
            ClaimsPrincipal principal,
            ISaasOrganizationRepository repository,
            CancellationToken ct) =>
        {
            var external = ReadPrincipal(principal, configuration);
            var organization = await repository.FindForExternalIdentityAsync(
                external.ProviderId, external.Subject, tenantId, ct);
            return organization is null ? Results.NotFound() : Results.Ok(organization);
        }).RequireAuthorizationIfKeycloak(configuration);

        app.MapPost("/api/saas/organizations", async (
            CreateSaasOrganizationRequest request,
            ClaimsPrincipal principal,
            ISaasOrganizationRepository organizations,
            ISaasTenantProvisioner provisioner,
            IIdentityResolver identity,
            IAuditTrail audit,
            ISystemClock clock,
            CancellationToken ct) =>
        {
            var external = ReadPrincipal(principal, configuration);
            ValidateOrganizationName(request.OrganizationName);
            var tenantId = $"org-{Guid.NewGuid():N}";
            var featureCodes = configuration
                .GetSection("Saas:DefaultFeatureCodes")
                .Get<string[]>()
                ?.Where(value => !string.IsNullOrWhiteSpace(value))
                .ToHashSet(StringComparer.Ordinal)
                ?? new HashSet<string>(["repository.documents"], StringComparer.Ordinal);
            var command = new ProvisionSaasTenantCommand(
                tenantId,
                request.OrganizationName.Trim(),
                configuration["Saas:DefaultPlanCode"] ?? "contentverse-saas",
                configuration["Saas:DefaultPlanName"] ?? "Contentverse SaaS",
                0,
                featureCodes,
                external.Email,
                external.DisplayName,
                null,
                external.ProviderId,
                configuration["Identity:Keycloak:Authority"]
                    ?? throw new InvalidOperationException("SaaS Keycloak authority is required."),
                configuration["Saas:IdentityClientId"] ?? "contentverse-web",
                false)
            {
                SubscriptionStatus = SaasSubscriptionStatus.Setup
            };

            var result = await provisioner.ProvisionAsync(command, clock.UtcNow, ct);
            var resolved = await identity.ResolveCurrentUserAsync(
                new TenantContext(result.TenantId, result.TenantName, DeploymentMode.Saas),
                ct);
            if (resolved.User?.CanonicalUserId is null)
            {
                throw new InvalidOperationException("Direct-signup identity could not be linked.");
            }
            await organizations.RegisterDirectSignupAsync(
                external.ProviderId, external.Subject, result.TenantId, clock.UtcNow, ct);
            await audit.AppendAsync(
                new AuditEvent(
                    Guid.NewGuid(), result.TenantId, resolved.User.UserId,
                    AuditAction.SaasOrganizationCreated, "Tenant", result.TenantId,
                    true, null,
                    new Dictionary<string, string>
                    {
                        ["organizationName"] = result.TenantName,
                        ["source"] = "direct-signup"
                    },
                    clock.UtcNow),
                ct);
            var created = (await organizations.ListForExternalIdentityAsync(
                external.ProviderId, external.Subject, ct))
                .Single(value => value.TenantId == result.TenantId);
            return Results.Created($"/api/saas/organizations/{result.TenantId}", created);
        }).RequireAuthorizationIfKeycloak(configuration);

        app.MapPut("/api/saas/organizations/{tenantId}", async (
            string tenantId,
            UpdateSaasOrganizationRequest request,
            ClaimsPrincipal principal,
            ISaasOrganizationRepository organizations,
            IAuditTrail audit,
            ISystemClock clock,
            CancellationToken ct) =>
        {
            ValidateOrganizationName(request.OrganizationName);
            var external = ReadPrincipal(principal, configuration);
            var organization = await organizations.FindForExternalIdentityAsync(
                external.ProviderId, external.Subject, tenantId, ct);
            if (organization is null) return Results.NotFound();
            if (!organization.IsTenantAdministrator)
                return Results.Forbid();
            if (organization.OrganizationStatus is not TenantStatus.Active)
                return Results.Conflict(new { error = "OrganizationClosing", message = "Restore the organization before renaming it." });

            var displayName = request.OrganizationName.Trim();
            await organizations.RenameAsync(tenantId, displayName, clock.UtcNow, ct);
            await audit.AppendAsync(
                new AuditEvent(
                    Guid.NewGuid(), tenantId, organization.CurrentUserId.ToString(),
                    AuditAction.SaasOrganizationRenamed, "Tenant", tenantId, true, null,
                    new Dictionary<string, string>
                    {
                        ["previousName"] = organization.TenantName,
                        ["organizationName"] = displayName
                    },
                    clock.UtcNow),
                ct);
            return Results.Ok(await organizations.FindForExternalIdentityAsync(
                external.ProviderId, external.Subject, tenantId, ct));
        }).RequireAuthorizationIfKeycloak(configuration);

        app.MapPost("/api/saas/organizations/{tenantId}/close", async (
            string tenantId,
            CloseSaasOrganizationRequest request,
            ClaimsPrincipal principal,
            ISaasOrganizationRepository organizations,
            IAuditTrail audit,
            ISystemClock clock,
            CancellationToken ct) =>
        {
            var external = ReadPrincipal(principal, configuration);
            var organization = await organizations.FindForExternalIdentityAsync(
                external.ProviderId, external.Subject, tenantId, ct);
            if (organization is null) return Results.NotFound();
            if (!organization.IsTenantOwner) return Results.Forbid();
            if (string.IsNullOrWhiteSpace(request.OrganizationName)
                || !string.Equals(request.OrganizationName.Trim(), organization.TenantName, StringComparison.Ordinal))
            {
                return Results.BadRequest(new
                {
                    error = "OrganizationNameConfirmationMismatch",
                    message = "Enter the organization name exactly as shown."
                });
            }
            if (organization.SubscriptionStatus is not (SaasSubscriptionStatus.Setup or SaasSubscriptionStatus.Cancelled))
            {
                return Results.Conflict(new
                {
                    error = "ActiveSubscriptionMustBeCancelled",
                    message = "Cancel the active subscription and wait for it to end before closing this organization."
                });
            }

            var requestedAt = clock.UtcNow;
            var retentionDays = Math.Clamp(
                configuration.GetValue<int?>("Saas:OrganizationClosureRetentionDays") ?? 30,
                1,
                365);
            var scheduledAt = requestedAt.AddDays(retentionDays);
            await organizations.RequestClosureAsync(
                tenantId, organization.CurrentUserId, requestedAt, scheduledAt, ct);
            await audit.AppendAsync(
                new AuditEvent(
                    Guid.NewGuid(), tenantId, organization.CurrentUserId.ToString(),
                    AuditAction.SaasOrganizationClosureRequested, "Tenant", tenantId,
                    true, null,
                    new Dictionary<string, string>
                    {
                        ["scheduledDeletionAt"] = scheduledAt.ToString("O"),
                        ["retentionDays"] = retentionDays.ToString()
                    },
                    requestedAt),
                ct);
            return Results.Ok(await organizations.FindForExternalIdentityAsync(
                external.ProviderId, external.Subject, tenantId, ct));
        }).RequireAuthorizationIfKeycloak(configuration);

        app.MapPost("/api/saas/organizations/{tenantId}/restore", async (
            string tenantId,
            ClaimsPrincipal principal,
            ISaasOrganizationRepository organizations,
            IAuditTrail audit,
            ISystemClock clock,
            CancellationToken ct) =>
        {
            var external = ReadPrincipal(principal, configuration);
            var organization = await organizations.FindForExternalIdentityAsync(
                external.ProviderId, external.Subject, tenantId, ct);
            if (organization is null) return Results.NotFound();
            if (!organization.IsTenantOwner) return Results.Forbid();
            if (organization.OrganizationStatus is not TenantStatus.PendingDeletion)
                return Results.Conflict(new { error = "OrganizationNotClosing", message = "This organization is not scheduled for deletion." });

            await organizations.RestoreAsync(tenantId, clock.UtcNow, ct);
            await audit.AppendAsync(
                new AuditEvent(
                    Guid.NewGuid(), tenantId, organization.CurrentUserId.ToString(),
                    AuditAction.SaasOrganizationRestored, "Tenant", tenantId,
                    true, null, new Dictionary<string, string>(), clock.UtcNow),
                ct);
            return Results.Ok(await organizations.FindForExternalIdentityAsync(
                external.ProviderId, external.Subject, tenantId, ct));
        }).RequireAuthorizationIfKeycloak(configuration);
    }

    private static ExternalPrincipal ReadPrincipal(
        ClaimsPrincipal principal,
        IConfiguration configuration)
    {
        if (principal.Identity?.IsAuthenticated != true)
        {
            throw new UnauthorizedAccessException("Authentication is required.");
        }
        var subject = FindClaim(principal, "sub", ClaimTypes.NameIdentifier)
            ?? throw new InvalidOperationException("Authenticated subject is required.");
        var email = FindClaim(principal, "email", ClaimTypes.Email)
            ?? throw new InvalidOperationException("Authenticated email is required.");
        var verified = bool.TryParse(FindClaim(principal, "email_verified"), out var value) && value;
        if (!verified) throw new IdentityEmailVerificationRequiredException();
        var displayName = FindClaim(principal, "name", "preferred_username", ClaimTypes.Name)
            ?? email;
        return new ExternalPrincipal(
            configuration["Identity:Keycloak:ProviderId"] ?? "keycloak",
            subject,
            email.Trim().ToLowerInvariant(),
            displayName.Trim());
    }

    private static string? FindClaim(ClaimsPrincipal principal, params string[] types)
    {
        foreach (var type in types)
        {
            var value = principal.FindFirst(type)?.Value;
            if (!string.IsNullOrWhiteSpace(value)) return value;
        }
        return null;
    }

    private static void ValidateOrganizationName(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Trim().Length > 200)
        {
            throw new ArgumentException(
                "Organization name is required and cannot exceed 200 characters.");
        }
    }

    private sealed record ExternalPrincipal(
        string ProviderId,
        string Subject,
        string Email,
        string DisplayName);

    internal sealed record CreateSaasOrganizationRequest(string OrganizationName);
    internal sealed record UpdateSaasOrganizationRequest(string OrganizationName);
    internal sealed record CloseSaasOrganizationRequest(string OrganizationName);
}
