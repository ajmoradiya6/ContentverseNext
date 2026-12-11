using Contentverse.Modules.Identity;
using Contentverse.Modules.Repository;
using Contentverse.Modules.Workflows;
using Contentverse.Modules.Tenancy;

namespace Contentverse.Api;

internal enum DocumentEditAuthorizationMode
{
    RepositoryPermission,
    WorkflowTask
}

internal sealed record DocumentEditAuthorizationDecision(
    bool Allowed,
    string ReasonCode,
    DocumentEditAuthorizationMode? Mode = null,
    Guid? WorkflowInstanceId = null,
    Guid? WorkflowWorkItemId = null,
    string? WorkflowNodeName = null);

internal interface IDocumentEditAuthorizationService
{
    ValueTask<DocumentEditAuthorizationDecision> AuthorizeAsync(
        string tenantId, Guid documentId, ApplicationUser user,
        CancellationToken cancellationToken = default);
}

internal sealed class DocumentEditAuthorizationService(
    IDocumentRepository documents,
    IRepositoryPermissionRepository permissions,
    IWorkflowRuntimeRepository workflows) : IDocumentEditAuthorizationService
{
    public async ValueTask<DocumentEditAuthorizationDecision> AuthorizeAsync(
        string tenantId, Guid documentId, ApplicationUser user,
        CancellationToken cancellationToken = default)
    {
        var document = await documents.FindByIdAsync(tenantId, documentId, cancellationToken);
        if (document?.RoomId is not Guid roomId)
            return new(false, "DocumentNotFound");

        var workflow = await workflows.FindForDocumentAsync(tenantId, documentId, cancellationToken);
        if (workflow?.Instance.Status == WorkflowInstanceStatus.Running)
        {
            if (!user.Permissions.Any(value =>
                    value.Equals(WorkflowPermissionCodes.ParticipateInTasks, StringComparison.OrdinalIgnoreCase)))
                return new(false, "WorkflowParticipationPermissionRequired");

            var roles = ActorRoles(user);
            foreach (var candidate in workflow.WorkItems.Where(item =>
                         item.Status == WorkflowWorkItemStatus.Open && item.DocumentId == documentId))
            {
                var assigned = await workflows.FindMyOpenTaskAsync(
                    tenantId, candidate.WorkItemId, user.UserId, user.CanonicalUserId, roles,
                    cancellationToken);
                if (assigned is not null)
                    return new(true, "ActiveWorkflowAssignee", DocumentEditAuthorizationMode.WorkflowTask,
                        workflow.Instance.WorkflowInstanceId, assigned.WorkItemId, assigned.NodeName);
            }

            return new(false, "WorkflowAssignedToAnotherUser", WorkflowNodeName: workflow.Instance.CurrentNodeName);
        }

        if (workflow?.Instance.Status == WorkflowInstanceStatus.Failed)
            return new(false, "WorkflowRequiresAdministratorRecovery",
                WorkflowNodeName: workflow.Instance.CurrentNodeName);

        var hasModify = await RepositoryAuthorization.HasPermissionAsync(
            permissions, tenantId, roomId, document.FolderId, user,
            RepositoryPermissionCodes.Modify, cancellationToken);
        return hasModify
            ? new(true, "RepositoryModifyPermission", DocumentEditAuthorizationMode.RepositoryPermission)
            : new(false, "RepositoryModifyPermissionRequired");
    }

    private static IReadOnlySet<string> ActorRoles(ApplicationUser user) =>
        user.Roles.Concat(user.AccessProfiles.SelectMany(profile =>
                new[] { profile.ProfileCode, profile.DisplayName }))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
}

internal sealed class DocumentEditLeaseFilter : IEndpointFilter
{
    internal const string DecisionItemKey = "Contentverse.DocumentEditAuthorization";

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var tenant = http.RequestServices.GetRequiredService<ITenantContextAccessor>();
        var identity = http.RequestServices.GetRequiredService<IIdentityResolver>();
        var authorization = http.RequestServices.GetRequiredService<IDocumentEditAuthorizationService>();
        var collaboration = http.RequestServices.GetRequiredService<IDocumentCollaborationService>();

        if (!http.Request.RouteValues.TryGetValue("documentId", out var value) ||
            !Guid.TryParse(value?.ToString(), out var documentId))
            throw new InvalidOperationException("Document edit lease enforcement requires a documentId route value.");

        var user = await DocumentEndpoints.ResolveActiveUserAsync(tenant, identity, http.RequestAborted);
        if (user is null) return Results.Unauthorized();
        var decision = await authorization.AuthorizeAsync(
            tenant.Current.TenantId, documentId, user, http.RequestAborted);
        if (!decision.Allowed)
            return Results.Json(new
            {
                error = decision.ReasonCode,
                message = EditDeniedMessage(decision.ReasonCode),
                workflowNodeName = decision.WorkflowNodeName
            }, statusCode: StatusCodes.Status403Forbidden);

        if (!Guid.TryParse(http.Request.Headers["X-Document-Edit-Lease-Id"], out var leaseId) ||
            !Guid.TryParse(http.Request.Headers["X-Document-Session-Id"], out var sessionId))
            return Results.Conflict(new
            {
                error = "DocumentEditLeaseRequired",
                message = "Acquire the document edit lease before making changes."
            });

        var lease = await collaboration.FindOwnedActiveEditLeaseAsync(
            tenant.Current.TenantId, documentId, leaseId, sessionId, user.UserId, http.RequestAborted);
        if (lease is null)
            return Results.Conflict(new
            {
                error = "DocumentEditLeaseLost",
                message = "Your editing session expired or no longer owns this document."
            });

        var contextMatches = decision.Mode switch
        {
            DocumentEditAuthorizationMode.WorkflowTask =>
                lease.WorkflowInstanceId == decision.WorkflowInstanceId &&
                lease.WorkflowWorkItemId == decision.WorkflowWorkItemId,
            DocumentEditAuthorizationMode.RepositoryPermission =>
                lease.WorkflowInstanceId is null && lease.WorkflowWorkItemId is null,
            _ => false
        };
        if (!contextMatches)
            return Results.Conflict(new
            {
                error = "DocumentEditContextChanged",
                message = "The workflow or editing context changed. Re-enter edit mode to continue."
            });

        http.Items[DecisionItemKey] = decision;
        return await next(context);
    }

    private static string EditDeniedMessage(string reason) => reason switch
    {
        "WorkflowAssignedToAnotherUser" => "This document is in workflow and only the current assignee may edit it.",
        "WorkflowParticipationPermissionRequired" => "Workflow participation permission is required to edit this task.",
        "WorkflowRequiresAdministratorRecovery" => "This workflow must be recovered before document editing can continue.",
        _ => "You are not permitted to edit this document."
    };
}

internal static class DocumentEditLeaseFilterExtensions
{
    internal static RouteGroupBuilder RequireDocumentEditLease(this RouteGroupBuilder group) =>
        group.AddEndpointFilter<DocumentEditLeaseFilter>();

    internal static RouteHandlerBuilder RequireDocumentEditLease(this RouteHandlerBuilder endpoint) =>
        endpoint.AddEndpointFilter<DocumentEditLeaseFilter>();
}
