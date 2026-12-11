using Contentverse.Api.Infrastructure;
using Contentverse.Modules.Audit;
using Contentverse.Modules.Configuration;
using Contentverse.Modules.Identity;
using Contentverse.Modules.Notifications;
using Contentverse.Modules.Repository;
using Contentverse.Modules.Tenancy;
using Contentverse.Platform.Time;
using System.Text;

namespace Contentverse.Api;

internal static class RepositoryPermissionEndpoints
{
    public static void MapRepositoryPermissionEndpoints(this WebApplication app, IConfiguration configuration)
    {
        var admin = app.MapGroup("/api/admin/repository-permissions")
            .RequireAuthorizationIfKeycloak(configuration);

        admin.MapGet("/definitions", async (
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IRepositoryPermissionRepository repository, CancellationToken ct) =>
            await ResolveAdministratorAsync(tenant, identity, ct) is null
                ? AccessDenied()
                : Results.Ok(await repository.ListPermissionDefinitionsAsync(ct)));

        admin.MapGet("/roles", async (
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IRepositoryPermissionRepository repository, CancellationToken ct) =>
            await ResolveAdministratorAsync(tenant, identity, ct) is null
                ? AccessDenied()
                : Results.Ok(await repository.ListRolesAsync(tenant.Current.TenantId, ct)));

        admin.MapPut("/roles/{roleCode}", async (
            string roleCode, SaveRepositoryRoleRequest request,
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IRepositoryPermissionRepository repository, IAuditTrail audit, ISystemClock clock,
            CancellationToken ct) =>
        {
            var user = await ResolveAdministratorAsync(tenant, identity, ct);
            if (user is null) return AccessDenied();
            try
            {
                var saved = await repository.SaveRoleAsync(new(
                    tenant.Current.TenantId, roleCode, request.DisplayName, request.Description,
                    request.IsActive, request.Permissions ?? [], request.ExpectedVersion, user.UserId), ct);
                await AuditAsync(audit, clock, tenant.Current.TenantId, user.UserId,
                    AuditAction.RepositoryRoleSaved, "RepositoryRole", saved.RepositoryRoleId,
                    new Dictionary<string, string>
                    {
                        ["roleCode"] = saved.RoleCode, ["displayName"] = saved.DisplayName,
                        ["change"] = request.ExpectedVersion is null ? "Created" : "Updated",
                        ["permissions"] = string.Join(", ", saved.Permissions),
                        ["permissionCount"] = saved.Permissions.Count.ToString()
                    }, ct);
                return Results.Ok(saved);
            }
            catch (RepositoryPermissionConcurrencyException exception) { return Results.Conflict(new { error = "RepositoryRoleChanged", message = exception.Message }); }
            catch (ArgumentException exception) { return Results.BadRequest(new { error = "InvalidRepositoryRole", message = exception.Message }); }
            catch (InvalidOperationException exception) { return Results.Conflict(new { error = "RepositoryRoleLimit", message = exception.Message }); }
        });

        admin.MapGet("/groups", async (
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IRepositoryPermissionRepository repository, CancellationToken ct) =>
            await ResolveAdministratorAsync(tenant, identity, ct) is null
                ? AccessDenied()
                : Results.Ok(await repository.ListGroupsAsync(tenant.Current.TenantId, ct)));

        admin.MapPost("/groups", async (
            SaveRepositoryGroupRequest request, ITenantContextAccessor tenant, IIdentityResolver identity,
            IRepositoryPermissionRepository repository, IAuditTrail audit, ISystemClock clock,
            CancellationToken ct) => await SaveGroupAsync(null, request, tenant, identity, repository, audit, clock, ct));

        admin.MapPut("/groups/{groupId:guid}", async (
            Guid groupId, SaveRepositoryGroupRequest request, ITenantContextAccessor tenant, IIdentityResolver identity,
            IRepositoryPermissionRepository repository, IAuditTrail audit, ISystemClock clock,
            CancellationToken ct) => await SaveGroupAsync(groupId, request, tenant, identity, repository, audit, clock, ct));

        admin.MapGet("/principals", async (
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IRepositoryPermissionRepository repository, CancellationToken ct) =>
            await ResolveAdministratorAsync(tenant, identity, ct) is null
                ? AccessDenied()
                : Results.Ok(await repository.ListPrincipalsAsync(tenant.Current.TenantId, ct)));

        admin.MapGet("/rooms", async (
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IRoomRepository rooms, CancellationToken ct) =>
            await ResolveAdministratorAsync(tenant, identity, ct) is null
                ? AccessDenied()
                : Results.Ok((await rooms.ListAsync(tenant.Current.TenantId, ct))
                    .Where(value => value.Status == RoomStatus.Active)
                    .OrderBy(value => value.DisplayName, StringComparer.OrdinalIgnoreCase)));

        admin.MapGet("/room-access", async (
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IRepositoryPermissionRepository repository, CancellationToken ct) =>
            await ResolveAdministratorAsync(tenant, identity, ct) is null
                ? AccessDenied()
                : Results.Ok(await repository.ListRoomAccessOverviewAsync(tenant.Current.TenantId, ct)));

        admin.MapGet("/rollout-readiness", async (
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IRepositoryPermissionRepository repository, CancellationToken ct) =>
            await ResolveAdministratorAsync(tenant, identity, ct) is null
                ? AccessDenied()
                : Results.Ok(await repository.GetAuthorizationReadinessAsync(tenant.Current.TenantId, ct)));

        admin.MapGet("/check-access", async (
            Guid userId, Guid roomId, Guid? folderId,
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IRepositoryPermissionRepository repository, CancellationToken ct) =>
        {
            if (await ResolveAdministratorAsync(tenant, identity, ct) is null) return AccessDenied();
            var report = await repository.ExplainUserAccessAsync(
                tenant.Current.TenantId, userId, roomId, folderId, ct);
            return report is null
                ? Results.NotFound(new { error = "RepositoryUserOrLocationNotFound" })
                : Results.Ok(report);
        });

        admin.MapPost("/simulate-access", async (
            SimulateRepositoryAccessRequest request,
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IRepositoryPermissionRepository repository, IAuditTrail audit, ISystemClock clock,
            CancellationToken ct) =>
        {
            var administrator = await ResolveAdministratorAsync(tenant, identity, ct);
            if (administrator is null) return AccessDenied();
            try
            {
                var result = await repository.SimulateUserAccessAsync(new(
                    tenant.Current.TenantId, request.UserId, request.RoomId, request.FolderId,
                    request.Effect, request.RepositoryRoleId, request.SimulateInactive), ct);
                if (result is null)
                    return Results.NotFound(new { error = "RepositoryUserOrLocationNotFound" });
                await AuditAsync(audit, clock, tenant.Current.TenantId, administrator.UserId,
                    AuditAction.RepositoryPermissionSimulated, "RepositoryPermissionSimulation", Guid.NewGuid(),
                    new Dictionary<string, string>
                    {
                        ["displayName"] = result.Current.UserDisplayName,
                        ["resourceName"] = result.Current.ResourceName,
                        ["scenario"] = result.Scenario,
                        ["allowedBefore"] = result.AllowedBefore.ToString(),
                        ["allowedAfter"] = result.AllowedAfter.ToString(),
                        ["persisted"] = result.IsPersisted.ToString()
                    }, ct);
                return Results.Ok(result);
            }
            catch (ArgumentException exception)
            {
                return Results.BadRequest(new { error = "InvalidRepositoryAccessSimulation", message = exception.Message });
            }
        });

        admin.MapGet("/folders", async (
            Guid roomId, ITenantContextAccessor tenant, IIdentityResolver identity,
            IRepositoryWorkspaceRepository workspace, CancellationToken ct) =>
            await ResolveAdministratorAsync(tenant, identity, ct) is null
                ? AccessDenied()
                : Results.Ok(await workspace.ListFolderOptionsAsync(
                    tenant.Current.TenantId, roomId, ct)));

        admin.MapGet("/certifications", async (
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IRepositoryAccessCertificationRepository certifications, CancellationToken ct) =>
            await ResolveAdministratorAsync(tenant, identity, ct) is null
                ? AccessDenied()
                : Results.Ok(await certifications.ListAsync(tenant.Current.TenantId, ct)));

        admin.MapGet("/certification-templates", async (
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IRepositoryAccessCertificationRepository certifications, CancellationToken ct) =>
            await ResolveAdministratorAsync(tenant, identity, ct) is null
                ? AccessDenied()
                : Results.Ok(await certifications.ListTemplatesAsync(tenant.Current.TenantId, ct)));

        admin.MapGet("/risks", async (
            string? status, string? severity, string? category,
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IRepositoryAccessRiskRepository risks, CancellationToken ct) =>
            await ResolveAdministratorAsync(tenant, identity, ct) is null
                ? AccessDenied()
                : Results.Ok(await risks.ListAsync(tenant.Current.TenantId, status, severity, category, ct)));

        admin.MapPost("/risks/scan", async (
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IRepositoryAccessRiskRepository risks, IAuditTrail audit, ISystemClock clock, CancellationToken ct) =>
        {
            var administrator = await ResolveAdministratorAsync(tenant, identity, ct);
            if (administrator is null) return AccessDenied();
            var result = await risks.ScanAsync(tenant.Current.TenantId, ct);
            await AuditAsync(audit, clock, tenant.Current.TenantId, administrator.UserId,
                AuditAction.RepositoryAccessRiskScanned, "RepositoryAccessRiskScan", Guid.NewGuid(),
                new Dictionary<string, string>
                {
                    ["displayName"] = "Repository access risk scan", ["detectedCount"] = result.DetectedCount.ToString(),
                    ["openCount"] = result.OpenCount.ToString(), ["acknowledgedCount"] = result.AcknowledgedCount.ToString()
                }, ct);
            return Results.Ok(result);
        });

        admin.MapPut("/risks/{findingId:guid}/status", async (
            Guid findingId, SetRepositoryAccessRiskStatusRequest request,
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IRepositoryAccessRiskRepository risks, IAuditTrail audit, ISystemClock clock, CancellationToken ct) =>
        {
            var administrator = await ResolveAdministratorAsync(tenant, identity, ct);
            if (administrator is null) return AccessDenied();
            try
            {
                var saved = await risks.SetStatusAsync(tenant.Current.TenantId, findingId, request.Status,
                    request.ExpectedVersion, administrator.UserId, ct);
                if (saved is null) return Results.Conflict(new { error = "AccessRiskChanged", message = "The finding changed or was automatically resolved. Refresh and try again." });
                await AuditAsync(audit, clock, tenant.Current.TenantId, administrator.UserId,
                    AuditAction.RepositoryAccessRiskTriaged, "RepositoryAccessRisk", findingId,
                    new Dictionary<string, string>
                    {
                        ["displayName"] = saved.Title, ["resourceName"] = saved.ResourceName ?? "Tenant",
                        ["severity"] = saved.Severity, ["category"] = saved.Category, ["status"] = saved.Status
                    }, ct);
                return Results.Ok(saved);
            }
            catch (ArgumentException exception) { return Results.BadRequest(new { error = "InvalidAccessRiskStatus", message = exception.Message }); }
        });

        admin.MapPost("/risks/{findingId:guid}/remediate", async (
            Guid findingId, RemediateRepositoryAccessRiskRequest request,
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IRepositoryAccessRiskRepository risks, IRepositoryAccessCertificationRepository certifications,
            IAuditTrail audit, ISystemClock clock, CancellationToken ct) =>
        {
            var administrator = await ResolveAdministratorAsync(tenant, identity, ct);
            if (administrator?.CanonicalUserId is not Guid) return AccessDenied();
            var finding = (await risks.ListAsync(tenant.Current.TenantId, cancellationToken: ct))
                .FirstOrDefault(value => value.FindingId == findingId);
            if (finding is null) return Results.NotFound(new { error = "AccessRiskNotFound" });
            RepositoryAccessCertificationCampaign? campaign = null;
            try
            {
                if (request.Action == "StartCertification")
                {
                    if (finding.RoomId is not Guid roomId)
                        return Results.BadRequest(new { error = "RiskLocationUnavailable", message = "This finding does not have a repository location." });
                    var startsAt = clock.UtcNow;
                    campaign = await certifications.CreateAsync(new(
                        tenant.Current.TenantId, $"Focused review · {finding.SubjectName ?? finding.Title}",
                        roomId, finding.FolderId, startsAt, startsAt.AddDays(14), administrator.UserId), ct);
                }
                var remediated = await risks.RemediateAsync(
                    tenant.Current.TenantId, findingId, request.Action, request.GroupId,
                    request.ExpectedVersion, administrator.UserId, ct);
                if (remediated is null) return Results.Conflict(new { error = "AccessRiskChanged", message = "The finding changed or was resolved. Refresh and try again." });
                await AuditAsync(audit, clock, tenant.Current.TenantId, administrator.UserId,
                    AuditAction.RepositoryAccessRiskRemediated, "RepositoryAccessRisk", findingId,
                    new Dictionary<string, string>
                    {
                        ["displayName"] = finding.Title, ["resourceName"] = finding.ResourceName ?? "Tenant",
                        ["action"] = request.Action, ["subject"] = finding.SubjectName ?? "Unknown",
                        ["groupId"] = request.GroupId?.ToString() ?? "Not applicable",
                        ["campaignId"] = campaign?.CampaignId.ToString() ?? "Not applicable"
                    }, ct);
                return Results.Ok(new { finding = remediated.Finding, remediated.Action,
                    remediated.ReplacementAssignmentId, campaign });
            }
            catch (InvalidOperationException exception) { return Results.Conflict(new { error = "AccessRiskRemediationConflict", message = exception.Message }); }
            catch (ArgumentException exception) { return Results.BadRequest(new { error = "InvalidAccessRiskRemediation", message = exception.Message }); }
        });

        admin.MapPost("/certification-templates", async (
            SaveRepositoryAccessCertificationTemplateRequest request,
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IRepositoryAccessCertificationRepository certifications,
            IAuditTrail audit, ISystemClock clock,
            CancellationToken ct) => await SaveCertificationTemplateAsync(
                null, request, tenant, identity, certifications, audit, clock, ct));

        admin.MapPut("/certification-templates/{templateId:guid}", async (
            Guid templateId, SaveRepositoryAccessCertificationTemplateRequest request,
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IRepositoryAccessCertificationRepository certifications,
            IAuditTrail audit, ISystemClock clock,
            CancellationToken ct) => await SaveCertificationTemplateAsync(
                templateId, request, tenant, identity, certifications, audit, clock, ct));

        admin.MapPost("/certifications", async (
            CreateRepositoryAccessCertificationRequest request,
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IRepositoryAccessCertificationRepository certifications, IAuditTrail audit, ISystemClock clock,
            CancellationToken ct) =>
        {
            var administrator = await ResolveAdministratorAsync(tenant, identity, ct);
            if (administrator is null) return AccessDenied();
            try
            {
                var created = await certifications.CreateAsync(new(
                    tenant.Current.TenantId, request.Name, request.RoomId, request.FolderId,
                    request.StartsAt, request.DueAt, administrator.UserId), ct);
                await AuditAsync(audit, clock, tenant.Current.TenantId, administrator.UserId,
                    AuditAction.RepositoryAccessCertificationCreated, "RepositoryAccessCertification", created.CampaignId,
                    new Dictionary<string, string>
                    {
                        ["displayName"] = created.Name, ["resourceName"] = created.ResourceName,
                        ["startsAt"] = created.StartsAt.ToString("O"), ["dueAt"] = created.DueAt.ToString("O"),
                        ["entryCount"] = created.TotalItems.ToString()
                    }, ct);
                return Results.Created($"/api/admin/repository-permissions/certifications/{created.CampaignId}", created);
            }
            catch (ArgumentException exception) { return Results.BadRequest(new { error = "InvalidAccessCertification", message = exception.Message }); }
        });

        admin.MapGet("/certifications/{campaignId:guid}/items", async (
            Guid campaignId, ITenantContextAccessor tenant, IIdentityResolver identity,
            IRepositoryAccessCertificationRepository certifications, CancellationToken ct) =>
            await ResolveAdministratorAsync(tenant, identity, ct) is null
                ? AccessDenied()
                : Results.Ok(await certifications.ListItemsAsync(tenant.Current.TenantId, campaignId, ct)));

        admin.MapPut("/certifications/{campaignId:guid}/reviewers", async (
            Guid campaignId, SaveRepositoryAccessCertificationReviewersRequest request,
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IRepositoryAccessCertificationRepository certifications, IAuditTrail audit, ISystemClock clock,
            CancellationToken ct) =>
        {
            var administrator = await ResolveAdministratorAsync(tenant, identity, ct);
            if (administrator is null) return AccessDenied();
            try
            {
                var saved = await certifications.SaveReviewersAsync(tenant.Current.TenantId, campaignId,
                    request.ReviewerUserIds ?? [], request.ExpectedVersion, administrator.UserId, ct);
                await AuditAsync(audit, clock, tenant.Current.TenantId, administrator.UserId,
                    AuditAction.RepositoryAccessCertificationReviewersSaved, "RepositoryAccessCertification", campaignId,
                    new Dictionary<string, string> { ["displayName"] = saved.Name, ["resourceName"] = saved.ResourceName,
                        ["reviewerCount"] = (saved.ReviewerUserIds?.Count ?? 0).ToString(),
                        ["assignment"] = (saved.ReviewerUserIds?.Count ?? 0) == 0 ? "Inherited approvers" : "Campaign reviewers" }, ct);
                return Results.Ok(saved);
            }
            catch (RepositoryPermissionConcurrencyException exception) { return Results.Conflict(new { error = "AccessCertificationChanged", message = exception.Message }); }
            catch (ArgumentException exception) { return Results.BadRequest(new { error = "InvalidAccessCertificationReviewers", message = exception.Message }); }
        });

        admin.MapPost("/certifications/{campaignId:guid}/cancel", async (
            Guid campaignId, CancelRepositoryAccessCertificationRequest request,
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IRepositoryAccessCertificationRepository certifications, IUserNotificationRepository notificationInbox,
            IAuditTrail audit, ISystemClock clock,
            CancellationToken ct) =>
        {
            var administrator = await ResolveAdministratorAsync(tenant, identity, ct);
            if (administrator is null) return AccessDenied();
            try
            {
                var cancelled = await certifications.CancelAsync(tenant.Current.TenantId, campaignId,
                    request.ExpectedVersion, administrator.UserId, request.Note, ct);
                await notificationInbox.ResolveEntityAsync(tenant.Current.TenantId,
                    "RepositoryAccessCertification", campaignId.ToString(), ct);
                await AuditAsync(audit, clock, tenant.Current.TenantId, administrator.UserId,
                    AuditAction.RepositoryAccessCertificationCancelled, "RepositoryAccessCertification", campaignId,
                    new Dictionary<string, string> { ["displayName"] = cancelled.Name, ["resourceName"] = cancelled.ResourceName,
                        ["reason"] = cancelled.CancellationNote ?? "" }, ct);
                return Results.Ok(cancelled);
            }
            catch (RepositoryPermissionConcurrencyException exception) { return Results.Conflict(new { error = "AccessCertificationChanged", message = exception.Message }); }
            catch (ArgumentException exception) { return Results.BadRequest(new { error = "InvalidAccessCertificationCancellation", message = exception.Message }); }
        });

        admin.MapGet("/certifications/{campaignId:guid}/export", async (
            Guid campaignId, string? format, ITenantContextAccessor tenant, IIdentityResolver identity,
            IRepositoryAccessCertificationRepository certifications, IAuditTrail audit, ISystemClock clock,
            CancellationToken ct) =>
        {
            var administrator = await ResolveAdministratorAsync(tenant, identity, ct);
            if (administrator is null) return AccessDenied();
            var campaign = (await certifications.ListAsync(tenant.Current.TenantId, ct))
                .FirstOrDefault(value => value.CampaignId == campaignId);
            if (campaign is null) return Results.NotFound(new { error = "AccessCertificationNotFound" });
            var items = await certifications.ListItemsAsync(tenant.Current.TenantId, campaignId, ct);
            var normalizedFormat = string.Equals(format, "pdf", StringComparison.OrdinalIgnoreCase) ? "PDF" : "CSV";
            var bytes = normalizedFormat == "PDF"
                ? RepositoryPermissionAuditReportFormatter.CreateCertificationPdf(campaign, items, tenant.Current.DisplayName, clock.UtcNow)
                : RepositoryPermissionAuditReportFormatter.CreateCertificationCsv(campaign, items, clock.UtcNow);
            await AuditAsync(audit, clock, tenant.Current.TenantId, administrator.UserId,
                AuditAction.RepositoryAccessCertificationReportExported, "RepositoryAccessCertification", campaignId,
                new Dictionary<string, string> { ["displayName"] = campaign.Name, ["resourceName"] = campaign.ResourceName, ["recordCount"] = items.Count.ToString(), ["format"] = normalizedFormat }, ct);
            return normalizedFormat == "PDF"
                ? Results.File(bytes, "application/pdf", $"contentverse-access-certification-{campaignId:N}.pdf")
                : Results.File(bytes, "text/csv; charset=utf-8", $"contentverse-access-certification-{campaignId:N}.csv");
        });

        admin.MapGet("/approval-delegation", async (
            Guid roomId, Guid? folderId, ITenantContextAccessor tenant, IIdentityResolver identity,
            IRepositoryApprovalDelegationRepository delegations, CancellationToken ct) =>
            await ResolveAdministratorAsync(tenant, identity, ct) is null
                ? AccessDenied()
                : await delegations.ResolveAsync(tenant.Current.TenantId, roomId, folderId, ct) is { } resolved
                    ? Results.Ok(resolved)
                    : Results.NotFound(new { error = "RepositoryLocationNotFound" }));

        admin.MapPut("/approval-delegation", async (
            SaveRepositoryApprovalDelegationRequest request, ITenantContextAccessor tenant, IIdentityResolver identity,
            IRepositoryApprovalDelegationRepository delegations, IAuditTrail audit, ISystemClock clock,
            CancellationToken ct) =>
        {
            var administrator = await ResolveAdministratorAsync(tenant, identity, ct);
            if (administrator is null) return AccessDenied();
            try
            {
                var saved = await delegations.SaveAsync(new(
                    tenant.Current.TenantId, request.RoomId, request.FolderId,
                    request.Assignments?.Select(value => (value.SubjectType, value.SubjectId)).ToArray() ?? [],
                    request.RequireSecondApproval, request.ExpectedVersion, administrator.UserId), ct);
                if (saved is null) return Results.NotFound(new { error = "RepositoryLocationNotFound" });
                await AuditAsync(audit, clock, tenant.Current.TenantId, administrator.UserId,
                    AuditAction.RepositoryApprovalDelegationSaved,
                    request.FolderId is null ? "Room" : "RepositoryFolder", request.FolderId ?? request.RoomId,
                    new Dictionary<string, string>
                    {
                        ["roomId"] = request.RoomId.ToString(), ["resourceName"] = saved.ResourceName,
                        ["assignmentCount"] = saved.Assignments.Count.ToString(),
                        ["approvers"] = string.Join(", ", saved.Assignments.Select(value => value.SubjectName)),
                        ["approvalStages"] = saved.RequireSecondApproval ? "Two" : "Role policy"
                    }, ct);
                return Results.Ok(saved);
            }
            catch (RepositoryPermissionConcurrencyException exception) { return Results.Conflict(new { error = "RepositoryApprovalDelegationChanged", message = exception.Message }); }
            catch (ArgumentException exception) { return Results.BadRequest(new { error = "InvalidRepositoryApprovalDelegation", message = exception.Message }); }
        });

        admin.MapDelete("/approval-delegation", async (
            Guid roomId, Guid folderId, long expectedVersion,
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IRepositoryApprovalDelegationRepository delegations, IAuditTrail audit, ISystemClock clock,
            CancellationToken ct) =>
        {
            var administrator = await ResolveAdministratorAsync(tenant, identity, ct);
            if (administrator is null) return AccessDenied();
            try
            {
                var saved = await delegations.ResetAsync(
                    tenant.Current.TenantId, roomId, folderId, expectedVersion, administrator.UserId, ct);
                if (saved is null) return Results.NotFound(new { error = "RepositoryLocationNotFound" });
                await AuditAsync(audit, clock, tenant.Current.TenantId, administrator.UserId,
                    AuditAction.RepositoryApprovalDelegationInherited, "RepositoryFolder", folderId,
                    new Dictionary<string, string>
                    {
                        ["roomId"] = roomId.ToString(), ["resourceName"] = saved.ResourceName,
                        ["sourceName"] = saved.SourceName ?? "Tenant administrators", ["change"] = "Local approver override removed"
                    }, ct);
                return Results.Ok(saved);
            }
            catch (RepositoryPermissionConcurrencyException exception) { return Results.Conflict(new { error = "RepositoryApprovalDelegationChanged", message = exception.Message }); }
        });

        admin.MapGet("/history", async (
            string? action, string? userId, DateTimeOffset? occurredFrom, DateTimeOffset? occurredTo,
            int? skip, int? take, ITenantContextAccessor tenant, IIdentityResolver identity,
            IAuditTrailReader audit, CancellationToken ct) =>
        {
            if (await ResolveAdministratorAsync(tenant, identity, ct) is null) return AccessDenied();
            return Results.Ok(await audit.ListRepositoryPermissionHistoryAsync(
                tenant.Current.TenantId, action, userId, occurredFrom, occurredTo, skip ?? 0, take ?? 50, ct));
        });

        admin.MapGet("/history/export", async (
            string format, string? action, string? userId, DateTimeOffset? occurredFrom, DateTimeOffset? occurredTo,
            ITenantContextAccessor tenant, IIdentityResolver identity, IAuditTrailReader auditReader,
            IAuditTrail audit, ISystemClock clock, CancellationToken ct) =>
        {
            var user = await ResolveAdministratorAsync(tenant, identity, ct);
            if (user is null) return AccessDenied();
            var normalized = format.Trim().ToLowerInvariant();
            if (normalized is not ("csv" or "pdf"))
                return Results.BadRequest(new { error = "InvalidPermissionReportFormat", message = "Format must be csv or pdf." });
            var page = await auditReader.ListRepositoryPermissionHistoryAsync(
                tenant.Current.TenantId, action, userId, occurredFrom, occurredTo, 0, 5000, ct);
            var generatedAt = clock.UtcNow;
            var filterSummary = BuildFilterSummary(action, userId, occurredFrom, occurredTo, page.Total);
            var bytes = normalized == "csv"
                ? RepositoryPermissionAuditReportFormatter.CreateCsv(page.Items)
                : RepositoryPermissionAuditReportFormatter.CreatePdf(page.Items, tenant.Current.DisplayName, filterSummary, generatedAt);
            await AuditAsync(audit, clock, tenant.Current.TenantId, user.UserId,
                AuditAction.RepositoryPermissionReportExported, "RepositoryPermissionReport", Guid.NewGuid(),
                new Dictionary<string, string>
                {
                    ["format"] = normalized.ToUpperInvariant(), ["recordCount"] = page.Items.Count.ToString(),
                    ["filters"] = filterSummary, ["displayName"] = "Permission history report"
                }, ct);
            var stamp = generatedAt.UtcDateTime.ToString("yyyyMMdd-HHmmss");
            return Results.File(bytes, normalized == "csv" ? "text/csv; charset=utf-8" : "application/pdf",
                $"contentverse-permission-history-{stamp}.{normalized}");
        });

        admin.MapGet("/requests", async (
            string? status, ITenantContextAccessor tenant, IIdentityResolver identity,
            IRepositoryAccessGovernanceRepository governance, CancellationToken ct) =>
            await ResolveAdministratorAsync(tenant, identity, ct) is null
                ? AccessDenied()
                : Results.Ok(await governance.ListRequestsAsync(tenant.Current.TenantId, status, ct)));

        admin.MapPost("/requests/{requestId:guid}/decision", async (
            Guid requestId, DecideRepositoryAccessRequest request,
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IRepositoryAccessGovernanceRepository governance, IUserNotificationPublisher notifications,
            IUserNotificationRepository notificationInbox,
            IAuditTrail audit, ISystemClock clock, CancellationToken ct) =>
        {
            var administrator = await ResolveAdministratorAsync(tenant, identity, ct);
            if (administrator?.CanonicalUserId is not Guid administratorId) return AccessDenied();
            var pending = (await governance.ListRequestsAsync(tenant.Current.TenantId, "Pending", ct))
                .FirstOrDefault(value => value.RequestId == requestId);
            if (pending is null) return Results.Conflict(new { error = "AccessRequestAlreadyDecided", message = "This request is no longer pending." });
            if (pending.CompletedApprovalSteps > 0 && !await governance.CanCompleteSecondApprovalAsync(
                    tenant.Current.TenantId, requestId, administratorId, administrator.UserId, true, ct))
                return Results.Json(new { error = "IndependentGovernanceApprovalRequired", message = "A different configured governance reviewer must complete the second approval." }, statusCode: StatusCodes.Status403Forbidden);
            try
            {
                var decided = await governance.DecideRequestAsync(new(
                    tenant.Current.TenantId, requestId, request.Decision, administratorId, administrator.UserId,
                    request.Note, request.AccessExpiresAt), ct);
                if (decided is null) return Results.Conflict(new { error = "AccessRequestAlreadyDecided", message = "This request is no longer pending." });
                await notificationInbox.ResolveEntityAsync(tenant.Current.TenantId,
                    "RepositoryAccessRequest", decided.RequestId.ToString(), ct);
                await AuditAsync(audit, clock, tenant.Current.TenantId, administrator.UserId,
                    AuditAction.RepositoryAccessRequestDecided, "RepositoryAccessRequest", decided.RequestId,
                    new Dictionary<string, string>
                    {
                        ["displayName"] = decided.ResourceName, ["requester"] = decided.RequesterName,
                        ["decision"] = decided.Status, ["role"] = decided.RoleName,
                        ["approvalStage"] = decided.Status == "Pending" ? "First of two" : $"{decided.CompletedApprovalSteps} of {decided.RequiredApprovalSteps}",
                        ["expiresAt"] = decided.AccessExpiresAt?.ToString("O") ?? "Not applicable"
                    }, ct);
                if (decided.Status == "Pending")
                    foreach (var reviewerId in await governance.ListGovernanceReviewerUserIdsAsync(tenant.Current.TenantId, ct))
                        await notifications.PublishAsync(new(
                            tenant.Current.TenantId, reviewerId.ToString(), decided.RoomId,
                            "repository.access-request.second-approval", "RepositoryAccessRequest", decided.RequestId.ToString(),
                            UserNotificationSeverity.Attention, "Independent approval required",
                            $"{decided.RequesterName}'s {decided.RoleName} request for {decided.ResourceName} passed stage one.",
                            "/access-approvals", true, $"repository-access-request:{decided.RequestId}:second-approval", administrator.UserId), ct);
                else
                    await notifications.PublishAsync(new(
                        tenant.Current.TenantId, decided.RequesterUserId.ToString(), decided.RoomId,
                        "repository.access-request.decided", "RepositoryAccessRequest", decided.RequestId.ToString(),
                        decided.Status == "Approved" ? UserNotificationSeverity.Info : UserNotificationSeverity.Attention,
                        $"Access request {decided.Status.ToLowerInvariant()}",
                        $"Your request for {decided.RoleName} access to {decided.ResourceName} was {decided.Status.ToLowerInvariant()}.",
                        "/documents", false, $"repository-access-request:{decided.RequestId}:decision", administrator.UserId), ct);
                return Results.Ok(decided);
            }
            catch (ArgumentException exception) { return Results.BadRequest(new { error = "InvalidAccessRequestDecision", message = exception.Message }); }
        });

        admin.MapGet("/grant-reviews", async (
            bool? dueOnly, ITenantContextAccessor tenant, IIdentityResolver identity,
            IRepositoryAccessGovernanceRepository governance, CancellationToken ct) =>
            await ResolveAdministratorAsync(tenant, identity, ct) is null
                ? AccessDenied()
                : Results.Ok(await governance.ListGrantReviewsAsync(tenant.Current.TenantId, dueOnly ?? true, ct)));

        admin.MapGet("/governance-policy", async (
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IRepositoryAccessGovernanceRepository governance, CancellationToken ct) =>
            await ResolveAdministratorAsync(tenant, identity, ct) is null
                ? AccessDenied()
                : Results.Ok(await governance.GetPolicyAsync(tenant.Current.TenantId, ct)));

        admin.MapPut("/governance-policy", async (
            SaveRepositoryGovernancePolicyRequest request, ITenantContextAccessor tenant, IIdentityResolver identity,
            IRepositoryAccessGovernanceRepository governance,
            IAuditTrail audit, ISystemClock clock,
            CancellationToken ct) =>
        {
            var administrator = await ResolveAdministratorAsync(tenant, identity, ct);
            if (administrator is null) return AccessDenied();
            try
            {
                var saved = await governance.SavePolicyAsync(new(
                    tenant.Current.TenantId, request.DefaultMaximumDurationDays,
                    request.RoleMaximumDurationDays ?? new Dictionary<string, int>(),
                    request.SensitiveRoleCodes ?? [],
                    request.RequireDecisionNote, request.ReviewIntervalDays, request.ReminderDays,
                    request.EscalationDays, request.NotifyAdministrators, request.ReviewerUserIds ?? [],
                    request.ExpectedVersion, administrator.UserId), ct);
                await AuditAsync(audit, clock, tenant.Current.TenantId, administrator.UserId,
                    AuditAction.RepositoryGovernancePolicySaved, "RepositoryGovernancePolicy", Guid.NewGuid(),
                    new Dictionary<string, string>
                    {
                        ["displayName"] = "Access governance policy",
                        ["maximumDurationDays"] = saved.DefaultMaximumDurationDays.ToString(),
                        ["reviewIntervalDays"] = saved.ReviewIntervalDays.ToString(),
                        ["reviewerCount"] = saved.ReviewerUserIds.Count.ToString(),
                        ["sensitiveRoleCount"] = saved.SensitiveRoleCodes.Count.ToString()
                    }, ct);
                return Results.Ok(saved);
            }
            catch (RepositoryPermissionConcurrencyException exception) { return Results.Conflict(new { error = "GovernancePolicyChanged", message = exception.Message }); }
            catch (ArgumentException exception) { return Results.BadRequest(new { error = "InvalidGovernancePolicy", message = exception.Message }); }
        });

        admin.MapPost("/grant-reviews/{grantId:guid}", async (
            Guid grantId, ReviewRepositoryAccessGrantRequest request,
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IRepositoryAccessGovernanceRepository governance, IUserNotificationRepository notificationInbox,
            IAuditTrail audit, ISystemClock clock,
            CancellationToken ct) =>
        {
            var administrator = await ResolveAdministratorAsync(tenant, identity, ct);
            if (administrator is null) return AccessDenied();
            try
            {
                var reviewed = await governance.ReviewGrantAsync(new(
                    tenant.Current.TenantId, grantId, request.Decision, administrator.UserId,
                    request.Note, request.ExpiresAt), ct);
                if (reviewed is null) return Results.Conflict(new { error = "AccessGrantNotActive" });
                await notificationInbox.ResolveEntityAsync(tenant.Current.TenantId,
                    "RepositoryAccessGrant", reviewed.GrantId.ToString(), ct);
                await AuditAsync(audit, clock, tenant.Current.TenantId, administrator.UserId,
                    AuditAction.RepositoryAccessGrantReviewed, "RepositoryAccessGrant", reviewed.GrantId,
                    new Dictionary<string, string>
                    {
                        ["displayName"] = reviewed.ResourceName, ["user"] = reviewed.UserName,
                        ["decision"] = request.Decision, ["role"] = reviewed.RoleName,
                        ["expiresAt"] = reviewed.ExpiresAt.ToString("O")
                    }, ct);
                return Results.Ok(reviewed);
            }
            catch (ArgumentException exception) { return Results.BadRequest(new { error = "InvalidAccessGrantReview", message = exception.Message }); }
        });

        var access = app.MapGroup("/api/repository/access")
            .RequireAuthorizationIfKeycloak(configuration);

        var requests = app.MapGroup("/api/repository/access-requests")
            .RequireAuthorizationIfKeycloak(configuration);

        requests.MapGet("/roles", async (
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IRepositoryPermissionRepository repository, CancellationToken ct) =>
            await ResolveActiveUserAsync(tenant, identity, ct) is null
                ? Results.Unauthorized()
                : Results.Ok((await repository.ListRolesAsync(tenant.Current.TenantId, ct)).Where(role =>
                    role.IsActive && !role.Permissions.Contains(RepositoryPermissionCodes.ManageAccess, StringComparer.OrdinalIgnoreCase))));

        requests.MapGet("/mine", async (
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IRepositoryAccessGovernanceRepository governance, CancellationToken ct) =>
        {
            var user = await ResolveActiveUserAsync(tenant, identity, ct);
            return user?.CanonicalUserId is not Guid userId
                ? Results.Unauthorized()
                : Results.Ok(await governance.ListMyRequestsAsync(tenant.Current.TenantId, userId, ct));
        });

        requests.MapPost("/", async (
            CreateRepositoryAccessRequest request, ITenantContextAccessor tenant, IIdentityResolver identity,
            IRepositoryAccessGovernanceRepository governance, IRepositoryApprovalDelegationRepository delegations,
            IUserNotificationPublisher notifications, IAuditTrail audit, ISystemClock clock,
            CancellationToken ct) =>
        {
            var user = await ResolveActiveUserAsync(tenant, identity, ct);
            if (user?.CanonicalUserId is not Guid userId) return Results.Unauthorized();
            try
            {
                var created = await governance.CreateRequestAsync(new(
                    tenant.Current.TenantId, userId, request.RoomId, request.FolderId,
                    request.RepositoryRoleId, request.Justification, request.DesiredExpiresAt), ct);
                await AuditAsync(audit, clock, tenant.Current.TenantId, user.UserId,
                    AuditAction.RepositoryAccessRequested, "RepositoryAccessRequest", created.RequestId,
                    new Dictionary<string, string>
                    {
                        ["displayName"] = created.ResourceName, ["requester"] = created.RequesterName,
                        ["role"] = created.RoleName, ["desiredExpiresAt"] = created.DesiredExpiresAt?.ToString("O") ?? "Administrator decides"
                    }, ct);
                foreach (var approverId in await delegations.ListApproverUserIdsAsync(
                             tenant.Current.TenantId, created.RoomId, created.FolderId, ct))
                    await notifications.PublishAsync(new(
                        tenant.Current.TenantId, approverId.ToString(), created.RoomId,
                        "repository.access-request.assigned", "RepositoryAccessRequest", created.RequestId.ToString(),
                        UserNotificationSeverity.Attention, "Access request awaiting approval",
                        $"{created.RequesterName} requested {created.RoleName} access to {created.ResourceName}.",
                        "/access-approvals", true, $"repository-access-request:{created.RequestId}:assigned", user.UserId), ct);
                return Results.Created($"/api/repository/access-requests/{created.RequestId}", created);
            }
            catch (RepositoryAccessGovernanceException exception) { return Results.Conflict(new { error = "AccessRequestPending", message = exception.Message }); }
            catch (ArgumentException exception) { return Results.BadRequest(new { error = "InvalidAccessRequest", message = exception.Message }); }
        });

        var approvals = app.MapGroup("/api/repository/access-approvals")
            .RequireAuthorizationIfKeycloak(configuration);

        approvals.MapGet("/certifications", async (
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IRepositoryAccessCertificationRepository certifications, IRepositoryApprovalDelegationRepository delegations,
            CancellationToken ct) =>
        {
            var user = await ResolveActiveUserAsync(tenant, identity, ct);
            if (user?.CanonicalUserId is not Guid userId) return Results.Unauthorized();
            var administrator = user.CanAdministerTenant() || user.CanManageLicensing();
            var authorized = new List<RepositoryAccessCertificationCampaign>();
            foreach (var campaign in await certifications.ListAsync(tenant.Current.TenantId, ct))
                if (await CanReviewCertificationAsync(campaign, tenant.Current.TenantId, userId,
                        administrator, delegations, ct)) authorized.Add(campaign);
            return Results.Ok(authorized);
        });

        approvals.MapGet("/certifications/{campaignId:guid}/items", async (
            Guid campaignId, ITenantContextAccessor tenant, IIdentityResolver identity,
            IRepositoryAccessCertificationRepository certifications, IRepositoryApprovalDelegationRepository delegations,
            CancellationToken ct) =>
        {
            var user = await ResolveActiveUserAsync(tenant, identity, ct);
            if (user?.CanonicalUserId is not Guid userId) return Results.Unauthorized();
            var campaign = (await certifications.ListAsync(tenant.Current.TenantId, ct)).FirstOrDefault(value => value.CampaignId == campaignId);
            if (campaign is null) return Results.NotFound(new { error = "AccessCertificationNotFound" });
            if (!await CanReviewCertificationAsync(campaign, tenant.Current.TenantId, userId,
                    user.CanAdministerTenant() || user.CanManageLicensing(), delegations, ct)) return AccessDenied();
            return Results.Ok(await certifications.ListItemsAsync(tenant.Current.TenantId, campaignId, ct));
        });

        approvals.MapPost("/certifications/{campaignId:guid}/items/{itemId:guid}/decision", async (
            Guid campaignId, Guid itemId, DecideRepositoryAccessCertificationRequest request,
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IRepositoryAccessCertificationRepository certifications, IRepositoryApprovalDelegationRepository delegations,
            IUserNotificationRepository notificationInbox, IAuditTrail audit, ISystemClock clock, CancellationToken ct) =>
        {
            var user = await ResolveActiveUserAsync(tenant, identity, ct);
            if (user?.CanonicalUserId is not Guid userId) return Results.Unauthorized();
            var campaign = (await certifications.ListAsync(tenant.Current.TenantId, ct)).FirstOrDefault(value => value.CampaignId == campaignId);
            if (campaign is null) return Results.NotFound(new { error = "AccessCertificationNotFound" });
            if (!await CanReviewCertificationAsync(campaign, tenant.Current.TenantId, userId,
                    user.CanAdministerTenant() || user.CanManageLicensing(), delegations, ct)) return AccessDenied();
            try
            {
                var decided = await certifications.DecideItemAsync(new(
                    tenant.Current.TenantId, campaignId, itemId, request.Decision, userId, user.UserId, request.Note), ct);
                if (decided is null) return Results.Conflict(new { error = "AccessCertificationItemAlreadyDecided", message = "This access entry is no longer pending." });
                await ResolveCompletedCertificationNotificationsAsync(
                    certifications, notificationInbox, tenant.Current.TenantId, campaignId, ct);
                await AuditAsync(audit, clock, tenant.Current.TenantId, user.UserId,
                    AuditAction.RepositoryAccessCertificationItemDecided, "RepositoryAccessCertificationItem", itemId,
                    new Dictionary<string, string>
                    {
                        ["displayName"] = campaign.Name, ["resourceName"] = campaign.ResourceName,
                        ["subject"] = decided.SubjectName, ["role"] = decided.RoleName,
                        ["decision"] = decided.Decision, ["source"] = decided.SourceResourceName
                    }, ct);
                return Results.Ok(decided);
            }
            catch (ArgumentException exception) { return Results.BadRequest(new { error = "InvalidAccessCertificationDecision", message = exception.Message }); }
        });

        approvals.MapPost("/certifications/{campaignId:guid}/bulk-attest", async (
            Guid campaignId, BulkAttestRepositoryAccessCertificationRequest request,
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IRepositoryAccessCertificationRepository certifications, IRepositoryApprovalDelegationRepository delegations,
            IUserNotificationRepository notificationInbox, IAuditTrail audit, ISystemClock clock, CancellationToken ct) =>
        {
            var user = await ResolveActiveUserAsync(tenant, identity, ct);
            if (user?.CanonicalUserId is not Guid userId) return Results.Unauthorized();
            var campaign = (await certifications.ListAsync(tenant.Current.TenantId, ct)).FirstOrDefault(value => value.CampaignId == campaignId);
            if (campaign is null) return Results.NotFound(new { error = "AccessCertificationNotFound" });
            if (!await CanReviewCertificationAsync(campaign, tenant.Current.TenantId, userId,
                    user.CanAdministerTenant() || user.CanManageLicensing(), delegations, ct)) return AccessDenied();
            try
            {
                var count = await certifications.BulkAttestAsync(tenant.Current.TenantId, campaignId,
                    request.ItemIds ?? [], userId, user.UserId, request.Note, ct);
                await ResolveCompletedCertificationNotificationsAsync(
                    certifications, notificationInbox, tenant.Current.TenantId, campaignId, ct);
                await AuditAsync(audit, clock, tenant.Current.TenantId, user.UserId,
                    AuditAction.RepositoryAccessCertificationBulkAttested, "RepositoryAccessCertification", campaignId,
                    new Dictionary<string, string>
                    {
                        ["displayName"] = campaign.Name, ["resourceName"] = campaign.ResourceName,
                        ["entryCount"] = count.ToString(), ["decision"] = "Attested"
                    }, ct);
                return Results.Ok(new { attestedCount = count });
            }
            catch (ArgumentException exception) { return Results.BadRequest(new { error = "InvalidBulkAttestation", message = exception.Message }); }
        });

        approvals.MapGet("/requests", async (
            string? status, ITenantContextAccessor tenant, IIdentityResolver identity,
            IRepositoryAccessGovernanceRepository governance, IRepositoryApprovalDelegationRepository delegations,
            CancellationToken ct) =>
        {
            var user = await ResolveActiveUserAsync(tenant, identity, ct);
            if (user?.CanonicalUserId is not Guid userId) return Results.Unauthorized();
            var administrator = user.CanAdministerTenant() || user.CanManageLicensing();
            var available = await governance.ListRequestsAsync(tenant.Current.TenantId, status, ct);
            var authorized = new List<RepositoryAccessRequestRecord>();
            foreach (var request in available)
                if (request.CompletedApprovalSteps > 0
                    ? await governance.CanCompleteSecondApprovalAsync(
                        tenant.Current.TenantId, request.RequestId, userId, user.UserId, administrator, ct)
                    : await delegations.CanApproveAsync(tenant.Current.TenantId, userId, request.RoomId,
                        request.FolderId, administrator, ct)) authorized.Add(request);
            return Results.Ok(authorized);
        });

        approvals.MapGet("/grant-reviews", async (
            bool? dueOnly, ITenantContextAccessor tenant, IIdentityResolver identity,
            IRepositoryAccessGovernanceRepository governance, IRepositoryApprovalDelegationRepository delegations,
            CancellationToken ct) =>
        {
            var user = await ResolveActiveUserAsync(tenant, identity, ct);
            if (user?.CanonicalUserId is not Guid userId) return Results.Unauthorized();
            var administrator = user.CanAdministerTenant() || user.CanManageLicensing();
            var available = await governance.ListGrantReviewsAsync(tenant.Current.TenantId, dueOnly ?? true, ct);
            var authorized = new List<RepositoryAccessGrantReviewRecord>();
            foreach (var grant in available)
                if (await delegations.CanApproveAsync(tenant.Current.TenantId, userId, grant.RoomId,
                        grant.FolderId, administrator, ct)) authorized.Add(grant);
            return Results.Ok(authorized);
        });

        approvals.MapPost("/requests/{requestId:guid}/decision", async (
            Guid requestId, DecideRepositoryAccessRequest request,
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IRepositoryAccessGovernanceRepository governance, IRepositoryApprovalDelegationRepository delegations,
            IUserNotificationPublisher notifications, IUserNotificationRepository notificationInbox,
            IAuditTrail audit, ISystemClock clock, CancellationToken ct) =>
        {
            var user = await ResolveActiveUserAsync(tenant, identity, ct);
            if (user?.CanonicalUserId is not Guid userId) return Results.Unauthorized();
            var pending = (await governance.ListRequestsAsync(tenant.Current.TenantId, "Pending", ct))
                .FirstOrDefault(value => value.RequestId == requestId);
            if (pending is null) return Results.Conflict(new { error = "AccessRequestAlreadyDecided", message = "This request is no longer pending." });
            var administrator = user.CanAdministerTenant() || user.CanManageLicensing();
            var authorized = pending.CompletedApprovalSteps > 0
                ? await governance.CanCompleteSecondApprovalAsync(
                    tenant.Current.TenantId, requestId, userId, user.UserId, administrator, ct)
                : await delegations.CanApproveAsync(
                    tenant.Current.TenantId, userId, pending.RoomId, pending.FolderId, administrator, ct);
            if (!authorized) return Results.Json(
                new { error = "IndependentApprovalRequired", message = pending.CompletedApprovalSteps > 0 ? "A different configured governance reviewer must complete stage two." : "You are not an approver for this location." },
                statusCode: StatusCodes.Status403Forbidden);
            try
            {
                var decided = await governance.DecideRequestAsync(new(
                    tenant.Current.TenantId, requestId, request.Decision, userId, user.UserId, request.Note, request.AccessExpiresAt), ct);
                if (decided is null) return Results.Conflict(new { error = "AccessRequestAlreadyDecided" });
                await notificationInbox.ResolveEntityAsync(tenant.Current.TenantId,
                    "RepositoryAccessRequest", decided.RequestId.ToString(), ct);
                await AuditAsync(audit, clock, tenant.Current.TenantId, user.UserId,
                    AuditAction.RepositoryAccessRequestDecided, "RepositoryAccessRequest", decided.RequestId,
                    new Dictionary<string, string>
                    {
                        ["displayName"] = decided.ResourceName, ["requester"] = decided.RequesterName,
                        ["decision"] = decided.Status, ["role"] = decided.RoleName,
                        ["approvalAuthority"] = pending.CompletedApprovalSteps > 0 ? "Independent governance review" : "Delegated approval scope",
                        ["approvalStage"] = decided.Status == "Pending" ? "First of two" : $"{decided.CompletedApprovalSteps} of {decided.RequiredApprovalSteps}"
                    }, ct);
                if (decided.Status == "Pending")
                    foreach (var reviewerId in await governance.ListGovernanceReviewerUserIdsAsync(tenant.Current.TenantId, ct))
                        await notifications.PublishAsync(new(
                            tenant.Current.TenantId, reviewerId.ToString(), decided.RoomId,
                            "repository.access-request.second-approval", "RepositoryAccessRequest", decided.RequestId.ToString(),
                            UserNotificationSeverity.Attention, "Independent approval required",
                            $"{decided.RequesterName}'s {decided.RoleName} request for {decided.ResourceName} passed stage one.",
                            "/access-approvals", true, $"repository-access-request:{decided.RequestId}:second-approval", user.UserId), ct);
                else
                    await notifications.PublishAsync(new(
                        tenant.Current.TenantId, decided.RequesterUserId.ToString(), decided.RoomId,
                        "repository.access-request.decided", "RepositoryAccessRequest", decided.RequestId.ToString(),
                        decided.Status == "Approved" ? UserNotificationSeverity.Info : UserNotificationSeverity.Attention,
                        $"Access request {decided.Status.ToLowerInvariant()}",
                        $"Your request for {decided.RoleName} access to {decided.ResourceName} was {decided.Status.ToLowerInvariant()}.",
                        "/documents", false, $"repository-access-request:{decided.RequestId}:decision", user.UserId), ct);
                return Results.Ok(decided);
            }
            catch (ArgumentException exception) { return Results.BadRequest(new { error = "InvalidAccessRequestDecision", message = exception.Message }); }
        });

        approvals.MapPost("/grant-reviews/{grantId:guid}", async (
            Guid grantId, ReviewRepositoryAccessGrantRequest request,
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IRepositoryAccessGovernanceRepository governance, IRepositoryApprovalDelegationRepository delegations,
            IUserNotificationRepository notificationInbox, IAuditTrail audit, ISystemClock clock, CancellationToken ct) =>
        {
            var user = await ResolveActiveUserAsync(tenant, identity, ct);
            if (user?.CanonicalUserId is not Guid userId) return Results.Unauthorized();
            var grant = (await governance.ListGrantReviewsAsync(tenant.Current.TenantId, false, ct))
                .FirstOrDefault(value => value.GrantId == grantId);
            if (grant is null || grant.Status != "Active") return Results.Conflict(new { error = "AccessGrantNotActive" });
            if (!await delegations.CanApproveAsync(tenant.Current.TenantId, userId, grant.RoomId, grant.FolderId,
                    user.CanAdministerTenant() || user.CanManageLicensing(), ct)) return AccessDenied();
            try
            {
                var reviewed = await governance.ReviewGrantAsync(new(
                    tenant.Current.TenantId, grantId, request.Decision, user.UserId, request.Note, request.ExpiresAt), ct);
                if (reviewed is null) return Results.Conflict(new { error = "AccessGrantNotActive" });
                await notificationInbox.ResolveEntityAsync(tenant.Current.TenantId,
                    "RepositoryAccessGrant", reviewed.GrantId.ToString(), ct);
                await AuditAsync(audit, clock, tenant.Current.TenantId, user.UserId,
                    AuditAction.RepositoryAccessGrantReviewed, "RepositoryAccessGrant", reviewed.GrantId,
                    new Dictionary<string, string>
                    {
                        ["displayName"] = reviewed.ResourceName, ["user"] = reviewed.UserName,
                        ["decision"] = request.Decision, ["role"] = reviewed.RoleName,
                        ["approvalAuthority"] = "Delegated approval scope"
                    }, ct);
                return Results.Ok(reviewed);
            }
            catch (ArgumentException exception) { return Results.BadRequest(new { error = "InvalidAccessGrantReview", message = exception.Message }); }
        });

        access.MapGet("/effective", async (
            Guid roomId, Guid? folderId, ITenantContextAccessor tenant, IIdentityResolver identity,
            IRepositoryPermissionRepository repository, CancellationToken ct) =>
        {
            var user = await ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            var principal = Principal(user);
            var location = await repository.ResolveAccessAsync(
                tenant.Current.TenantId, roomId, folderId, principal, ct);
            if (location is null) return Results.NotFound(new { error = "RepositoryLocationNotFound" });
            var definitions = await repository.ListPermissionDefinitionsAsync(ct);
            var granted = new List<string>();
            foreach (var definition in definitions)
                if (await repository.HasPermissionAsync(
                        tenant.Current.TenantId, roomId, folderId, principal,
                        definition.PermissionCode, ct))
                    granted.Add(definition.PermissionCode);
            return Results.Ok(new
            {
                roomId,
                folderId,
                permissions = granted,
                canManageAccess = await repository.CanManageAccessAsync(
                    tenant.Current.TenantId, roomId, folderId, principal, ct)
            });
        });

        access.MapGet("/", async (
            Guid roomId, Guid? folderId, ITenantContextAccessor tenant, IIdentityResolver identity,
            IRepositoryPermissionRepository repository, CancellationToken ct) =>
        {
            var user = await ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            if (!await repository.CanManageAccessAsync(tenant.Current.TenantId, roomId, folderId, Principal(user), ct)) return AccessDenied();
            var resolved = await repository.ResolveAccessAsync(tenant.Current.TenantId, roomId, folderId, Principal(user), ct);
            return resolved is null ? Results.NotFound(new { error = "RepositoryLocationNotFound" }) : Results.Ok(resolved);
        });

        access.MapPut("/", async (
            SaveRepositoryAccessRequest request, ITenantContextAccessor tenant, IIdentityResolver identity,
            IRepositoryPermissionRepository repository, IUserNotificationPublisher notifications,
            IAuditTrail audit, ISystemClock clock,
            CancellationToken ct) =>
        {
            var user = await ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            if (!await repository.CanManageAccessAsync(tenant.Current.TenantId, request.RoomId, request.FolderId, Principal(user), ct)) return AccessDenied();
            try
            {
                var before = await repository.ResolveAccessAsync(
                    tenant.Current.TenantId, request.RoomId, request.FolderId, Principal(user), ct);
                var saved = await repository.SaveAccessAsync(new(
                    tenant.Current.TenantId, request.RoomId, request.FolderId,
                    request.Assignments?.Select(value => new SaveRepositoryAccessAssignment(
                        value.SubjectType, value.SubjectId, value.RepositoryRoleId, value.Effect)).ToArray() ?? [],
                    request.ExpectedVersion, user.UserId, ParseAccessMode(request.AccessMode)), Principal(user), ct);
                if (saved is null) return Results.NotFound(new { error = "RepositoryLocationNotFound" });
                await AuditAsync(audit, clock, tenant.Current.TenantId, user.UserId,
                    AuditAction.RepositoryAccessChanged, request.FolderId is null ? "Room" : "RepositoryFolder",
                    request.FolderId ?? request.RoomId,
                    new Dictionary<string, string>
                    {
                        ["roomId"] = request.RoomId.ToString(), ["resourceName"] = saved.ResourceName,
                        ["assignmentCount"] = saved.Assignments.Count.ToString(),
                        ["assignments"] = string.Join(", ", saved.Assignments.Select(value =>
                            $"{value.SubjectName}: {(value.Effect == "NoAccess" ? "No access" : value.RoleName)}"))
                    }, ct);
                foreach (var notification in RepositoryAccessNotificationPlanner.Plan(
                             tenant.Current.TenantId, before, saved, user.CanonicalUserId,
                             user.UserId, Guid.NewGuid()))
                    await notifications.PublishAsync(notification, ct);
                return Results.Ok(saved);
            }
            catch (UnauthorizedAccessException) { return AccessDenied(); }
            catch (RepositoryPermissionConcurrencyException exception) { return Results.Conflict(new { error = "RepositoryAccessChanged", message = exception.Message }); }
            catch (ArgumentException exception) { return Results.BadRequest(new { error = "InvalidRepositoryAccess", message = exception.Message }); }
        });

        access.MapDelete("/", async (
            Guid roomId, Guid folderId, long expectedVersion,
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IRepositoryPermissionRepository repository, IUserNotificationPublisher notifications,
            IAuditTrail audit, ISystemClock clock,
            CancellationToken ct) =>
        {
            var user = await ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            if (!await repository.CanManageAccessAsync(tenant.Current.TenantId, roomId, folderId, Principal(user), ct)) return AccessDenied();
            try
            {
                var before = await repository.ResolveAccessAsync(
                    tenant.Current.TenantId, roomId, folderId, Principal(user), ct);
                var saved = await repository.ResetAccessAsync(
                    tenant.Current.TenantId, roomId, folderId, expectedVersion, user.UserId, Principal(user), ct);
                if (saved is null) return Results.NotFound(new { error = "RepositoryLocationNotFound" });
                await AuditAsync(audit, clock, tenant.Current.TenantId, user.UserId,
                    AuditAction.RepositoryAccessInherited, "RepositoryFolder", folderId,
                    new Dictionary<string, string>
                    {
                        ["roomId"] = roomId.ToString(), ["resourceName"] = saved.ResourceName,
                        ["sourceName"] = saved.SourceName, ["change"] = "Local override removed"
                    }, ct);
                foreach (var notification in RepositoryAccessNotificationPlanner.Plan(
                             tenant.Current.TenantId, before, saved, user.CanonicalUserId,
                             user.UserId, Guid.NewGuid()))
                    await notifications.PublishAsync(notification, ct);
                return Results.Ok(saved);
            }
            catch (UnauthorizedAccessException) { return AccessDenied(); }
            catch (RepositoryPermissionConcurrencyException exception) { return Results.Conflict(new { error = "RepositoryAccessChanged", message = exception.Message }); }
        });
    }

