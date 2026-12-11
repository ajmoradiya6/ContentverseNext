using Contentverse.Modules.Audit;
using Contentverse.Modules.Identity;
using Contentverse.Modules.Repository;
using Contentverse.Modules.Tenancy;
using System.Text.Json;

namespace Contentverse.Api;

internal sealed record DocumentViewerHeartbeatRequest(Guid SessionId);
internal sealed record AcquireDocumentEditLeaseRequest(
    Guid SessionId,
    Guid BaseDocumentVersionId);
internal sealed record DocumentEditLeaseHeartbeatRequest(Guid SessionId);
internal sealed record ReleaseDocumentEditLeaseRequest(Guid SessionId, string? Reason);
internal sealed record AdminReleaseDocumentEditLeaseRequest(string Reason);

internal static class DocumentCollaborationEndpoints
{
    public static void MapDocumentCollaborationEndpoints(this WebApplication app, IConfiguration configuration)
    {
        var read = app.MapGroup("/api/documents")
            .RequireAuthorizationIfKeycloak(configuration)
            .RequireRepositoryDocumentPermission(RepositoryPermissionCodes.Read);
        var lease = app.MapGroup("/api/documents")
            .RequireAuthorizationIfKeycloak(configuration);
        var administration = app.MapGroup("/admin/documents")
            .RequireAuthorizationIfKeycloak(configuration);

        read.MapPost("/{documentId:guid}/collaboration/view", async (
            Guid documentId, DocumentViewerHeartbeatRequest request,
            ITenantContextAccessor tenant, IIdentityResolver identity, IDocumentRepository documents,
            IDocumentCollaborationService collaboration, DocumentCollaborationChangeFeed changeFeed,
            CancellationToken ct) =>
        {
            if (request.SessionId == Guid.Empty)
                return Results.BadRequest(new { error = "SessionIdRequired" });
            var user = await DocumentEndpoints.ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            if (await documents.FindByIdAsync(tenant.Current.TenantId, documentId, ct) is null)
                return Results.NotFound();

            var accepted = await collaboration.HeartbeatViewerAsync(tenant.Current.TenantId, documentId,
                request.SessionId, user.UserId, user.DisplayName, ct);
            if (!accepted) return Results.Conflict(new { error = "SessionOwnedByAnotherUser" });
            changeFeed.Publish(tenant.Current.TenantId, documentId);
            return Results.Ok(ToResponse(
                await collaboration.GetStatusAsync(tenant.Current.TenantId, documentId, ct), user));
        });

        read.MapDelete("/{documentId:guid}/collaboration/view/{sessionId:guid}", async (
            Guid documentId, Guid sessionId, ITenantContextAccessor tenant, IIdentityResolver identity,
            IDocumentCollaborationService collaboration, DocumentCollaborationChangeFeed changeFeed,
            CancellationToken ct) =>
        {
            var user = await DocumentEndpoints.ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            await collaboration.LeaveViewerAsync(tenant.Current.TenantId, documentId, sessionId, user.UserId, ct);
            changeFeed.Publish(tenant.Current.TenantId, documentId);
            return Results.NoContent();
        });

        read.MapGet("/{documentId:guid}/collaboration", async (
            Guid documentId, ITenantContextAccessor tenant, IIdentityResolver identity,
            IDocumentRepository documents, IDocumentCollaborationService collaboration, CancellationToken ct) =>
        {
            var user = await DocumentEndpoints.ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            if (await documents.FindByIdAsync(tenant.Current.TenantId, documentId, ct) is null)
                return Results.NotFound();
            return Results.Ok(ToResponse(
                await collaboration.GetStatusAsync(tenant.Current.TenantId, documentId, ct), user));
        });

        read.MapGet("/{documentId:guid}/collaboration/stream", async (
            Guid documentId, HttpContext httpContext, ITenantContextAccessor tenant,
            IIdentityResolver identity, IDocumentRepository documents,
            DocumentCollaborationChangeFeed changeFeed, CancellationToken ct) =>
        {
            var user = await DocumentEndpoints.ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null)
            {
                httpContext.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return;
            }
            if (await documents.FindByIdAsync(tenant.Current.TenantId, documentId, ct) is null)
            {
                httpContext.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            DocumentCollaborationChangeSubscription subscription;
            try
            {
                subscription = changeFeed.Subscribe(tenant.Current.TenantId, documentId);
            }
            catch (InvalidOperationException exception)
            {
                httpContext.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                await httpContext.Response.WriteAsJsonAsync(new { error = "LiveUpdateCapacityReached", message = exception.Message }, ct);
                return;
            }

            await using (subscription)
            {
                httpContext.Response.Headers.CacheControl = "no-cache, no-store";
                httpContext.Response.Headers.Connection = "keep-alive";
                httpContext.Response.ContentType = "text/event-stream";
                await WriteChangedEventAsync(httpContext.Response, ct);

                while (!ct.IsCancellationRequested)
                {
                    using var keepAlive = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    keepAlive.CancelAfter(TimeSpan.FromSeconds(20));
                    try
                    {
                        await subscription.WaitAsync(keepAlive.Token);
                        await WriteChangedEventAsync(httpContext.Response, ct);
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        await httpContext.Response.WriteAsync(": keepalive\n\n", ct);
                        await httpContext.Response.Body.FlushAsync(ct);
                    }
                }
            }
        });

        lease.MapGet("/{documentId:guid}/collaboration/edit-eligibility", async (
            Guid documentId, ITenantContextAccessor tenant, IIdentityResolver identity,
            IDocumentEditAuthorizationService editAuthorization, CancellationToken ct) =>
        {
            var user = await DocumentEndpoints.ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            var decision = await editAuthorization.AuthorizeAsync(
                tenant.Current.TenantId, documentId, user, ct);
            return decision.ReasonCode == "DocumentNotFound"
                ? Results.NotFound()
                : Results.Ok(decision);
        });

        lease.MapPost("/{documentId:guid}/collaboration/edit-lease", async (
            Guid documentId, AcquireDocumentEditLeaseRequest request,
            ITenantContextAccessor tenant, IIdentityResolver identity, IDocumentRepository documents,
            IDocumentEditAuthorizationService editAuthorization,
            IDocumentCollaborationService collaboration, IAuditTrail audit,
            DocumentCollaborationChangeFeed changeFeed, CancellationToken ct) =>
        {
            if (request.SessionId == Guid.Empty || request.BaseDocumentVersionId == Guid.Empty)
                return Results.BadRequest(new { error = "SessionAndBaseVersionRequired" });
            var user = await DocumentEndpoints.ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            var document = await documents.FindByIdAsync(tenant.Current.TenantId, documentId, ct);
            if (document is null) return Results.NotFound();
            var decision = await editAuthorization.AuthorizeAsync(
                tenant.Current.TenantId, documentId, user, ct);
            if (!decision.Allowed)
                return Results.Json(new
                {
                    error = decision.ReasonCode,
                    message = decision.ReasonCode == "WorkflowAssignedToAnotherUser"
                        ? "This document is in workflow and only the current assignee may edit it."
                        : "You are not permitted to edit this document.",
                    workflowNodeName = decision.WorkflowNodeName
                }, statusCode: StatusCodes.Status403Forbidden);
            if (document.CurrentVersionId != request.BaseDocumentVersionId)
                return Results.Conflict(new
                {
                    error = "DocumentVersionChanged",
                    currentDocumentVersionId = document.CurrentVersionId
                });

            var result = await collaboration.AcquireEditLeaseAsync(tenant.Current.TenantId, documentId,
                request.SessionId, user.UserId, user.DisplayName, request.BaseDocumentVersionId,
                decision.WorkflowInstanceId, decision.WorkflowWorkItemId, ct);
            await AppendLeaseAuditAsync(audit, tenant.Current.TenantId, user.UserId,
                result.Outcome == EditLeaseAcquisitionOutcome.HeldByAnotherSession
                    ? AuditAction.DocumentEditLeaseDenied
                    : AuditAction.DocumentEditLeaseAcquired,
                documentId, result.Lease,
                result.Outcome == EditLeaseAcquisitionOutcome.HeldByAnotherSession
                    ? "HeldByAnotherSession" : result.Outcome.ToString(),
                result.Outcome != EditLeaseAcquisitionOutcome.HeldByAnotherSession, ct);
            if (result.Outcome == EditLeaseAcquisitionOutcome.HeldByAnotherSession)
                return Results.Conflict(new
                {
                    error = "DocumentBeingEdited",
                    message = $"{result.Lease.HolderDisplayName} is currently editing. You can continue viewing the document.",
                    activeEditor = result.Lease
                });
            changeFeed.Publish(tenant.Current.TenantId, documentId);
            return Results.Ok(result);
        });

        lease.MapPut("/{documentId:guid}/collaboration/edit-lease/{leaseId:guid}/heartbeat", async (
            Guid documentId, Guid leaseId, DocumentEditLeaseHeartbeatRequest request,
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IDocumentEditAuthorizationService editAuthorization,
            IDocumentCollaborationService collaboration, IAuditTrail audit,
            DocumentCollaborationChangeFeed changeFeed, CancellationToken ct) =>
        {
            if (request.SessionId == Guid.Empty)
                return Results.BadRequest(new { error = "SessionIdRequired" });
            var user = await DocumentEndpoints.ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            var decision = await editAuthorization.AuthorizeAsync(
                tenant.Current.TenantId, documentId, user, ct);
            if (!decision.Allowed)
            {
                var released = await collaboration.ReleaseEditLeaseAsync(tenant.Current.TenantId, documentId, leaseId,
                    request.SessionId, user.UserId, "LostEligibility", ct);
                if (released)
                {
                    await AppendLeaseAuditAsync(audit, tenant.Current.TenantId, user.UserId,
                        AuditAction.DocumentEditLeaseReleased, documentId, null,
                        "LostEligibility", true, ct, leaseId);
                    changeFeed.Publish(tenant.Current.TenantId, documentId);
                }
                return Results.Conflict(new { error = "EditEligibilityLost", reason = decision.ReasonCode });
            }
            var lease = await collaboration.HeartbeatEditLeaseAsync(tenant.Current.TenantId, documentId,
                leaseId, request.SessionId, user.UserId, ct);
            var contextMatches = lease is not null && (decision.Mode switch
            {
                DocumentEditAuthorizationMode.WorkflowTask =>
                    lease.WorkflowInstanceId == decision.WorkflowInstanceId &&
                    lease.WorkflowWorkItemId == decision.WorkflowWorkItemId,
                DocumentEditAuthorizationMode.RepositoryPermission =>
                    lease.WorkflowInstanceId is null && lease.WorkflowWorkItemId is null,
                _ => false
            });
            if (lease is not null && !contextMatches)
            {
                await collaboration.ReleaseEditLeaseAsync(tenant.Current.TenantId, documentId, leaseId,
                    request.SessionId, user.UserId, "LostEligibility", ct);
                changeFeed.Publish(tenant.Current.TenantId, documentId);
            }
            return lease is null || !contextMatches
                ? Results.Conflict(new { error = "EditLeaseLost" })
                : Results.Ok(lease);
        });

        lease.MapDelete("/{documentId:guid}/collaboration/edit-lease/{leaseId:guid}", async (
            Guid documentId, Guid leaseId,
            [Microsoft.AspNetCore.Mvc.FromBody] ReleaseDocumentEditLeaseRequest request,
            ITenantContextAccessor tenant, IIdentityResolver identity,
            [Microsoft.AspNetCore.Mvc.FromServices] IDocumentCollaborationService collaboration,
            [Microsoft.AspNetCore.Mvc.FromServices] IAuditTrail audit,
            [Microsoft.AspNetCore.Mvc.FromServices] DocumentCollaborationChangeFeed changeFeed,
            CancellationToken ct) =>
        {
            if (request.SessionId == Guid.Empty)
                return Results.BadRequest(new { error = "SessionIdRequired" });
            var user = await DocumentEndpoints.ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            var released = await collaboration.ReleaseEditLeaseAsync(tenant.Current.TenantId, documentId, leaseId,
                request.SessionId, user.UserId, request.Reason ?? "Released", ct);
            if (released)
            {
                await AppendLeaseAuditAsync(audit, tenant.Current.TenantId, user.UserId,
                    AuditAction.DocumentEditLeaseReleased, documentId, null,
                    request.Reason ?? "Released", true, ct, leaseId);
                changeFeed.Publish(tenant.Current.TenantId, documentId);
            }
            return Results.NoContent();
        });

        administration.MapPost("/{documentId:guid}/collaboration/edit-lease/force-release", async (
            Guid documentId, AdminReleaseDocumentEditLeaseRequest request,
            ITenantContextAccessor tenant, IIdentityResolver identity, IDocumentRepository documents,
            IDocumentCollaborationService collaboration, IAuditTrail audit,
            DocumentCollaborationChangeFeed changeFeed, CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            var reason = request.Reason?.Trim();
            if (string.IsNullOrWhiteSpace(reason) || reason.Length is < 5 or > 1000)
                return Results.BadRequest(new { error = "AdministrativeReasonRequired", message = "Enter a reason between 5 and 1,000 characters." });
            if (await documents.FindByIdAsync(tenant.Current.TenantId, documentId, ct) is null)
                return Results.NotFound();
            var released = await collaboration.ForceReleaseActiveEditLeaseAsync(
                tenant.Current.TenantId, documentId, "AdministratorTakeover", ct);
            if (released is null)
                return Results.Conflict(new { error = "NoActiveEditLease", message = "This document no longer has an active edit lock." });
            await AppendLeaseAuditAsync(audit, tenant.Current.TenantId, admin.User.UserId,
                AuditAction.DocumentEditLeaseForcedReleased, documentId, released,
                reason, true, ct);
            changeFeed.Publish(tenant.Current.TenantId, documentId);
            return Results.Ok(new { releasedLease = released, reason });
        });

        administration.MapPost("/{documentId:guid}/collaboration/recover", async (
            Guid documentId, ITenantContextAccessor tenant, IIdentityResolver identity,
            IDocumentRepository documents, IDocumentCollaborationService collaboration,
            IAuditTrail audit, DocumentCollaborationChangeFeed changeFeed, CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            if (await documents.FindByIdAsync(tenant.Current.TenantId, documentId, ct) is null)
                return Results.NotFound();
            var recovered = await collaboration.RecoverStaleAsync(tenant.Current.TenantId, documentId, ct);
            await audit.AppendAsync(new(Guid.NewGuid(), tenant.Current.TenantId, admin.User.UserId,
                AuditAction.DocumentCollaborationRecovered, "Document", documentId.ToString(), true, null,
                new Dictionary<string, string>
                {
                    ["expiredViewerSessions"] = recovered.ExpiredViewerSessions.ToString(),
                    ["expiredEditLeases"] = recovered.ExpiredEditLeases.ToString()
                }, DateTimeOffset.UtcNow), ct);
            if (recovered.ExpiredViewerSessions > 0 || recovered.ExpiredEditLeases > 0)
                changeFeed.Publish(tenant.Current.TenantId, documentId);
            return Results.Ok(recovered);
        });
    }

