using Contentverse.Api.Infrastructure;
using Contentverse.Modules.Audit;
using Contentverse.Modules.DocumentTypes;
using Contentverse.Modules.Identity;
using Contentverse.Modules.Licensing;
using Contentverse.Modules.Repository;
using Contentverse.Modules.Tenancy;
using Contentverse.Modules.Viewer;
using Contentverse.Modules.Workflows;

namespace Contentverse.Api;

internal static class WorkflowRuntimeEndpoints
{
    public static void MapWorkflowRuntimeEndpoints(this WebApplication app, IConfiguration configuration)
    {
        var tasks = app.MapGroup("/api/tasks").RequireAuthorizationIfKeycloak(configuration);
        var operations = app.MapGroup("/admin/workflow-runtime").RequireAuthorizationIfKeycloak(configuration);
        var readDocuments = app.MapGroup("/api/documents").RequireAuthorizationIfKeycloak(configuration)
            .RequireRepositoryDocumentPermission(RepositoryPermissionCodes.Read);
        var modifyDocuments = app.MapGroup("/api/documents").RequireAuthorizationIfKeycloak(configuration)
            .RequireRepositoryDocumentPermission(RepositoryPermissionCodes.Modify);

        operations.MapGet("/notification-templates", async (
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IWorkflowRuntimeRepository runtime, CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(tenant, identity, ct);
            return admin.User is null
                ? admin.Error!
                : Results.Ok(await runtime.ListNotificationTemplatesAsync(tenant.Current.TenantId, ct));
        });

        operations.MapPut("/notification-templates/{templateKey}", async (
            string templateKey, SaveNotificationTemplateRequest request,
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IWorkflowRuntimeRepository runtime, CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            var value = await runtime.SaveNotificationTemplateAsync(new(
                tenant.Current.TenantId, templateKey, request.Name, request.SubjectTemplate,
                request.BodyTemplate, request.BodyFormat, request.RowVersion, admin.User.UserId), ct);
            return Results.Ok(value);
        });

        operations.MapGet("/instances", async (
            string? status, ITenantContextAccessor tenant, IIdentityResolver identity,
            IWorkflowRuntimeRepository runtime, CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            WorkflowInstanceStatus? parsed = null;
            if (!string.IsNullOrWhiteSpace(status))
            {
                if (!Enum.TryParse<WorkflowInstanceStatus>(status, true, out var concreteStatus))
                    return Results.BadRequest(new { error = "WorkflowInstanceStatusInvalid" });
                parsed = concreteStatus;
            }
            return Results.Ok(await runtime.ListInstancesAsync(tenant.Current.TenantId, parsed, ct));
        });

        operations.MapGet("/health", async (
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IWorkflowRuntimeRepository runtime, CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(tenant, identity, ct);
            return admin.User is null
                ? admin.Error!
                : Results.Ok(await runtime.GetRuntimeHealthAsync(tenant.Current.TenantId, ct));
        });

        operations.MapGet("/automation-health", async (
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IUnifiedDocumentWorkflowRepository workflows, CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(tenant, identity, ct);
            return admin.User is null
                ? admin.Error!
                : Results.Ok(await workflows.GetAutomationHealthAsync(
                    tenant.Current.TenantId, ct));
        });

        operations.MapGet("/pilot-metrics", async (
            DateTimeOffset? from, DateTimeOffset? to,
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IUnifiedDocumentWorkflowRepository workflows, IAuditTrail audit,
            CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            var windowTo = (to ?? DateTimeOffset.UtcNow).ToUniversalTime();
            var windowFrom = (from ?? windowTo.AddDays(-30)).ToUniversalTime();
            if (windowFrom >= windowTo || windowTo > DateTimeOffset.UtcNow.AddMinutes(5)
                || windowTo - windowFrom > TimeSpan.FromDays(366))
                return Results.BadRequest(new { error = "WorkflowPilotMetricsWindowInvalid" });
            var value = await workflows.GetPilotMetricsAsync(
                tenant.Current.TenantId, windowFrom, windowTo, ct);
            await audit.AppendAsync(new(Guid.NewGuid(), tenant.Current.TenantId,
                admin.User.UserId, AuditAction.WorkflowPilotMetricsViewed,
                "WorkflowPilotMetrics", null, true, null,
                new Dictionary<string, string>
                {
                    ["windowFrom"] = windowFrom.ToString("O"),
                    ["windowTo"] = windowTo.ToString("O")
                }, DateTimeOffset.UtcNow), ct);
            return Results.Ok(value);
        });

        operations.MapGet("/automation-jobs", async (
            bool? attentionOnly, int? take,
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IUnifiedDocumentWorkflowRepository workflows, CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            var limit = take ?? 100;
            if (limit is < 1 or > 200)
                return Results.BadRequest(new { error = "WorkflowAutomationJobLimitInvalid" });
            return Results.Ok(await workflows.ListAutomationJobsAsync(
                tenant.Current.TenantId, attentionOnly ?? false, limit, ct));
        });

        operations.MapPost("/automation-jobs/{jobKind}/{jobId:guid}/retry", async (
            string jobKind, Guid jobId, AutomationRecoveryRequest request,
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IUnifiedDocumentWorkflowRepository workflows,
            CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            if (!Enum.TryParse<WorkflowAutomationJobKind>(jobKind, true, out var kind))
                return Results.BadRequest(new { error = "WorkflowAutomationJobKindInvalid" });
            if (string.IsNullOrWhiteSpace(request.Reason))
                return Results.BadRequest(new { error = "WorkflowAutomationRecoveryReasonRequired" });
            var value = await workflows.RepairAutomationJobAsync(new(
                tenant.Current.TenantId, kind, jobId, request.Reason,
                admin.User.UserId), ct);
            if (value is null) return Results.NotFound();
            return Results.Ok(value);
        });

        operations.MapGet("/instances/{instanceId:guid}", async (
            Guid instanceId, ITenantContextAccessor tenant, IIdentityResolver identity,
            IWorkflowRuntimeRepository runtime, CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            var value = await runtime.FindInstanceAsync(tenant.Current.TenantId, instanceId, ct);
            return value is null ? Results.NotFound() : Results.Ok(value);
        });

        operations.MapPost("/instances/{instanceId:guid}/cancel", async (
            Guid instanceId, RuntimeOperationRequest request, ITenantContextAccessor tenant,
            IIdentityResolver identity, IWorkflowRuntimeRepository runtime,
            CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            var value = await runtime.TerminateInstanceAsync(new(
                tenant.Current.TenantId, instanceId, request.RowVersion, admin.User.UserId,
                admin.User.CanonicalUserId, ActorRoles(admin.User), true, request.Reason), ct);
            return Results.Ok(value);
        });

        operations.MapPost("/instances/{instanceId:guid}/retry", async (
            Guid instanceId, RuntimeOperationRequest request, ITenantContextAccessor tenant,
            IIdentityResolver identity, IWorkflowRuntimeRepository runtime,
            CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            var value = await runtime.RetryInstanceAsync(new(
                tenant.Current.TenantId, instanceId, request.RowVersion, admin.User.UserId, request.Reason), ct);
            return Results.Ok(value);
        });

        operations.MapPost("/tasks/{workItemId:guid}/reassign", async (
            Guid workItemId, ReassignTaskRequest request, ITenantContextAccessor tenant,
            IIdentityResolver identity, IWorkflowRuntimeRepository runtime,
            CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            var value = await runtime.ReassignWorkItemAsync(new(
                tenant.Current.TenantId, workItemId, request.AssignedUserId, request.AssignedRole,
                request.RowVersion, admin.User.UserId), ct);
            return Results.Ok(value);
        });

        tasks.MapGet("", async (
            string? status,
            string? queueState,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IWorkflowRuntimeRepository runtime,
            IDocumentAccessPolicy documentAccess,
            CancellationToken ct) =>
        {
            var user = await DocumentEndpoints.ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            WorkflowWorkItemStatus? parsedStatus = WorkflowWorkItemStatus.Open;
            if (string.Equals(status, "all", StringComparison.OrdinalIgnoreCase)) parsedStatus = null;
            else if (!string.IsNullOrWhiteSpace(status))
            {
                if (!Enum.TryParse<WorkflowWorkItemStatus>(status, true, out var concreteStatus))
                    return Results.BadRequest(new { error = "TaskStatusInvalid" });
                parsedStatus = concreteStatus;
            }
            WorkflowTaskQueueState? parsedQueueState = null;
            if (!string.IsNullOrWhiteSpace(queueState))
            {
                if (!Enum.TryParse<WorkflowTaskQueueState>(queueState, true, out var concreteQueueState))
                    return Results.BadRequest(new { error = "TaskQueueStateInvalid" });
                parsedQueueState = concreteQueueState;
            }
            var values = await runtime.ListMyTasksAsync(
                tenant.Current.TenantId,
                user.UserId,
                user.CanonicalUserId,
                ActorRoles(user),
                parsedStatus,
                ct);
            var readable = await documentAccess.FilterReadableAsync(
                tenant.Current.TenantId, values.Select(value => value.DocumentId).Distinct().ToArray(),
                RepositoryAuthorization.DocumentPrincipal(user), ct);
            var visible = values.Where(value => readable.Contains(value.DocumentId));
            return Results.Ok((parsedQueueState is null
                ? visible
                : visible.Where(item => item.QueueState == parsedQueueState)).ToArray());
        });

        tasks.MapPost("/{workItemId:guid}/queue-state", async (
            Guid workItemId,
            UpdateTaskQueueStateRequest request,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IWorkflowRuntimeRepository runtime,
            IDocumentAccessPolicy documentAccess,
            CancellationToken ct) =>
        {
            var user = await DocumentEndpoints.ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            if (!await CanAccessWorkItemAsync(tenant.Current.TenantId, workItemId, user,
                    runtime, documentAccess, ct))
                return RepositoryAuthorization.Denied(RepositoryPermissionCodes.Read);
            if (!Enum.TryParse<WorkflowTaskQueueState>(request.QueueState, true, out var queueState))
                return Results.BadRequest(new { error = "TaskQueueStateInvalid" });
            var value = await runtime.UpdateTaskQueueStateAsync(new(
                tenant.Current.TenantId, workItemId, user.UserId, user.CanonicalUserId,
                ActorRoles(user), queueState, request.RowVersion), ct);
            return Results.Ok(value);
        });

        tasks.MapPost("/bulk/complete", async (
            BulkCompleteTasksRequest request,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IWorkflowRuntimeRepository runtime,
            IDocumentAccessPolicy documentAccess,
            CancellationToken ct) =>
        {
            var user = await DocumentEndpoints.ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            foreach (var item in request.Items)
                if (!await CanAccessWorkItemAsync(tenant.Current.TenantId, item.WorkItemId, user,
                        runtime, documentAccess, ct))
                    return RepositoryAuthorization.Denied(RepositoryPermissionCodes.Read);
            var result = await runtime.CompleteWorkItemsAsync(new(
                tenant.Current.TenantId,
                request.Items.Select(item => new BulkCompleteWorkflowTaskItem(item.WorkItemId, item.RowVersion)).ToArray(),
                user.UserId, user.CanonicalUserId, ActorRoles(user),
                request.Outcome, request.Comment), ct);
            return Results.Ok(result);
        });

        tasks.MapPost("/{workItemId:guid}/signature-evidence", async (
            Guid workItemId,
            RecordTaskSignatureRequest request,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IWorkflowRuntimeRepository runtime,
            IDocumentAccessPolicy documentAccess,
            CancellationToken ct) =>
        {
            var user = await DocumentEndpoints.ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            if (!await CanAccessWorkItemAsync(tenant.Current.TenantId, workItemId, user,
                    runtime, documentAccess, ct))
                return RepositoryAuthorization.Denied(RepositoryPermissionCodes.Read);
            var evidence = await runtime.RecordTaskSignatureAsync(new(
                tenant.Current.TenantId, workItemId, user.UserId, user.CanonicalUserId,
                ActorRoles(user), request.DocumentVersionId, request.ArtifactId,
                request.FieldNames ?? [], request.FieldSnapshot ?? [], request.Intent, request.Outcome, request.RowVersion), ct);
            return Results.Ok(evidence);
        });

        tasks.MapPost("/{workItemId:guid}/requirements/{requirementId:guid}", async (
            Guid workItemId, Guid requirementId, UpdateRequirementRequest request,
            ITenantContextAccessor tenant, IIdentityResolver identity, IWorkflowRuntimeRepository runtime,
            IDocumentAccessPolicy documentAccess, CancellationToken ct) =>
        {
            var user = await DocumentEndpoints.ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            if (!await CanAccessWorkItemAsync(tenant.Current.TenantId, workItemId, user, runtime, documentAccess, ct))
                return RepositoryAuthorization.Denied(RepositoryPermissionCodes.Read);
            await runtime.UpdateRequirementAsync(new(tenant.Current.TenantId, workItemId, requirementId,
                user.UserId, user.CanonicalUserId, ActorRoles(user), request.Action, request.ResponseText,
                request.ContentItemId, request.Reason, request.RowVersion, request.TaskRowVersion, request.DocumentRowVersion), ct);
            return Results.NoContent();
        });

        tasks.MapPost("/{workItemId:guid}/complete", async (
            Guid workItemId,
            CompleteTaskRequest request,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IWorkflowRuntimeRepository runtime,
            IDocumentAccessPolicy documentAccess,
            CancellationToken ct) =>
        {
            var user = await DocumentEndpoints.ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            if (!await CanAccessWorkItemAsync(tenant.Current.TenantId, workItemId, user,
                    runtime, documentAccess, ct))
                return RepositoryAuthorization.Denied(RepositoryPermissionCodes.Read);
            var completed = await runtime.CompleteWorkItemAsync(new(
                tenant.Current.TenantId,
                workItemId,
                user.UserId,
                user.CanonicalUserId,
                ActorRoles(user),
                request.Outcome,
                request.Comment,
                request.RowVersion), ct);
            return Results.Ok(completed);
        });

        tasks.MapPost("/{workItemId:guid}/background-results", async (
            Guid workItemId, BackgroundResultRequest request, ITenantContextAccessor tenant,
            IIdentityResolver identity,IWorkflowRuntimeRepository runtime,IDocumentAccessPolicy documentAccess,CancellationToken ct) =>
        {
            var user=await DocumentEndpoints.ResolveActiveUserAsync(tenant,identity,ct);
            if(user is null)return Results.Unauthorized();
            if(!await CanAccessWorkItemAsync(tenant.Current.TenantId,workItemId,user,runtime,documentAccess,ct))
                return RepositoryAuthorization.Denied(RepositoryPermissionCodes.Read);
            await runtime.ConfirmBackgroundResultAsync(new(new(tenant.Current.TenantId,workItemId,user.UserId,
                user.CanonicalUserId,ActorRoles(user),"Completed",null,request.RowVersion),
                request.JobKind,request.JobId,request.ConfirmedOutcome,request.Evidence),ct);
            return Results.Ok(new { confirmed=true });
        });

        tasks.MapPost("/{workItemId:guid}/comments", async (
            Guid workItemId, AddTaskCommentRequest request,
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IWorkflowRuntimeRepository runtime, IDocumentAccessPolicy documentAccess,
            CancellationToken ct) =>
        {
            var user = await DocumentEndpoints.ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            if (!await CanAccessWorkItemAsync(tenant.Current.TenantId, workItemId, user,
                    runtime, documentAccess, ct))
                return RepositoryAuthorization.Denied(RepositoryPermissionCodes.Read);
            var comment = await runtime.AddCommentAsync(new(
                tenant.Current.TenantId, workItemId, user.UserId, user.CanonicalUserId,
                ActorRoles(user), request.Comment, request.RowVersion), ct);
            return Results.Ok(comment);
        });

        tasks.MapPost("/{workItemId:guid}/attachments", async (
            Guid workItemId,
            HttpRequest request,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IWorkflowRuntimeRepository runtime,
            IDocumentRepository documents,
            IDocumentTypeRepository documentTypes,
            IDocumentAccessPolicy documentAccess,
            IRepositoryPermissionRepository repositoryPermissions,
            IDocumentContentService content,
            IDocumentCapabilityService capabilities,
            ISaasAdministrationRepository saasAccess,
            DeploymentProfile deployment,
            CancellationToken ct) =>
        {
            var user = await DocumentEndpoints.ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            var task = await runtime.FindMyOpenTaskAsync(
                tenant.Current.TenantId, workItemId, user.UserId, user.CanonicalUserId,
                ActorRoles(user), ct);
            if (task is null) return Results.NotFound();
            if (!await documentAccess.CanReadAsync(tenant.Current.TenantId, task.DocumentId,
                    RepositoryAuthorization.DocumentPrincipal(user), ct))
                return RepositoryAuthorization.Denied(RepositoryPermissionCodes.Read);
            var document = await documents.FindByIdAsync(tenant.Current.TenantId, task.DocumentId, ct);
            if (document?.RoomId is not Guid roomId) return Results.NotFound();
            if (!await RepositoryAuthorization.HasPermissionAsync(repositoryPermissions,
                    tenant.Current.TenantId, roomId, document.FolderId, user,
                    RepositoryPermissionCodes.Modify, ct))
                return RepositoryAuthorization.Denied(RepositoryPermissionCodes.Modify);
            if (!await DocumentEndpoints.CanAccessRoomAsync(tenant, user, roomId, saasAccess, deployment, ct))
                return Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden);
            if (!await WorkflowAttachmentPolicy.ResolveAsync(tenant.Current.TenantId, document, documentTypes, ct))
                return Results.Conflict(new { error = "DocumentDoesNotAllowMultipleFiles", message = "This Document Type is configured for a single file." });

            var form = await request.ReadFormAsync(ct);
            var files = form.Files.GetFiles("files");
            if (files.Count == 0 || files.Any(file => file.Length == 0))
                return Results.BadRequest(new { error = "FilesRequired" });
            if (files.Count > 20)
                return Results.BadRequest(new { error = "TaskAttachmentBatchTooLarge", maximumFiles = 20 });
            foreach (var file in files)
            {
                var decision = await capabilities.ResolveAsync(new(
                    tenant.Current.TenantId, roomId, file.FileName, file.ContentType,
                    file.Length, true), ct);
                if (!decision.Actions.Store.Allowed)
                    return DocumentEndpoints.CapabilityDenied(decision.Actions.Store);
            }

            var streams = files.Select(file => file.OpenReadStream()).ToArray();
            try
            {
                var artifacts = files.Select((file, index) => new DocumentArtifactUpload(
                    streams[index], Path.GetFileName(file.FileName),
                    file.ContentType ?? "application/octet-stream", DocumentArtifactType.Original,
                    Ordinal: index)).ToArray();
                var manifest = await content.AddContentItemsAsync(task.DocumentId, new(
                    tenant.Current.TenantId, roomId, task.DocumentId, document.Name,
                    $"Workflow task attachment: {task.NodeName}", user.UserId,
                    artifacts, document.FolderId,
                    WorkflowContentContext: new(task.WorkItemId, files.Count)), ct);
                return Results.Ok(manifest);
            }
            finally
            {
                foreach (var stream in streams) await stream.DisposeAsync();
            }
        }).DisableAntiforgery();