    private static async ValueTask<IResult> SaveGroupAsync(
        Guid? groupId, SaveRepositoryGroupRequest request, ITenantContextAccessor tenant, IIdentityResolver identity,
        IRepositoryPermissionRepository repository, IAuditTrail audit, ISystemClock clock, CancellationToken ct)
    {
        var user = await ResolveAdministratorAsync(tenant, identity, ct);
        if (user is null) return AccessDenied();
        try
        {
            var saved = await repository.SaveGroupAsync(new(
                groupId, tenant.Current.TenantId, request.GroupCode, request.DisplayName, request.Description,
                request.IsActive, request.MemberUserIds ?? [], request.ExpectedVersion, user.UserId), ct);
            await AuditAsync(audit, clock, tenant.Current.TenantId, user.UserId,
                AuditAction.RepositoryGroupSaved, "RepositoryGroup", saved.GroupId,
                new Dictionary<string, string>
                {
                    ["groupCode"] = saved.GroupCode, ["displayName"] = saved.DisplayName,
                    ["change"] = request.ExpectedVersion is null ? "Created" : "Updated",
                    ["memberCount"] = saved.MemberUserIds.Count.ToString()
                }, ct);
            return Results.Ok(saved);
        }
        catch (RepositoryPermissionConcurrencyException exception) { return Results.Conflict(new { error = "RepositoryGroupChanged", message = exception.Message }); }
        catch (ArgumentException exception) { return Results.BadRequest(new { error = "InvalidRepositoryGroup", message = exception.Message }); }
    }