    private static object ToResponse(DocumentCollaborationStatus status, ApplicationUser currentUser)
    {
        var otherViewers = status.Viewers
            .Where(viewer => !string.Equals(viewer.UserId, currentUser.UserId, StringComparison.Ordinal))
            .GroupBy(viewer => viewer.UserId, StringComparer.Ordinal)
            .Select(group => new
            {
                userId = group.Key,
                displayName = group.First().DisplayName,
                sessionCount = group.Count(),
                lastHeartbeatAt = group.Max(value => value.LastHeartbeatAt)
            })
            .ToArray();
        return new
        {
            otherViewerCount = otherViewers.Length,
            otherViewers,
            activeEditor = status.ActiveEditor
        };
    }

    private static async Task WriteChangedEventAsync(HttpResponse response, CancellationToken cancellationToken)
    {
        await response.WriteAsync("retry: 3000\n", cancellationToken);
        await response.WriteAsync("event: changed\n", cancellationToken);
        await response.WriteAsync($"data: {JsonSerializer.Serialize(new { changed = true })}\n\n", cancellationToken);
        await response.Body.FlushAsync(cancellationToken);
    }

    private static ValueTask AppendLeaseAuditAsync(
        IAuditTrail audit, string tenantId, string userId, string action,
        Guid documentId, DocumentEditLease? lease, string reason, bool succeeded,
        CancellationToken cancellationToken, Guid? leaseId = null) =>
        audit.AppendAsync(new(Guid.NewGuid(), tenantId, userId, action, "Document",
            documentId.ToString(), succeeded, succeeded ? null : reason,
            new Dictionary<string, string>
            {
                ["leaseId"] = (lease?.LeaseId ?? leaseId)?.ToString() ?? string.Empty,
                ["holderUserId"] = lease?.HolderUserId ?? string.Empty,
                ["holderDisplayName"] = lease?.HolderDisplayName ?? string.Empty,
                ["workflowInstanceId"] = lease?.WorkflowInstanceId?.ToString() ?? string.Empty,
                ["workflowWorkItemId"] = lease?.WorkflowWorkItemId?.ToString() ?? string.Empty,
                ["reason"] = reason
            }, DateTimeOffset.UtcNow), cancellationToken);
}