        readDocuments.MapGet("/{documentId:guid}/workflow", async (
            Guid documentId,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IWorkflowRuntimeRepository runtime,
            IDocumentRepository documents,
            ISaasAdministrationRepository saasAccess,
            DeploymentProfile deployment,
            CancellationToken ct) =>
        {
            var user = await DocumentEndpoints.ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            var document = await documents.FindByIdAsync(tenant.Current.TenantId, documentId, ct);
            if (document?.RoomId is not Guid roomId) return Results.NotFound();
            if (!await DocumentEndpoints.CanAccessRoomAsync(
                    tenant, user, roomId, saasAccess, deployment, ct))
                return Results.Json(
                    new { error = "RoomAccessDenied" },
                    statusCode: StatusCodes.Status403Forbidden);
            var value = await runtime.FindForDocumentAsync(
                tenant.Current.TenantId, documentId, ct);
            return value is null ? Results.NoContent() : Results.Ok(FilterComments(value, user));
        }).RequireAuthorizationIfKeycloak(configuration);

        readDocuments.MapGet("/{documentId:guid}/work-panel", async (
            Guid documentId,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IWorkflowRuntimeRepository runtime,
            IDocumentRepository documents,
            IDocumentTypeRepository documentTypes,
            IRepositoryPermissionRepository repositoryPermissions,
            ISaasAdministrationRepository saasAccess,
            DeploymentProfile deployment,
            CancellationToken ct) =>
        {
            var user = await DocumentEndpoints.ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            var document = await documents.FindByIdAsync(tenant.Current.TenantId, documentId, ct);
            if (document?.RoomId is not Guid roomId) return Results.NotFound();
            if (!await DocumentEndpoints.CanAccessRoomAsync(tenant, user, roomId, saasAccess, deployment, ct))
                return Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden);
            var workflow = await runtime.FindForDocumentAsync(tenant.Current.TenantId, documentId, ct);
            if (workflow is null) return Results.NoContent();
            var activeTask = (await runtime.ListMyTasksAsync(
                    tenant.Current.TenantId, user.UserId, user.CanonicalUserId,
                    ActorRoles(user), WorkflowWorkItemStatus.Open, ct))
                .FirstOrDefault(item => item.DocumentId == documentId);
            var schedule = activeTask is null
                ? Array.Empty<WorkflowTaskScheduleItem>()
                : await runtime.ListTaskScheduleAsync(tenant.Current.TenantId, activeTask.WorkItemId, ct);
            var waitingState = activeTask is null && workflow.Instance.Status == WorkflowInstanceStatus.Running
                ? await runtime.FindWaitingStateAsync(
                    tenant.Current.TenantId, workflow.Instance.WorkflowInstanceId, ct)
                : null;
            var assignedUserIds = workflow.WorkItems
                .Where(item => item.Status == WorkflowWorkItemStatus.Open && item.AssignedUserId is not null)
                .Select(item => item.AssignedUserId!)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var memberNames = assignedUserIds.Count == 0
                ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                : (await saasAccess.ListMembersAsync(tenant.Current.TenantId, ct))
                    .Where(member => assignedUserIds.Contains(member.UserId.ToString()))
                    .ToDictionary(member => member.UserId.ToString(), member => member.DisplayName,
                        StringComparer.OrdinalIgnoreCase);
            var pendingTasks = workflow.WorkItems
                .Where(item => item.Status == WorkflowWorkItemStatus.Open)
                .Select(item => new
                {
                    item.WorkItemId,
                    item.NodeName,
                    item.AssignedUserId,
                    AssigneeName = item.AssignedUserId is not null
                                   && memberNames.TryGetValue(item.AssignedUserId, out var displayName)
                        ? displayName
                        : null,
                    item.AssignedRole,
                    item.DueAt,
                    item.IterationNumber
                })
                .ToArray();
            var actorRoles = ActorRoles(user);
            var canShare = await RepositoryAuthorization.HasPermissionAsync(
                repositoryPermissions, tenant.Current.TenantId, roomId, document.FolderId,
                user, RepositoryPermissionCodes.Share, ct);
            var isInitiator = workflow.Instance.StartedBy.Equals(user.UserId, StringComparison.OrdinalIgnoreCase)
                || user.CanonicalUserId is Guid canonical
                   && workflow.Instance.StartedBy.Equals(canonical.ToString(), StringComparison.OrdinalIgnoreCase);
            var isParticipant = isInitiator || workflow.WorkItems.Any(item =>
                item.AssignedUserId?.Equals(user.UserId, StringComparison.OrdinalIgnoreCase) == true
                || item.AssignedRole is not null && actorRoles.Contains(item.AssignedRole));
            var canTerminate = workflow.Instance.Status == WorkflowInstanceStatus.Running && workflow.TerminationPolicy switch
            {
                "TenantAdministrators" => user.CanAdministerTenant(),
                "Initiator" => isInitiator,
                "Participants" => isParticipant,
                _ => false
            };
            workflow = FilterComments(workflow, user);
            return Results.Ok(new
            {
                Workflow = workflow,
                ActiveTask = activeTask,
                TaskSchedule = schedule,
                WaitingState = waitingState,
                BackgroundStopNotice = await runtime.FindBackgroundStopNoticeAsync(tenant.Current.TenantId, workflow.Instance.WorkflowInstanceId, ct),
                BackgroundResults = await runtime.ListBackgroundResultsAsync(tenant.Current.TenantId, workflow.Instance.WorkflowInstanceId, ct),
                CanConfirmBackgroundResults = activeTask is not null && await runtime.IsBackgroundResolutionTaskAsync(tenant.Current.TenantId,workflow.Instance.WorkflowInstanceId,activeTask.NodeId,ct),
                PendingTasks = pendingTasks,
                Requirements = await runtime.ListRequirementProgressAsync(tenant.Current.TenantId,
                    workflow.Instance.WorkflowInstanceId, activeTask?.NodeId, ct),
                CanTerminate = canTerminate,
                CanUseConnectedApps = user.CanManageDocuments() && canShare,
                CanShareConnectedApps = canShare,
                workflow.TerminationReasonRequired,
                SupportingFilesAllowed = await WorkflowAttachmentPolicy.ResolveAsync(
                    tenant.Current.TenantId, document, documentTypes, ct)
            });
        }).RequireAuthorizationIfKeycloak(configuration);

        modifyDocuments.MapPost("/{documentId:guid}/workflow/terminate", async (
            Guid documentId, RuntimeOperationRequest request,
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IWorkflowRuntimeRepository runtime, IDocumentRepository documents,
            ISaasAdministrationRepository saasAccess, DeploymentProfile deployment,
            CancellationToken ct) =>
        {
            var user = await DocumentEndpoints.ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            var document = await documents.FindByIdAsync(tenant.Current.TenantId, documentId, ct);
            if (document?.RoomId is not Guid roomId) return Results.NotFound();
            if (!await DocumentEndpoints.CanAccessRoomAsync(tenant, user, roomId, saasAccess, deployment, ct))
                return Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden);
            var details = await runtime.FindForDocumentAsync(tenant.Current.TenantId, documentId, ct);
            if (details is null) return Results.NotFound();
            var result = await runtime.TerminateInstanceAsync(new(
                tenant.Current.TenantId, details.Instance.WorkflowInstanceId, request.RowVersion,
                user.UserId, user.CanonicalUserId, ActorRoles(user), user.CanAdministerTenant(), request.Reason), ct);
            return Results.Ok(result);
        }).RequireAuthorizationIfKeycloak(configuration);

        readDocuments.MapGet("/{documentId:guid}/workflow-start", async (
            Guid documentId,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IWorkflowRuntimeRepository runtime,
            IDocumentRepository documents,
            ISaasAdministrationRepository saasAccess,
            DeploymentProfile deployment,
            CancellationToken ct) =>
        {
            var user = await DocumentEndpoints.ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            var document = await documents.FindByIdAsync(tenant.Current.TenantId, documentId, ct);
            if (document?.RoomId is not Guid roomId) return Results.NotFound();
            if (!await DocumentEndpoints.CanAccessRoomAsync(tenant, user, roomId, saasAccess, deployment, ct))
                return Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden);
            var value = await runtime.FindStartEligibilityAsync(tenant.Current.TenantId, documentId, ct);
            if (value is null) return Results.NoContent();
            return Results.Ok(new
            {
                value.DocumentId, value.WorkflowId, value.WorkflowVersionNumber, value.WorkflowName,
                value.TriggerMode, value.TriggerSummary, value.ManualStartPermission,
                value.HasStarted, value.WorkflowInstanceId,
                CanStartManually = value.TriggerMode == WorkflowTriggerMode.Manual
                    && !value.HasStarted && CanStartManually(user, value.ManualStartPermission)
            });
        }).RequireAuthorizationIfKeycloak(configuration);

        modifyDocuments.MapPost("/{documentId:guid}/workflow-start", async (
            Guid documentId,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IWorkflowRuntimeRepository runtime,
            IDocumentRepository documents,
            ISaasAdministrationRepository saasAccess,
            DeploymentProfile deployment,
            CancellationToken ct) =>
        {
            var user = await DocumentEndpoints.ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            var document = await documents.FindByIdAsync(tenant.Current.TenantId, documentId, ct);
            if (document?.RoomId is not Guid roomId || document.DocumentTypeId is not Guid documentTypeId)
                return Results.NotFound();
            if (!await DocumentEndpoints.CanAccessRoomAsync(tenant, user, roomId, saasAccess, deployment, ct))
                return Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden);
            var eligibility = await runtime.FindStartEligibilityAsync(tenant.Current.TenantId, documentId, ct);
            if (eligibility is null) return Results.BadRequest(new { error = "WorkflowNotAssigned", message = "This Document Type has no assigned workflow." });
            if (eligibility.HasStarted) return Results.Conflict(new { error = "WorkflowAlreadyStarted", message = "This document already has a workflow instance." });
            if (eligibility.TriggerMode != WorkflowTriggerMode.Manual)
                return Results.BadRequest(new { error = "WorkflowManualStartUnavailable", message = "This workflow is configured for automatic or conditional start." });
            if (!CanStartManually(user, eligibility.ManualStartPermission))
                return Results.Json(new { error = "WorkflowStartPermissionRequired" }, statusCode: StatusCodes.Status403Forbidden);
            var instance = await runtime.StartForDocumentAsync(new(
                tenant.Current.TenantId, roomId, documentId, document.Name, documentTypeId,
                user.UserId, WorkflowStartSource.Manual), ct);
            return instance is null
                ? Results.BadRequest(new { error = "WorkflowManualStartUnavailable" })
                : Results.Ok(instance);
        }).RequireAuthorizationIfKeycloak(configuration);
    }

    private static bool CanStartManually(ApplicationUser user, WorkflowManualStartPermission permission)
        => permission switch
        {
            WorkflowManualStartPermission.DocumentManagers => user.CanManageDocuments(),
            WorkflowManualStartPermission.TenantAdministrators => user.CanAdministerTenant(),
            _ => true
        };

    private static IReadOnlySet<string> ActorRoles(ApplicationUser user)
        => user.Roles
            .Concat(user.AccessProfiles.SelectMany(profile =>
                new[] { profile.ProfileCode, profile.DisplayName }))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static async ValueTask<bool> CanAccessWorkItemAsync(
        string tenantId,
        Guid workItemId,
        ApplicationUser user,
        IWorkflowRuntimeRepository runtime,
        IDocumentAccessPolicy documentAccess,
        CancellationToken cancellationToken)
    {
        var task = await runtime.FindMyOpenTaskAsync(
            tenantId, workItemId, user.UserId, user.CanonicalUserId,
            ActorRoles(user), cancellationToken);
        return task is not null && await documentAccess.CanReadAsync(
            tenantId, task.DocumentId, RepositoryAuthorization.DocumentPrincipal(user), cancellationToken);
    }

    internal static WorkflowInstanceDetails FilterComments(WorkflowInstanceDetails details, ApplicationUser user)
    {
        var roles = ActorRoles(user);
        var participant = details.Instance.StartedBy.Equals(user.UserId, StringComparison.OrdinalIgnoreCase)
            || user.CanonicalUserId is Guid canonical
               && details.Instance.StartedBy.Equals(canonical.ToString(), StringComparison.OrdinalIgnoreCase)
            || details.WorkItems.Any(item =>
                item.AssignedUserId?.Equals(user.UserId, StringComparison.OrdinalIgnoreCase) == true
                || item.AssignedRole is not null && roles.Contains(item.AssignedRole));
        var administrator = user.CanAdministerTenant();
        return details with
        {
            WorkItems = details.WorkItems.Select(item => CanSeeComment(
                    item.CommentVisibility, participant, administrator)
                ? item
                : item with { Comment = null }).ToArray(),
            Comments = details.Comments?.Where(comment => CanSeeComment(
                comment.Visibility, participant, administrator)).ToArray()
        };
    }

    private static bool CanSeeComment(string visibility, bool participant, bool administrator) =>
        visibility switch
        {
            "AllDocumentUsers" => true,
            "AdministratorsOnly" => administrator,
            "ParticipantsAndAdministrators" => participant || administrator,
            _ => participant
        };

    internal sealed record CompleteTaskRequest(
        string Outcome,
        string? Comment,
        long RowVersion);
    internal sealed record UpdateRequirementRequest([property: System.Text.Json.Serialization.JsonRequired] WorkflowRequirementAction Action, string? ResponseText,
        Guid? ContentItemId, string? Reason,
        [property: System.Text.Json.Serialization.JsonRequired] long RowVersion,
        [property: System.Text.Json.Serialization.JsonRequired] long TaskRowVersion,
        [property: System.Text.Json.Serialization.JsonRequired] long DocumentRowVersion);
    internal sealed record AddTaskCommentRequest(string Comment, long RowVersion);
    internal sealed record UpdateTaskQueueStateRequest(string QueueState, long RowVersion);
    internal sealed record BulkCompleteTaskItemRequest(Guid WorkItemId, long RowVersion);
    internal sealed record BulkCompleteTasksRequest(
        IReadOnlyList<BulkCompleteTaskItemRequest> Items,
        string Outcome,
        string? Comment);
    internal sealed record RecordTaskSignatureRequest(
        Guid DocumentVersionId,
        Guid ArtifactId,
        IReadOnlyList<string>? FieldNames,
        IReadOnlyList<WorkflowSignatureFieldSnapshot>? FieldSnapshot,
        string Intent,
        string Outcome,
        long RowVersion);

    internal sealed record RuntimeOperationRequest(long RowVersion, string? Reason);
    internal sealed record AutomationRecoveryRequest(string Reason);
    internal sealed record BackgroundResultRequest(string JobKind,Guid JobId,string ConfirmedOutcome,string Evidence,long RowVersion);
    internal sealed record ReassignTaskRequest(string? AssignedUserId, string? AssignedRole, long RowVersion);
    internal sealed record SaveNotificationTemplateRequest(
        string Name, string SubjectTemplate, string BodyTemplate, string BodyFormat, long? RowVersion);

}