    private static async ValueTask<IResult> SaveCertificationTemplateAsync(
        Guid? templateId, SaveRepositoryAccessCertificationTemplateRequest request,
        ITenantContextAccessor tenant, IIdentityResolver identity,
        IRepositoryAccessCertificationRepository certifications, IAuditTrail audit, ISystemClock clock,
        CancellationToken ct)
    {
        var administrator = await ResolveAdministratorAsync(tenant, identity, ct);
        if (administrator is null) return AccessDenied();
        try
        {
            var saved = await certifications.SaveTemplateAsync(new(
                templateId, tenant.Current.TenantId, request.Name, request.RoomId, request.FolderId,
                request.IntervalMonths, request.ReviewWindowDays, request.NextRunAt,
                request.IsActive, request.ExpectedVersion, administrator.UserId), ct);
            await AuditAsync(audit, clock, tenant.Current.TenantId, administrator.UserId,
                AuditAction.RepositoryAccessCertificationTemplateSaved, "RepositoryAccessCertificationTemplate", saved.TemplateId,
                new Dictionary<string, string>
                {
                    ["displayName"] = saved.Name, ["resourceName"] = saved.ResourceName,
                    ["cadenceMonths"] = saved.IntervalMonths.ToString(), ["reviewWindowDays"] = saved.ReviewWindowDays.ToString(),
                    ["nextRunAt"] = saved.NextRunAt.ToString("O"), ["status"] = saved.IsActive ? "Active" : "Paused"
                }, ct);
            return Results.Ok(saved);
        }
        catch (RepositoryPermissionConcurrencyException exception) { return Results.Conflict(new { error = "CertificationTemplateChanged", message = exception.Message }); }
        catch (ArgumentException exception) { return Results.BadRequest(new { error = "InvalidCertificationTemplate", message = exception.Message }); }
    }

    private static async ValueTask ResolveCompletedCertificationNotificationsAsync(
        IRepositoryAccessCertificationRepository certifications,
        IUserNotificationRepository notifications,
        string tenantId,
        Guid campaignId,
        CancellationToken cancellationToken)
    {
        var campaign = (await certifications.ListAsync(tenantId, cancellationToken))
            .FirstOrDefault(value => value.CampaignId == campaignId);
        if (!string.Equals(campaign?.Status, "Completed", StringComparison.OrdinalIgnoreCase)) return;

        await notifications.ResolveEntityAsync(
            tenantId,
            "RepositoryAccessCertification",
            campaignId.ToString(),
            cancellationToken);
    }

    private static async ValueTask<ApplicationUser?> ResolveAdministratorAsync(
        ITenantContextAccessor tenant, IIdentityResolver identity, CancellationToken ct)
    {
        var user = await ResolveActiveUserAsync(tenant, identity, ct);
        return user is not null && (user.CanAdministerTenant() || user.CanManageLicensing()) ? user : null;
    }

    private static ValueTask<bool> CanReviewCertificationAsync(
        RepositoryAccessCertificationCampaign campaign, string tenantId, Guid userId, bool administrator,
        IRepositoryApprovalDelegationRepository delegations, CancellationToken ct) =>
        administrator || (campaign.ReviewerUserIds?.Count ?? 0) > 0
            ? ValueTask.FromResult(administrator || campaign.ReviewerUserIds!.Contains(userId))
            : delegations.CanApproveAsync(tenantId, userId, campaign.RoomId, campaign.FolderId, false, ct);

    private static async ValueTask<ApplicationUser?> ResolveActiveUserAsync(
        ITenantContextAccessor tenant, IIdentityResolver identity, CancellationToken ct)
    {
        var result = await identity.ResolveCurrentUserAsync(tenant.Current, ct);
        return result.User is { IsActive: true } user ? user : null;
    }

    private static IResult AccessDenied() => Results.Json(
        new { error = "RepositoryAccessAdministrationRequired", message = "Repository access administration permission is required." },
        statusCode: StatusCodes.Status403Forbidden);

    private static RepositoryPermissionPrincipal Principal(ApplicationUser user) => new(
        user.CanonicalUserId, user.CanAdministerTenant(), user.CanManageLicensing(),
        user.CanViewDocuments(), user.CanManageDocuments(), user.ExternalGroups);

    private static RepositoryFolderAccessMode ParseAccessMode(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return RepositoryFolderAccessMode.Restricted;
        if (Enum.TryParse<RepositoryFolderAccessMode>(value, true, out var mode)) return mode;
        throw new ArgumentException("Access mode must be Inherit or Restricted.", nameof(value));
    }

    private static ValueTask AuditAsync(
        IAuditTrail audit, ISystemClock clock, string tenantId, string userId, string action,
        string entityType, Guid entityId, IReadOnlyDictionary<string, string> metadata, CancellationToken ct) =>
        audit.AppendAsync(new(Guid.NewGuid(), tenantId, userId, action, entityType, entityId.ToString(),
            true, null, metadata, clock.UtcNow), ct);

    private static string BuildFilterSummary(string? action, string? userId, DateTimeOffset? occurredFrom,
        DateTimeOffset? occurredTo, int total) =>
        $"Records: {total}; Action: {RepositoryPermissionAuditReportFormatter.DisplayAction(action ?? "All")}; " +
        $"Administrator: {userId ?? "All"}; From: {occurredFrom?.UtcDateTime.ToString("yyyy-MM-dd") ?? "Any"}; " +
        $"To: {occurredTo?.UtcDateTime.ToString("yyyy-MM-dd") ?? "Any"}";

    private static byte[] CreateCertificationCsv(RepositoryAccessCertificationCampaign campaign,
        IReadOnlyList<RepositoryAccessCertificationItem> items, DateTimeOffset generatedAt)
    {
        static string Csv(object? value) => $"\"{(value?.ToString() ?? string.Empty).Replace("\"", "\"\"")}\"";
        var csv = new StringBuilder();
        csv.AppendLine(string.Join(',', new[] { "Campaign", "Resource", "Status", "Starts", "Due", "Generated" }.Select(Csv)));
        csv.AppendLine(string.Join(',', new object?[] { campaign.Name, campaign.ResourceName, campaign.Status, campaign.StartsAt, campaign.DueAt, generatedAt }.Select(Csv)));
        csv.AppendLine();
        csv.AppendLine(string.Join(',', new[] { "Subject type", "Subject", "Role", "Access type", "Access source", "Access expires", "Decision", "Decided by", "Decided at", "Decision note" }.Select(Csv)));
        foreach (var item in items) csv.AppendLine(string.Join(',', new object?[] {
            item.SubjectType, item.SubjectName, item.RoleName, item.ItemType, item.SourceResourceName,
            item.AccessExpiresAt, item.Decision, item.DecidedByName, item.DecidedAt, item.DecisionNote }.Select(Csv)));
        return Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(csv.ToString())).ToArray();
    }
}

internal sealed record SaveRepositoryRoleRequest(
    string DisplayName, string? Description, bool IsActive,
    IReadOnlyList<string>? Permissions, long? ExpectedVersion);

internal sealed record SaveRepositoryGroupRequest(
    string GroupCode, string DisplayName, string? Description, bool IsActive,
    IReadOnlyList<Guid>? MemberUserIds, long? ExpectedVersion);

internal sealed record RepositoryAccessAssignmentRequest(
    string SubjectType, Guid SubjectId, Guid? RepositoryRoleId, string Effect);

internal sealed record SimulateRepositoryAccessRequest(
    Guid UserId, Guid RoomId, Guid? FolderId, string Effect,
    Guid? RepositoryRoleId, bool SimulateInactive);

internal sealed record SaveRepositoryAccessRequest(
    Guid RoomId, Guid? FolderId, IReadOnlyList<RepositoryAccessAssignmentRequest>? Assignments,
    long ExpectedVersion, string? AccessMode = null);

internal sealed record CreateRepositoryAccessRequest(
    Guid RoomId, Guid? FolderId, Guid RepositoryRoleId, string Justification,
    DateTimeOffset? DesiredExpiresAt);

internal sealed record DecideRepositoryAccessRequest(
    string Decision, string? Note, DateTimeOffset? AccessExpiresAt);

internal sealed record ReviewRepositoryAccessGrantRequest(
    string Decision, string? Note, DateTimeOffset? ExpiresAt);

internal sealed record SaveRepositoryGovernancePolicyRequest(
    int DefaultMaximumDurationDays, IReadOnlyDictionary<string, int>? RoleMaximumDurationDays,
    IReadOnlyList<string>? SensitiveRoleCodes,
    bool RequireDecisionNote, int ReviewIntervalDays, int ReminderDays, int EscalationDays,
    bool NotifyAdministrators, IReadOnlyList<Guid>? ReviewerUserIds, long ExpectedVersion);

internal sealed record RepositoryApprovalAssignmentRequest(string SubjectType, Guid SubjectId);

internal sealed record SaveRepositoryApprovalDelegationRequest(
    Guid RoomId, Guid? FolderId, IReadOnlyList<RepositoryApprovalAssignmentRequest>? Assignments,
    bool RequireSecondApproval, long ExpectedVersion);

internal sealed record CreateRepositoryAccessCertificationRequest(
    string Name, Guid RoomId, Guid? FolderId, DateTimeOffset StartsAt, DateTimeOffset DueAt);

internal sealed record DecideRepositoryAccessCertificationRequest(string Decision, string? Note);

internal sealed record BulkAttestRepositoryAccessCertificationRequest(IReadOnlyList<Guid>? ItemIds, string? Note);

internal sealed record SaveRepositoryAccessCertificationReviewersRequest(
    IReadOnlyList<Guid>? ReviewerUserIds, long ExpectedVersion);

internal sealed record CancelRepositoryAccessCertificationRequest(string Note, long ExpectedVersion);

internal sealed record SaveRepositoryAccessCertificationTemplateRequest(
    string Name, Guid RoomId, Guid? FolderId, int IntervalMonths, int ReviewWindowDays,
    DateTimeOffset NextRunAt, bool IsActive, long? ExpectedVersion);

internal sealed record SetRepositoryAccessRiskStatusRequest(string Status, long ExpectedVersion);

internal sealed record RemediateRepositoryAccessRiskRequest(
    string Action, Guid? GroupId, long ExpectedVersion);
