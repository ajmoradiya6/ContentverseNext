using System.Net;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Xml;
using Contentverse.Modules.Audit;
using Contentverse.Modules.Configuration;
using Contentverse.Modules.DocumentTypes;
using Contentverse.Modules.Notifications;
using Contentverse.Modules.Workflows;
using Npgsql;
using NpgsqlTypes;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed partial class PostgreSqlWorkflowRuntimeRepository(
    NpgsqlDataSource dataSource,
    IWorkflowCapabilityProtector? configuredCapabilityProtector = null) : IWorkflowRuntimeRepository
{
    private readonly IWorkflowCapabilityProtector capabilityProtector =
        configuredCapabilityProtector ?? new EphemeralWorkflowCapabilityProtector();
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    public async ValueTask<WorkflowInstance?> StartForDocumentAsync(
        StartDocumentWorkflowCommand value,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        var existing = await ReadInstanceAsync(
            connection, transaction, value.TenantId, value.DocumentId, cancellationToken);
        if (existing is not null)
        {
            await transaction.CommitAsync(cancellationToken);
            return existing;
        }

        const string assignmentSql = """
            SELECT d.selected_workflow_id, d.selected_workflow_version_number, v.name, v.graph_json
            FROM documents d
            JOIN document_type_workflow_assignments a
              ON a.document_type_id = d.document_type_id
             AND a.workflow_id = d.selected_workflow_id
            JOIN workflows w
              ON w.workflow_id = a.workflow_id AND w.tenant_id = d.tenant_id
            JOIN workflow_versions v
              ON v.workflow_id = d.selected_workflow_id
             AND v.version_number = d.selected_workflow_version_number
            WHERE d.tenant_id = @tenant AND d.document_id = @document
              AND d.room_id = @room AND d.document_type_id = @document_type
              AND v.version_status IN ('Active', 'Superseded')
            FOR SHARE OF d, a, w, v
            """;
        await using var assignment = new NpgsqlCommand(assignmentSql, connection, transaction);
        assignment.Parameters.AddWithValue("tenant", value.TenantId);
        assignment.Parameters.AddWithValue("document", value.DocumentId);
        assignment.Parameters.AddWithValue("room", value.RoomId);
        assignment.Parameters.AddWithValue("document_type", value.DocumentTypeId);

        Guid workflowId;
        int version;
        string workflowName;
        WorkflowGraphDefinition graph;
        await using (var reader = await assignment.ExecuteReaderAsync(cancellationToken))
        {
            if (!await reader.ReadAsync(cancellationToken))
            {
                await reader.CloseAsync();
                await transaction.CommitAsync(cancellationToken);
                return null;
            }
            workflowId = reader.GetGuid(0);
            version = reader.GetInt32(1);
            workflowName = reader.GetString(2);
            graph = JsonSerializer.Deserialize<WorkflowGraphDefinition>(reader.GetString(3), JsonOptions)
                ?? throw new WorkflowRuntimeException("WorkflowGraphInvalid", "The activated workflow graph could not be read.");
        }

        var start = graph.Nodes.SingleOrDefault(node => node.NodeType == WorkflowNodeType.Start)
            ?? throw new WorkflowRuntimeException("WorkflowStartMissing", "The activated workflow does not contain one start node.");
        var trigger = WorkflowTriggerPolicy.FromGraph(graph);
        if (value.Source == WorkflowStartSource.DocumentCreated && trigger.Mode == WorkflowTriggerMode.Manual
            || value.Source == WorkflowStartSource.Manual && trigger.Mode != WorkflowTriggerMode.Manual)
        {
            await transaction.CommitAsync(cancellationToken);
            return null;
        }
        if (trigger.Mode == WorkflowTriggerMode.Conditional)
        {
            var context = await ReadDocumentContextAsync(
                connection, transaction, value.TenantId, value.DocumentId, value.StartedBy, cancellationToken);
            if (!WorkflowDecisionEvaluator.Evaluate(trigger.Condition, context))
            {
                await transaction.CommitAsync(cancellationToken);
                return null;
            }
        }
        var instanceId = Guid.NewGuid();
        await using (var insert = new NpgsqlCommand("""
            INSERT INTO workflow_instances (
                workflow_instance_id, tenant_id, room_id, document_id, document_type_id,
                workflow_id, workflow_version_number, workflow_name, document_name,
                status, current_node_id, current_node_name, current_stage_key,
                current_stage_name, started_by)
            VALUES (
                @id, @tenant, @room, @document, @document_type,
                @workflow, @version, @workflow_name, @document_name,
                'Running', @node, @node_name, @stage_key, @stage_name, @user)
            ON CONFLICT (tenant_id, document_id)
                WHERE status IN ('Running', 'Failed')
            DO NOTHING
            """, connection, transaction))
        {
            insert.Parameters.AddWithValue("id", instanceId);
            insert.Parameters.AddWithValue("tenant", value.TenantId);
            insert.Parameters.AddWithValue("room", value.RoomId);
            insert.Parameters.AddWithValue("document", value.DocumentId);
            insert.Parameters.AddWithValue("document_type", value.DocumentTypeId);
            insert.Parameters.AddWithValue("workflow", workflowId);
            insert.Parameters.AddWithValue("version", version);
            insert.Parameters.AddWithValue("workflow_name", workflowName);
            insert.Parameters.AddWithValue("document_name", value.DocumentName);
            insert.Parameters.AddWithValue("node", start.NodeId);
            insert.Parameters.AddWithValue("node_name", start.Name);
            insert.Parameters.AddWithValue("stage_key", StageKey(start));
            insert.Parameters.AddWithValue("stage_name", start.Name);
            insert.Parameters.AddWithValue("user", value.StartedBy);
            if (await insert.ExecuteNonQueryAsync(cancellationToken) == 0)
            {
                var raced = await ReadInstanceAsync(
                    connection, transaction, value.TenantId, value.DocumentId, cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return raced;
            }
        }

        await InsertTransitionAsync(
            connection, transaction, value.TenantId, instanceId, null, null,
            start, "Started", null, null, value.StartedBy, cancellationToken);
        await AdvanceAsync(
            connection, transaction, value.TenantId, instanceId, graph, start,
            null, value.StartedBy, cancellationToken);
        var started = await ReadInstanceAsync(
            connection, transaction, value.TenantId, value.DocumentId, cancellationToken)
            ?? throw new WorkflowConcurrencyException("The Workflow instance disappeared while it was starting.");
        await InsertRuntimeAuditAsync(connection, transaction, value.TenantId, value.StartedBy,
            AuditAction.WorkflowInstanceStarted, "WorkflowInstance", instanceId,
            value.DocumentId, instanceId, start.NodeId,
            new Dictionary<string, string>
            {
                ["workflowId"] = workflowId.ToString(),
                ["workflowVersion"] = version.ToString(),
                ["triggerMode"] = trigger.Mode.ToString(),
                ["startSource"] = value.Source.ToString(),
                ["status"] = started.Status.ToString()
            }, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return started;
    }

    public async ValueTask<bool> QueueDocumentCreatedStartAsync(
        StartDocumentWorkflowCommand value,
        CancellationToken cancellationToken = default)
    {
        var eligibility = await FindStartEligibilityAsync(value.TenantId, value.DocumentId, cancellationToken);
        if (eligibility is null || eligibility.TriggerMode == WorkflowTriggerMode.Manual || eligibility.HasStarted)
            return false;
        await using var command = dataSource.CreateCommand("""
            INSERT INTO workflow_start_requests (
                start_request_id, tenant_id, document_id, requested_by)
            VALUES (@id, @tenant, @document, @user)
            ON CONFLICT (tenant_id, document_id) DO NOTHING
            """);
        command.Parameters.AddWithValue("id", Guid.NewGuid());
        command.Parameters.AddWithValue("tenant", value.TenantId);
        command.Parameters.AddWithValue("document", value.DocumentId);
        command.Parameters.AddWithValue("user", value.StartedBy);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    public async ValueTask<WorkflowStartEligibility?> FindStartEligibilityAsync(
        string tenantId,
        Guid documentId,
        CancellationToken cancellationToken = default)
    {
        await using var command = dataSource.CreateCommand("""
            SELECT d.document_id, d.selected_workflow_id, d.selected_workflow_version_number, v.name,
                   v.graph_json, i.workflow_instance_id
            FROM documents d
            JOIN document_type_workflow_assignments a
              ON a.document_type_id = d.document_type_id
             AND a.workflow_id = d.selected_workflow_id
            JOIN workflows w ON w.tenant_id = d.tenant_id AND w.workflow_id = a.workflow_id
            JOIN workflow_versions v ON v.workflow_id = d.selected_workflow_id
             AND v.version_number = d.selected_workflow_version_number
            LEFT JOIN workflow_instances i ON i.tenant_id = d.tenant_id AND i.document_id = d.document_id
            WHERE d.tenant_id = @tenant AND d.document_id = @document
              AND v.version_status IN ('Active', 'Superseded')
            """);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("document", documentId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        var graph = JsonSerializer.Deserialize<WorkflowGraphDefinition>(reader.GetString(4), JsonOptions)
            ?? throw new WorkflowRuntimeException("WorkflowGraphInvalid", "The activated workflow graph could not be read.");
        var trigger = WorkflowTriggerPolicy.FromGraph(graph);
        var instanceId = reader.IsDBNull(5) ? (Guid?)null : reader.GetGuid(5);
        return new(reader.GetGuid(0), reader.GetGuid(1), reader.GetInt32(2), reader.GetString(3),
            trigger.Mode, trigger.Summary, trigger.ManualStartPermission,
            instanceId is not null, instanceId);
    }

    public async ValueTask<IReadOnlyList<WorkflowWorkItem>> ListMyTasksAsync(
        string tenantId,
        string actorUserId,
        Guid? actorCanonicalUserId,
        IReadOnlySet<string> actorRoles,
        WorkflowWorkItemStatus? status = WorkflowWorkItemStatus.Open,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT wi.work_item_id, wi.workflow_instance_id, wi.document_id, i.document_name,
                   wi.room_id, i.workflow_name, wi.node_id, wi.node_name, wi.node_type,
                   wi.assigned_user_id, wi.assigned_role, wi.status, wi.created_at, wi.due_at,
                   wi.completed_at, wi.outcome, wi.comment, wi.row_version,
                   i.workflow_id, i.workflow_version_number, wi.queue_state,
                   wi.opened_at, wi.review_marked_at, wi.signature_requirement,
                   wi.required_signature_fields, wi.signature_required_outcomes,
                   wi.rejection_reason_requirement,
                   EXISTS (SELECT 1 FROM workflow_task_signature_evidence e WHERE e.tenant_id = wi.tenant_id AND e.work_item_id = wi.work_item_id),
                   (SELECT e.signed_at FROM workflow_task_signature_evidence e WHERE e.tenant_id = wi.tenant_id AND e.work_item_id = wi.work_item_id),
                   (SELECT e.signed_outcome FROM workflow_task_signature_evidence e WHERE e.tenant_id = wi.tenant_id AND e.work_item_id = wi.work_item_id),
                   wi.iteration_number, wi.work_item_purpose, wi.resume_node_id,
                   wi.request_changes_enabled, wi.request_changes_target, wi.request_changes_target_node_id,
                   wi.allowed_actions, wi.action_labels, wi.comment_visibility, wi.previous_participant_notifications,
                   wi.input_document_version_id, wi.completed_document_version_id,
                   (SELECT step->'configuration'->>'taskInstructions'
                    FROM workflow_versions definition
                    CROSS JOIN LATERAL jsonb_array_elements(definition.graph_json->'nodes') step
                    WHERE definition.workflow_id = i.workflow_id
                      AND definition.version_number = i.workflow_version_number
                      AND step->>'nodeId' = wi.node_id::text LIMIT 1) AS task_instructions
            FROM workflow_work_items wi
            JOIN workflow_instances i
              ON i.tenant_id = wi.tenant_id
             AND i.workflow_instance_id = wi.workflow_instance_id
            WHERE wi.tenant_id = @tenant
              AND (@status IS NULL OR wi.status = @status)
              AND (
                    lower(wi.assigned_user_id) = lower(@user)
                    OR (@canonical IS NOT NULL AND lower(wi.assigned_user_id) = lower(@canonical))
                    OR lower(wi.assigned_role) = ANY(@roles)
                  )
            ORDER BY CASE wi.status WHEN 'Open' THEN 0 ELSE 1 END,
                     wi.due_at NULLS LAST, wi.created_at DESC
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("status", NpgsqlDbType.Text, status is null ? DBNull.Value : status.Value.ToString());
        command.Parameters.AddWithValue("user", actorUserId);
        command.Parameters.AddWithValue("canonical", NpgsqlDbType.Text,
            actorCanonicalUserId is Guid canonical ? canonical.ToString() : DBNull.Value);
        command.Parameters.AddWithValue("roles", actorRoles.Select(role => role.ToLowerInvariant()).ToArray());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var values = new List<WorkflowWorkItem>();
        while (await reader.ReadAsync(cancellationToken)) values.Add(ReadWorkItem(reader));
        return values;
    }

    public async ValueTask<WorkflowWorkItem?> FindMyOpenTaskAsync(
        string tenantId,
        Guid workItemId,
        string actorUserId,
        Guid? actorCanonicalUserId,
        IReadOnlySet<string> actorRoles,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT wi.work_item_id, wi.workflow_instance_id, wi.document_id, i.document_name,
                   wi.room_id, i.workflow_name, wi.node_id, wi.node_name, wi.node_type,
                   wi.assigned_user_id, wi.assigned_role, wi.status, wi.created_at, wi.due_at,
                   wi.completed_at, wi.outcome, wi.comment, wi.row_version,
                   i.workflow_id, i.workflow_version_number, wi.queue_state,
                   wi.opened_at, wi.review_marked_at, wi.signature_requirement,
                   wi.required_signature_fields, wi.signature_required_outcomes,
                   wi.rejection_reason_requirement,
                   EXISTS (SELECT 1 FROM workflow_task_signature_evidence e WHERE e.tenant_id = wi.tenant_id AND e.work_item_id = wi.work_item_id),
                   (SELECT e.signed_at FROM workflow_task_signature_evidence e WHERE e.tenant_id = wi.tenant_id AND e.work_item_id = wi.work_item_id),
                   (SELECT e.signed_outcome FROM workflow_task_signature_evidence e WHERE e.tenant_id = wi.tenant_id AND e.work_item_id = wi.work_item_id),
                   wi.iteration_number, wi.work_item_purpose, wi.resume_node_id,
                   wi.request_changes_enabled, wi.request_changes_target, wi.request_changes_target_node_id,
                   wi.allowed_actions, wi.action_labels, wi.comment_visibility, wi.previous_participant_notifications,
                   wi.input_document_version_id, wi.completed_document_version_id,
                   (SELECT step->'configuration'->>'taskInstructions'
                    FROM workflow_versions definition
                    CROSS JOIN LATERAL jsonb_array_elements(definition.graph_json->'nodes') step
                    WHERE definition.workflow_id = i.workflow_id
                      AND definition.version_number = i.workflow_version_number
                      AND step->>'nodeId' = wi.node_id::text LIMIT 1) AS task_instructions
            FROM workflow_work_items wi
            JOIN workflow_instances i
              ON i.tenant_id = wi.tenant_id
             AND i.workflow_instance_id = wi.workflow_instance_id
            WHERE wi.tenant_id = @tenant AND wi.work_item_id = @id AND wi.status = 'Open'
              AND (
                    lower(wi.assigned_user_id) = lower(@user)
                    OR (@canonical IS NOT NULL AND lower(wi.assigned_user_id) = lower(@canonical))
                    OR lower(wi.assigned_role) = ANY(@roles)
                  )
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("id", workItemId);
        command.Parameters.AddWithValue("user", actorUserId);
        command.Parameters.AddWithValue("canonical", NpgsqlDbType.Text,
            actorCanonicalUserId is Guid canonical ? canonical.ToString() : DBNull.Value);
        command.Parameters.AddWithValue("roles", actorRoles.Select(role => role.ToLowerInvariant()).ToArray());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadWorkItem(reader) : null;
    }

    public async ValueTask<IReadOnlyList<WorkflowTaskScheduleItem>> ListTaskScheduleAsync(
        string tenantId,
        Guid workItemId,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT a.action_type, a.due_at, a.status
            FROM workflow_task_sla_actions a
            JOIN workflow_work_items wi
              ON wi.tenant_id = a.tenant_id
             AND wi.task_group_id = a.task_group_id
            WHERE a.tenant_id = @tenant AND wi.work_item_id = @work_item
              AND a.action_type IN ('Reminder', 'Notify', 'Reassign', 'Escalation',
                                    'AutoApprove', 'AutoReject', 'Terminate')
            ORDER BY a.due_at, a.action_type
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("work_item", workItemId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var values = new List<WorkflowTaskScheduleItem>();
        while (await reader.ReadAsync(cancellationToken))
            values.Add(new(reader.GetString(0), reader.GetFieldValue<DateTimeOffset>(1), reader.GetString(2)));
        return values;
    }

    public async ValueTask<WorkflowWaitingState?> FindWaitingStateAsync(
        string tenantId,
        Guid workflowInstanceId,
        CancellationToken cancellationToken = default)
    {
        await using var command = dataSource.CreateCommand("""
            SELECT action_type, node_name, due_at, iteration_number
            FROM workflow_scheduled_actions
            WHERE tenant_id = @tenant AND workflow_instance_id = @instance
              AND status IN ('Pending', 'Processing')
            ORDER BY due_at, created_at
            LIMIT 1
            """);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("instance", workflowInstanceId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken)
            ? new WorkflowWaitingState(
                reader.GetString(0), reader.GetString(1),
                reader.GetFieldValue<DateTimeOffset>(2), reader.GetInt32(3))
            : null;
    }

    public async ValueTask<WorkflowWorkItem> UpdateTaskQueueStateAsync(
        UpdateWorkflowTaskQueueStateCommand value,
        CancellationToken cancellationToken = default)
    {
        var current = await FindMyOpenTaskAsync(
            value.TenantId, value.WorkItemId, value.ActorUserId,
            value.ActorCanonicalUserId, value.ActorRoles, cancellationToken)
            ?? throw new WorkflowNotFoundException("The workflow task was not found or is not assigned to you.");
        if (current.QueueState == value.QueueState) return current;
        if (current.RowVersion != value.ExpectedRowVersion)
            throw new WorkflowConcurrencyException("The task changed after it was loaded. Refresh before updating it.");

        const string sql = """
            UPDATE workflow_work_items
            SET queue_state = @state,
                opened_at = CASE
                    WHEN @state = 'Opened' THEN COALESCE(opened_at, now())
                    ELSE opened_at
                END,
                review_marked_at = CASE
                    WHEN @state = 'Review' THEN now()
                    WHEN @state = 'Opened' THEN NULL
                    ELSE review_marked_at
                END,
                row_version = row_version + 1
            WHERE tenant_id = @tenant AND work_item_id = @id
              AND status = 'Open' AND row_version = @expected
            """;
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("state", value.QueueState.ToString());
        command.Parameters.AddWithValue("tenant", value.TenantId);
        command.Parameters.AddWithValue("id", value.WorkItemId);
        command.Parameters.AddWithValue("expected", value.ExpectedRowVersion);
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new WorkflowConcurrencyException("The task changed after it was loaded. Refresh before updating it.");
        await InsertRuntimeAuditAsync(connection, transaction, value.TenantId, value.ActorUserId,
            AuditAction.WorkflowTaskQueueStateChanged, "WorkflowWorkItem", value.WorkItemId,
            current.DocumentId, current.WorkflowInstanceId, current.NodeId,
            new Dictionary<string, string> { ["queueState"] = value.QueueState.ToString() },
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return (await FindWorkItemAsync(value.TenantId, value.WorkItemId, cancellationToken))!;
    }

    public async ValueTask<BulkWorkflowTaskCompletionResult> CompleteWorkItemsAsync(
        BulkCompleteWorkflowTasksCommand value,
        CancellationToken cancellationToken = default)
    {
        if (value.Items.Count is < 1 or > 100)
            throw new WorkflowRuntimeException("BulkTaskCountInvalid", "Select between 1 and 100 tasks.");
        if (value.Items.Select(item => item.WorkItemId).Distinct().Count() != value.Items.Count)
            throw new WorkflowRuntimeException("BulkTaskDuplicate", "Each selected task may appear only once.");

        if (string.IsNullOrWhiteSpace(value.Outcome))
            throw new WorkflowRuntimeException("OutcomeRequired", "Choose an outcome.");

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var orderedItems = value.Items.OrderBy(item => item.WorkItemId).ToArray();
        var groupIds = new List<Guid>();
        foreach (var item in orderedItems)
        {
            var groupId = await ReadTaskGroupIdAsync(
                connection, transaction, value.TenantId, item.WorkItemId, cancellationToken);
            if (groupId is Guid id) groupIds.Add(id);
        }
        foreach (var groupId in groupIds.Distinct().OrderBy(id => id))
            _ = await LockTaskGroupAsync(
                connection, transaction, value.TenantId, groupId, cancellationToken);
        var tasks = new List<WorkflowWorkItem>(orderedItems.Length);
        foreach (var item in orderedItems)
        {
            var task = await LockWorkItemAsync(
                connection, transaction, value.TenantId, item.WorkItemId, cancellationToken)
                ?? throw new WorkflowTaskAccessException(
                    "Every selected task must be open and assigned to you or your role.");
            if (task.Status != WorkflowWorkItemStatus.Open
                || !CanAct(task, value.ActorUserId, value.ActorCanonicalUserId, value.ActorRoles))
                throw new WorkflowTaskAccessException(
                    "Every selected task must be open and assigned to you or your role.");
            if (task.RowVersion != item.ExpectedRowVersion)
                throw new WorkflowConcurrencyException($"Task '{task.DocumentName}' changed after it was selected. Refresh before completing the group.");
            tasks.Add(task);
        }

        var normalizedOutcome = value.Outcome.Trim();
        var compatibilityKey = WorkflowBulkTaskValidator.EnsureCompatible(tasks, normalizedOutcome, value.Comment);

        var completedById = new Dictionary<Guid, WorkflowWorkItem>();
        foreach (var task in tasks)
            completedById[task.WorkItemId] = await CompleteWorkItemInTransactionAsync(
                connection, transaction, new(
                    value.TenantId, task.WorkItemId, value.ActorUserId,
                    value.ActorCanonicalUserId, value.ActorRoles, normalizedOutcome,
                    value.Comment, task.RowVersion), cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(value.Items.Select(item => completedById[item.WorkItemId]).ToArray(), compatibilityKey);
    }


    public async ValueTask<WorkflowWorkItem> CompleteWorkItemAsync(
        CompleteWorkflowWorkItemCommand value,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(value.Outcome))
            throw new WorkflowRuntimeException("OutcomeRequired", "Choose an outcome.");

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var completed = await CompleteWorkItemInTransactionAsync(
            connection, transaction, value, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return completed;
    }

    private async ValueTask<WorkflowWorkItem> CompleteWorkItemInTransactionAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        CompleteWorkflowWorkItemCommand value,
        CancellationToken cancellationToken)
    {
        var taskGroup = await LockTaskGroupForWorkItemAsync(
            connection, transaction, value.TenantId, value.WorkItemId, cancellationToken);
        var task = await LockWorkItemAsync(connection, transaction, value.TenantId, value.WorkItemId, cancellationToken)
            ?? throw new WorkflowNotFoundException("The workflow task was not found.");
        if (task.Status != WorkflowWorkItemStatus.Open)
            throw new WorkflowConcurrencyException("This task has already been completed.");
        if (task.RowVersion != value.ExpectedRowVersion)
            throw new WorkflowConcurrencyException("The task changed after it was loaded. Refresh before completing it.");
        if (!CanAct(task, value))
            throw new WorkflowTaskAccessException("This task is assigned to another user or role.");
        var backgroundRuntime=await LoadRuntimeAsync(connection,transaction,value.TenantId,task.WorkflowInstanceId,cancellationToken);
        if(WorkflowBackgroundResolutionPolicy.OwnsRecovery(backgroundRuntime.Graph,task.NodeId)
            && backgroundRuntime.Graph.Nodes.Any(WorkflowAutomaticDeadlinePolicy.IsBackgroundOperation))
            await EnsureNoUncertainBackgroundWorkAsync(connection,transaction,value.TenantId,task.WorkflowInstanceId,cancellationToken);
        var normalizedOutcome = value.Outcome.Trim();
        WorkflowOutcomePolicy.EnsureCompletionAllowed(task, normalizedOutcome, value.Comment);
        await ValidateRequirementTaskCompletionAsync(connection, transaction, value.TenantId, task, normalizedOutcome, value.ActorUserId, cancellationToken);
        if (normalizedOutcome is not ("Rejected" or "ChangesRequested"))
            await ValidateStageRequirementsAsync(connection, transaction, value.TenantId,
                task.WorkflowInstanceId, task.NodeId, cancellationToken);

        Guid? completedDocumentVersionId;
        await using (var update = new NpgsqlCommand("""
            UPDATE workflow_work_items
            SET status = 'Completed', outcome = @outcome, comment = @comment,
                completed_by = @user, completed_at = now(),
                completed_document_version_id = (
                    SELECT current_version_id FROM documents
                    WHERE tenant_id = @tenant AND document_id = @document),
                row_version = row_version + 1
            WHERE tenant_id = @tenant AND work_item_id = @id
              AND status = 'Open' AND row_version = @expected
            RETURNING completed_document_version_id
            """, connection, transaction))
        {
            update.Parameters.AddWithValue("outcome", normalizedOutcome);
            update.Parameters.AddWithValue("comment", NpgsqlDbType.Text, (object?)value.Comment?.Trim() ?? DBNull.Value);
            update.Parameters.AddWithValue("user", value.ActorUserId);
            update.Parameters.AddWithValue("tenant", value.TenantId);
            update.Parameters.AddWithValue("document", task.DocumentId);
            update.Parameters.AddWithValue("id", value.WorkItemId);
            update.Parameters.AddWithValue("expected", value.ExpectedRowVersion);
            var updatedVersion = await update.ExecuteScalarAsync(cancellationToken);
            if (updatedVersion is null)
                throw new WorkflowConcurrencyException("The task changed after it was loaded. Refresh before completing it.");
            completedDocumentVersionId = updatedVersion is Guid versionId ? versionId : null;
        }
        await ResolveTaskNotificationAsync(
            connection, transaction, value.TenantId, value.WorkItemId, cancellationToken);

        var completion = taskGroup is null
            ? new TaskGroupCompletion(true, normalizedOutcome)
            : await EvaluateTaskGroupAsync(connection, transaction, value.TenantId,
                taskGroup, task.NodeType, cancellationToken);
        if (completion.ShouldAdvance)
        {
            var runtime = await LoadRuntimeAsync(
                connection, transaction, value.TenantId, task.WorkflowInstanceId, cancellationToken);
            await RecordRequirementTaskOutcomeAsync(connection, transaction, value.TenantId, runtime.Instance, runtime.Graph, task, completion.Outcome, value.ActorUserId, cancellationToken);
            if (string.Equals(task.PreviousParticipantNotifications, "OnEveryDecision", StringComparison.Ordinal))
                await EnqueuePreviousParticipantNotificationAsync(
                    connection, transaction, value.TenantId, task.WorkflowInstanceId,
                    task.NodeId, task.NodeName, task.IterationNumber, value.ActorUserId, cancellationToken);
            if (task.WorkItemPurpose == "Resubmission")
                await ResumeRequestedChangesAsync(
                    connection, transaction, value.TenantId, task, runtime.Graph,
                    value.ActorUserId, cancellationToken);
            else
            {
                var node = runtime.Graph.Nodes.Single(item => item.NodeId == task.NodeId);
                if (string.Equals(completion.Outcome, "ChangesRequested", StringComparison.OrdinalIgnoreCase))
                    await BeginRequestedChangesIterationAsync(
                        connection, transaction, value.TenantId, task, runtime.Graph, node,
                        value.ActorUserId, value.Comment!.Trim(), cancellationToken);
                else
                    await AdvanceAsync(
                        connection, transaction, value.TenantId, task.WorkflowInstanceId,
                        runtime.Graph, node, completion.Outcome, value.ActorUserId, cancellationToken);
            }
        }
        await ReleaseWorkflowEditLeasesAsync(
            connection, transaction, value.TenantId, task.WorkflowInstanceId,
            "WorkflowTaskCompleted", cancellationToken, value.WorkItemId);
        await InsertRuntimeAuditAsync(connection, transaction, value.TenantId, value.ActorUserId,
            AuditAction.WorkflowTaskCompleted, "WorkflowWorkItem", value.WorkItemId,
            task.DocumentId, task.WorkflowInstanceId, task.NodeId,
            new Dictionary<string, string>
            {
                ["outcome"] = normalizedOutcome,
                ["inputDocumentVersionId"] = task.InputDocumentVersionId?.ToString() ?? string.Empty,
                ["completedDocumentVersionId"] = completedDocumentVersionId?.ToString() ?? string.Empty
            }, cancellationToken);
        return await LockWorkItemAsync(
                   connection, transaction, value.TenantId, value.WorkItemId, cancellationToken)
               ?? throw new WorkflowConcurrencyException("The completed task could not be reloaded.");
    }

    public async ValueTask<WorkflowCommentActivity> AddCommentAsync(
        AddWorkflowCommentCommand value,
        CancellationToken cancellationToken = default)
    {
        var text = value.Comment?.Trim();
        if (string.IsNullOrWhiteSpace(text) || text.Length > 4000)
            throw new WorkflowRuntimeException("WorkflowCommentInvalid", "Enter a comment of 4,000 characters or fewer.");

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var task = await LockWorkItemAsync(connection, transaction, value.TenantId, value.WorkItemId, cancellationToken)
            ?? throw new WorkflowNotFoundException("The workflow task was not found.");
        if (task.Status != WorkflowWorkItemStatus.Open)
            throw new WorkflowConcurrencyException("Comments can only be added to an open task.");
        if (task.RowVersion != value.ExpectedRowVersion)
            throw new WorkflowConcurrencyException("The task changed after it was loaded. Refresh before commenting.");
        if (!CanAct(task, value.ActorUserId, value.ActorCanonicalUserId, value.ActorRoles))
            throw new WorkflowTaskAccessException("This task is assigned to another user or role.");
        var actions = task.AllowedActions?.Count > 0 ? task.AllowedActions : ["Comment"];
        if (!actions.Contains("Comment", StringComparer.OrdinalIgnoreCase))
            throw new WorkflowRuntimeException("WorkflowActionNotAllowed", "Comments are not enabled for this workflow step.");

        var result = new WorkflowCommentActivity(
            Guid.NewGuid(), task.WorkflowInstanceId, task.WorkItemId, task.NodeId, task.NodeName,
            task.IterationNumber, text, task.CommentVisibility, value.ActorUserId, DateTimeOffset.UtcNow);
        await using (var command = new NpgsqlCommand("""
            INSERT INTO workflow_comment_activity (
                comment_id, tenant_id, workflow_instance_id, work_item_id, node_id, node_name,
                iteration_number, comment_text, visibility, created_by, created_at)
            VALUES (@id, @tenant, @instance, @work_item, @node, @node_name,
                    @iteration, @comment, @visibility, @created_by, @created_at)
            """, connection, transaction))
        {
            command.Parameters.AddWithValue("id", result.CommentId);
            command.Parameters.AddWithValue("tenant", value.TenantId);
            command.Parameters.AddWithValue("instance", result.WorkflowInstanceId);
            command.Parameters.AddWithValue("work_item", result.WorkItemId);
            command.Parameters.AddWithValue("node", result.NodeId);
            command.Parameters.AddWithValue("node_name", result.NodeName);
            command.Parameters.AddWithValue("iteration", result.IterationNumber);
            command.Parameters.AddWithValue("comment", result.CommentText);
            command.Parameters.AddWithValue("visibility", result.Visibility);
            command.Parameters.AddWithValue("created_by", result.CreatedBy);
            command.Parameters.AddWithValue("created_at", result.CreatedAt);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        await InsertOperationAsync(connection, transaction, value.TenantId, task.WorkflowInstanceId, task.WorkItemId,
            "CommentAdded", new { }, new { result.CommentId, result.Visibility }, text, value.ActorUserId, cancellationToken);
        await InsertRuntimeAuditAsync(connection, transaction, value.TenantId, value.ActorUserId,
            AuditAction.WorkflowCommentAdded, "WorkflowWorkItem", task.WorkItemId,
            task.DocumentId, task.WorkflowInstanceId, task.NodeId,
            new Dictionary<string, string> { ["visibility"] = result.Visibility }, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return result;
    }

    public async ValueTask<WorkflowTaskSignatureEvidence> RecordTaskSignatureAsync(
        RecordWorkflowTaskSignatureCommand value,
        CancellationToken cancellationToken = default)
    {
        var intent = value.Intent?.Trim();
        if (string.IsNullOrWhiteSpace(intent) || intent.Length > 240)
            throw new WorkflowRuntimeException(
                "WorkflowSignatureIntentInvalid",
                "Confirm your signing intent in 240 characters or fewer.");

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var task = await LockWorkItemAsync(
            connection, transaction, value.TenantId, value.WorkItemId, cancellationToken)
            ?? throw new WorkflowNotFoundException("The workflow task was not found.");
        if (task.Status != WorkflowWorkItemStatus.Open)
            throw new WorkflowConcurrencyException("This task has already been completed.");
        if (task.RowVersion != value.ExpectedRowVersion)
            throw new WorkflowConcurrencyException("The task changed after it was loaded. Refresh before signing it.");
        if (!CanAct(task, value.ActorUserId, value.ActorCanonicalUserId, value.ActorRoles))
            throw new WorkflowTaskAccessException("This task is assigned to another user or role.");
        if (!task.SignatureRequired)
            throw new WorkflowRuntimeException(
                "WorkflowTaskSignatureNotConfigured",
                "This workflow step does not require a governed signature.");
        var signedOutcome = value.Outcome.Trim();
        if (task.NodeType == WorkflowNodeType.Approval && !WorkflowOutcomePolicy.IsApprovalOutcome(signedOutcome)
            || task.NodeType == WorkflowNodeType.HumanTask && !string.Equals(signedOutcome, "Completed", StringComparison.OrdinalIgnoreCase))
            throw new WorkflowRuntimeException("WorkflowSignatureOutcomeInvalid", "Choose the task outcome before signing.");
        if (!WorkflowOutcomePolicy.RequiresSignature(task, signedOutcome))
            throw new WorkflowRuntimeException("WorkflowSignatureOutcomeNotRequired", "This outcome does not require a governed signature.");
        if (task.SignatureSatisfied)
            throw new WorkflowConcurrencyException("This task already has governed signature evidence.");

        var snapshot = value.FieldSnapshot
            .Where(field => !string.IsNullOrWhiteSpace(field.Name))
            .Select(field => field with
            {
                Name = field.Name.Trim(),
                FieldType = field.FieldType.Trim(),
                PageNumber = Math.Max(1, field.PageNumber)
            })
            .GroupBy(field => field.Name, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .Take(100)
            .ToArray();
        var invalidSnapshot = snapshot.FirstOrDefault(field =>
            field.Name.Length > 100 ||
            field.FieldType is not ("SignatureField" or "InitialField") ||
            field.Name.Any(char.IsControl));
        if (invalidSnapshot is not null)
            throw new WorkflowRuntimeException(
                "WorkflowSignatureFieldSnapshotInvalid",
                "The PDF signature field snapshot is invalid. Reload the document and try again.");

        var fields = snapshot.Where(field => field.Completed).Select(field => field.Name).ToArray();
        var missing = task.RequiredSignatureFields
            .Where(required => !snapshot.Any(field =>
                field.Completed && field.Name.Equals(required, StringComparison.OrdinalIgnoreCase)))
            .ToArray();
        if (missing.Length > 0)
            throw new WorkflowRuntimeException(
                "WorkflowSignatureFieldsMissing",
                $"Complete the required signature fields: {string.Join(", ", missing)}.");

        string artifactHash;
        await using (var artifact = new NpgsqlCommand("""
            SELECT lower(o.plaintext_sha256)
            FROM workflow_work_items wi
            JOIN documents d
              ON d.tenant_id = wi.tenant_id AND d.document_id = wi.document_id
            JOIN document_versions v
              ON v.tenant_id = d.tenant_id AND v.version_id = d.current_version_id
            JOIN document_artifacts a
              ON a.tenant_id = v.tenant_id AND a.version_id = v.version_id
             AND a.document_id = d.document_id
            JOIN storage_objects o
              ON o.tenant_id = a.tenant_id AND o.object_id = a.object_id
            WHERE wi.tenant_id = @tenant AND wi.work_item_id = @work_item
              AND v.version_id = @version AND a.artifact_id = @artifact
              AND o.status = 'Available'
            """, connection, transaction))
        {
            artifact.Parameters.AddWithValue("tenant", value.TenantId);
            artifact.Parameters.AddWithValue("work_item", value.WorkItemId);
            artifact.Parameters.AddWithValue("version", value.DocumentVersionId);
            artifact.Parameters.AddWithValue("artifact", value.ArtifactId);
            artifactHash = (string?)await artifact.ExecuteScalarAsync(cancellationToken)
                ?? throw new WorkflowRuntimeException(
                    "WorkflowSignatureArtifactInvalid",
                    "The saved PDF is not the document's current governed version.");
        }

        var evidence = new WorkflowTaskSignatureEvidence(
            Guid.NewGuid(), value.WorkItemId, value.DocumentVersionId, value.ArtifactId,
            artifactHash, value.ActorUserId, intent, signedOutcome, fields, snapshot, DateTimeOffset.UtcNow);
        await using (var insert = new NpgsqlCommand("""
            INSERT INTO workflow_task_signature_evidence (
                signature_evidence_id, tenant_id, work_item_id, workflow_instance_id,
                document_id, document_version_id, artifact_id, artifact_sha256,
                signed_by, intent, signed_outcome, field_names, field_snapshot, signed_at)
            VALUES (@id, @tenant, @work_item, @instance, @document, @version,
                    @artifact, @hash, @signed_by, @intent, @outcome, @fields, @snapshot, @signed_at)
            """, connection, transaction))
        {
            insert.Parameters.AddWithValue("id", evidence.SignatureEvidenceId);
            insert.Parameters.AddWithValue("tenant", value.TenantId);
            insert.Parameters.AddWithValue("work_item", value.WorkItemId);
            insert.Parameters.AddWithValue("instance", task.WorkflowInstanceId);
            insert.Parameters.AddWithValue("document", task.DocumentId);
            insert.Parameters.AddWithValue("version", value.DocumentVersionId);
            insert.Parameters.AddWithValue("artifact", value.ArtifactId);
            insert.Parameters.AddWithValue("hash", artifactHash);
            insert.Parameters.AddWithValue("signed_by", value.ActorUserId);
            insert.Parameters.AddWithValue("intent", intent);
            insert.Parameters.AddWithValue("outcome", signedOutcome);
            insert.Parameters.AddWithValue("fields", fields);
            insert.Parameters.AddWithValue("snapshot", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(snapshot, JsonOptions));
            insert.Parameters.AddWithValue("signed_at", evidence.SignedAt);
            await insert.ExecuteNonQueryAsync(cancellationToken);
        }
        await using (var update = new NpgsqlCommand("""
            UPDATE workflow_work_items SET row_version = row_version + 1
            WHERE tenant_id = @tenant AND work_item_id = @work_item
              AND status = 'Open' AND row_version = @expected
            """, connection, transaction))
        {
            update.Parameters.AddWithValue("tenant", value.TenantId);
            update.Parameters.AddWithValue("work_item", value.WorkItemId);
            update.Parameters.AddWithValue("expected", value.ExpectedRowVersion);
            if (await update.ExecuteNonQueryAsync(cancellationToken) != 1)
                throw new WorkflowConcurrencyException("The task changed while its signature was saved.");
        }
        await InsertRuntimeAuditAsync(connection, transaction, value.TenantId, value.ActorUserId,
            AuditAction.WorkflowTaskSigned, "WorkflowWorkItem", value.WorkItemId,
            task.DocumentId, task.WorkflowInstanceId, task.NodeId,
            new Dictionary<string, string>
            {
                ["signatureEvidenceId"] = evidence.SignatureEvidenceId.ToString(),
                ["documentVersionId"] = evidence.DocumentVersionId.ToString(),
                ["artifactId"] = evidence.ArtifactId.ToString(),
                ["artifactSha256"] = evidence.ArtifactSha256,
                ["signedOutcome"] = evidence.SignedOutcome,
                ["fieldNames"] = string.Join(",", evidence.FieldNames),
                ["completedFieldCount"] = evidence.FieldSnapshot.Count(field => field.Completed).ToString()
            }, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return evidence;
    }

    private async ValueTask BeginRequestedChangesIterationAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        WorkflowWorkItem task,
        WorkflowGraphDefinition graph,
        WorkflowNodeDefinition approvalNode,
        string actorUserId,
        string instructions,
        CancellationToken cancellationToken)
    {
        int iteration;
        await using (var advanceIteration = new NpgsqlCommand("""
            UPDATE workflow_instances
            SET current_iteration = current_iteration + 1, updated_at = now(), row_version = row_version + 1
            WHERE tenant_id = @tenant AND workflow_instance_id = @instance AND status = 'Running'
            RETURNING current_iteration
            """, connection, transaction))
        {
            advanceIteration.Parameters.AddWithValue("tenant", tenantId);
            advanceIteration.Parameters.AddWithValue("instance", task.WorkflowInstanceId);
            iteration = (int)(await advanceIteration.ExecuteScalarAsync(cancellationToken)
                ?? throw new WorkflowConcurrencyException("The workflow changed before the new iteration could start."));
        }

        await using (var cancel = new NpgsqlCommand("""
            UPDATE workflow_work_items
            SET status = 'Cancelled', completed_at = now(), row_version = row_version + 1
            WHERE tenant_id = @tenant AND workflow_instance_id = @instance
              AND status IN ('Open', 'Waiting');
            UPDATE workflow_task_groups
            SET status = 'Cancelled', completed_at = now(), row_version = row_version + 1
            WHERE tenant_id = @tenant AND workflow_instance_id = @instance AND status = 'Active';
            UPDATE workflow_task_sla_actions
            SET status = 'Cancelled', completed_at = now(), locked_by = NULL, locked_at = NULL,
                lease_expires_at = NULL
            WHERE tenant_id = @tenant AND workflow_instance_id = @instance
              AND status IN ('Pending', 'Processing', 'Failed');
            """, connection, transaction))
        {
            cancel.Parameters.AddWithValue("tenant", tenantId);
            cancel.Parameters.AddWithValue("instance", task.WorkflowInstanceId);
            await cancel.ExecuteNonQueryAsync(cancellationToken);
        }

        if (task.RequestChangesTarget == "Node" && task.RequestChangesTargetNodeId is Guid targetNodeId)
        {
            var target = graph.Nodes.SingleOrDefault(node => node.NodeId == targetNodeId)
                ?? throw new WorkflowRuntimeException("WorkflowRequestChangesTargetMissing", "The configured request-changes stage no longer exists.");
            await InsertTransitionAsync(
                connection, transaction, tenantId, task.WorkflowInstanceId,
                approvalNode.NodeId, approvalNode.Name, target, "RequestChanges",
                "ChangesRequested", instructions, actorUserId, cancellationToken);
            await SetCurrentNodeAsync(connection, transaction, tenantId, task.WorkflowInstanceId, target, cancellationToken);
            await AdvanceAsync(
                connection, transaction, tenantId, task.WorkflowInstanceId,
                graph, target, null, actorUserId, cancellationToken);
            return;
        }

        var resubmissionNode = approvalNode with
        {
            Name = $"Revise and resubmit: {approvalNode.Name}",
            NodeType = WorkflowNodeType.HumanTask
        };
        await InsertTransitionAsync(
            connection, transaction, tenantId, task.WorkflowInstanceId,
            approvalNode.NodeId, approvalNode.Name, resubmissionNode, "RequestChanges",
            "ChangesRequested", instructions, actorUserId, cancellationToken);
        await CreateOriginatorResubmissionTaskAsync(
            connection, transaction, tenantId, task.WorkflowInstanceId,
            graph, resubmissionNode, approvalNode.NodeId, iteration, cancellationToken);
        await SetCurrentNodeAsync(
            connection, transaction, tenantId, task.WorkflowInstanceId, resubmissionNode, cancellationToken);
    }

    private async ValueTask ResumeRequestedChangesAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        WorkflowWorkItem task,
        WorkflowGraphDefinition graph,
        string actorUserId,
        CancellationToken cancellationToken)
    {
        if (task.ResumeNodeId is not Guid resumeNodeId)
            throw new WorkflowRuntimeException("WorkflowResumeNodeMissing", "The approval stage for this resubmission is unavailable.");
        var resumeNode = graph.Nodes.SingleOrDefault(node => node.NodeId == resumeNodeId)
            ?? throw new WorkflowRuntimeException("WorkflowResumeNodeMissing", "The approval stage for this resubmission no longer exists.");
        await InsertTransitionAsync(
            connection, transaction, tenantId, task.WorkflowInstanceId,
            task.NodeId, task.NodeName, resumeNode, "Resubmitted", "Resubmitted",
            null, actorUserId, cancellationToken);
        await SetCurrentNodeAsync(connection, transaction, tenantId, task.WorkflowInstanceId, resumeNode, cancellationToken);
        await AdvanceAsync(
            connection, transaction, tenantId, task.WorkflowInstanceId,
            graph, resumeNode, null, actorUserId, cancellationToken);
    }

    private static async ValueTask CreateOriginatorResubmissionTaskAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid instanceId,
        WorkflowGraphDefinition graph,
        WorkflowNodeDefinition node,
        Guid resumeNodeId,
        int iteration,
        CancellationToken cancellationToken)
    {
        var workItemId = Guid.NewGuid();
        await using var command = new NpgsqlCommand("""
            INSERT INTO workflow_work_items (
                work_item_id, tenant_id, workflow_instance_id, document_id, room_id,
                node_id, node_name, node_type, assigned_user_id, status,
                signature_requirement, required_signature_fields, signature_required_outcomes,
                rejection_reason_requirement, iteration_number, work_item_purpose, resume_node_id,
                allowed_actions, action_labels, comment_visibility, previous_participant_notifications,
                input_document_version_id)
            SELECT @id, i.tenant_id, i.workflow_instance_id, i.document_id, i.room_id,
                   @node, @name, 'HumanTask', i.started_by, 'Open',
                   'None', ARRAY[]::text[], ARRAY['Completed']::text[], 'Optional',
                   @iteration, 'Resubmission', @resume,
                   ARRAY['Resubmitted','Comment']::text[], '{"Completed":"Resubmit"}'::jsonb,
                   'ParticipantsAndAdministrators', 'OnResubmission', d.current_version_id
            FROM workflow_instances i
            JOIN documents d ON d.tenant_id = i.tenant_id AND d.document_id = i.document_id
            WHERE i.tenant_id = @tenant AND i.workflow_instance_id = @instance
            """, connection, transaction);
        command.Parameters.AddWithValue("id", workItemId);
        command.Parameters.AddWithValue("node", node.NodeId);
        command.Parameters.AddWithValue("name", node.Name);
        command.Parameters.AddWithValue("iteration", iteration);
        command.Parameters.AddWithValue("resume", resumeNodeId);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("instance", instanceId);
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new WorkflowRuntimeException("WorkflowOriginatorUnavailable", "The workflow originator could not receive the requested changes.");
        await CreateTaskNotificationAsync(
            connection, transaction, tenantId, instanceId, workItemId,
            node.Name, WorkflowNodeType.HumanTask, recipientUserId: null,
            eventType: "WorkflowChangesRequested", severity: "Attention",
            dueAt: null, isResubmission: true, cancellationToken);
    }

    private static async ValueTask<TaskGroupState?> LockTaskGroupForWorkItemAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string tenantId,
        Guid workItemId, CancellationToken cancellationToken)
    {
        var groupId = await ReadTaskGroupIdAsync(
            connection, transaction, tenantId, workItemId, cancellationToken);
        return groupId is Guid id
            ? await LockTaskGroupAsync(connection, transaction, tenantId, id, cancellationToken)
            : null;
    }

    private static async ValueTask<Guid?> ReadTaskGroupIdAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string tenantId,
        Guid workItemId, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            SELECT task_group_id
            FROM workflow_work_items
            WHERE tenant_id = @tenant AND work_item_id = @work_item
            """, connection, transaction);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("work_item", workItemId);
        var value = await command.ExecuteScalarAsync(cancellationToken);
        return value is Guid groupId ? groupId : null;
    }

    private static async ValueTask<TaskGroupState?> LockTaskGroupAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string tenantId,
        Guid groupId, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            SELECT g.task_group_id, g.completion_rule, g.minimum_completions,
                   g.rejection_rule, g.minimum_rejections, g.status
            FROM workflow_task_groups g
            WHERE g.tenant_id = @tenant AND g.task_group_id = @group
            FOR UPDATE OF g
            """, connection, transaction);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("group", groupId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken)
            ? new(reader.GetGuid(0), reader.GetString(1), reader.GetInt32(2),
                reader.GetString(3), reader.GetInt32(4), reader.GetString(5))
            : null;
    }

    private static async ValueTask<TaskGroupCompletion> EvaluateTaskGroupAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string tenantId,
        TaskGroupState group,
        WorkflowNodeType nodeType, CancellationToken cancellationToken)
    {
        if (group.Status != "Active")
            throw new WorkflowConcurrencyException("This approval group has already completed.");
        int total;
        int completed;
        int approved;
        int rejected;
        int waiting;
        int changesRequested;
        await using (var counts = new NpgsqlCommand("""
            SELECT count(*), count(*) FILTER (WHERE status = 'Completed'),
                   count(*) FILTER (WHERE status = 'Completed' AND lower(outcome) = 'approved'),
                   count(*) FILTER (WHERE status = 'Completed' AND lower(outcome) = 'rejected'),
                   count(*) FILTER (WHERE status = 'Waiting'),
                   count(*) FILTER (WHERE status = 'Completed' AND lower(outcome) = 'changesrequested')
            FROM workflow_work_items
            WHERE tenant_id = @tenant AND task_group_id = @group
            """, connection, transaction))
        {
            counts.Parameters.AddWithValue("tenant", tenantId);
            counts.Parameters.AddWithValue("group", group.TaskGroupId);
            await using var reader = await counts.ExecuteReaderAsync(cancellationToken);
            await reader.ReadAsync(cancellationToken);
            total = checked((int)reader.GetInt64(0));
            completed = checked((int)reader.GetInt64(1));
            approved = checked((int)reader.GetInt64(2));
            rejected = checked((int)reader.GetInt64(3));
            waiting = checked((int)reader.GetInt64(4));
            changesRequested = checked((int)reader.GetInt64(5));
        }

        string? outcome = null;
        if (nodeType == WorkflowNodeType.Approval)
        {
            if (changesRequested > 0) outcome = "ChangesRequested";
            var rejectedByRule = group.RejectionRule switch
            {
                "AnyRejects" => rejected > 0,
                "MinimumRejects" => rejected >= group.MinimumRejections,
                "WaitForAll" => completed == total && rejected > 0,
                _ => false
            };
            if (outcome is null && rejectedByRule) outcome = "Rejected";
            else if (outcome is null && group.CompletionRule == "AnyOne" && approved > 0) outcome = "Approved";
            else if (outcome is null && (group.CompletionRule is "Everyone" or "Sequential") && approved == total) outcome = "Approved";
            else if (outcome is null && group.CompletionRule == "Minimum" && approved >= Math.Min(group.MinimumCompletions, total)) outcome = "Approved";
            else if (outcome is null && group.CompletionRule == "Minimum" && total - rejected < group.MinimumCompletions) outcome = "Rejected";
            else if (outcome is null && group.CompletionRule == "Percentage" && approved >= Math.Min(group.MinimumCompletions, total)) outcome = "Approved";
            else if (outcome is null && group.CompletionRule == "Percentage" && total - rejected < group.MinimumCompletions) outcome = "Rejected";
        }
        else
        {
            if (group.CompletionRule == "AnyOne" && completed > 0) outcome = "Completed";
            else if (group.CompletionRule is "Everyone" or "Sequential" && completed == total) outcome = "Completed";
            else if (group.CompletionRule == "Minimum" && completed >= Math.Min(group.MinimumCompletions, total)) outcome = "Completed";
            else if (group.CompletionRule == "Percentage" && completed >= Math.Min(group.MinimumCompletions, total)) outcome = "Completed";
        }

        if (outcome is null && group.CompletionRule == "Sequential" && waiting > 0)
        {
            await using var openNext = new NpgsqlCommand("""
                UPDATE workflow_work_items wi
                SET status = 'Open',
                    input_document_version_id = (
                        SELECT current_version_id FROM documents d
                        WHERE d.tenant_id = wi.tenant_id AND d.document_id = wi.document_id),
                    row_version = row_version + 1
                WHERE work_item_id = (
                    SELECT work_item_id FROM workflow_work_items
                    WHERE tenant_id = @tenant AND task_group_id = @group AND status = 'Waiting'
                    ORDER BY participant_order LIMIT 1 FOR UPDATE)
                  AND tenant_id = @tenant
                RETURNING work_item_id
                """, connection, transaction);
            openNext.Parameters.AddWithValue("tenant", tenantId);
            openNext.Parameters.AddWithValue("group", group.TaskGroupId);
            if (await openNext.ExecuteScalarAsync(cancellationToken) is Guid nextWorkItemId)
                await CreateExistingTaskNotificationAsync(
                    connection, transaction, tenantId, nextWorkItemId, cancellationToken);
            return new(false, string.Empty);
        }
        if (outcome is null) return new(false, string.Empty);

        await using (var finish = new NpgsqlCommand("""
            UPDATE workflow_task_groups
            SET status = @status, outcome = @outcome, completed_at = now(), row_version = row_version + 1
            WHERE tenant_id = @tenant AND task_group_id = @group AND status = 'Active';
            UPDATE workflow_work_items
            SET status = 'Cancelled', completed_at = now(), row_version = row_version + 1
            WHERE tenant_id = @tenant AND task_group_id = @group AND status IN ('Open', 'Waiting');
            UPDATE workflow_task_sla_actions
            SET status = 'Cancelled', completed_at = now(), locked_by = NULL, locked_at = NULL,
                lease_expires_at = NULL
            WHERE tenant_id = @tenant AND task_group_id = @group
              AND status IN ('Pending', 'Processing', 'Failed');
            """, connection, transaction))
        {
            finish.Parameters.AddWithValue("tenant", tenantId);
            finish.Parameters.AddWithValue("status", outcome is "Rejected" or "ChangesRequested" ? outcome : "Completed");
            finish.Parameters.AddWithValue("outcome", outcome);
            finish.Parameters.AddWithValue("group", group.TaskGroupId);
            await finish.ExecuteNonQueryAsync(cancellationToken);
        }
        await ResolveTaskGroupNotificationsAsync(
            connection, transaction, tenantId, group.TaskGroupId, cancellationToken);
        return new(true, outcome);
    }

    public async ValueTask<WorkflowInstanceDetails?> FindForDocumentAsync(
        string tenantId,
        Guid documentId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        var instance = await ReadInstanceAsync(connection, null, tenantId, documentId, cancellationToken);
        if (instance is null) return null;

        return await ReadDetailsAsync(connection, tenantId, instance, cancellationToken);
    }

    public async ValueTask<WorkflowStageBehavior?> FindStageBehaviorAsync(
        string tenantId,
        Guid documentId,
        CancellationToken cancellationToken = default)
    {
        await using var command = dataSource.CreateCommand("""
            SELECT i.workflow_instance_id, i.current_node_id, v.graph_json
            FROM workflow_instances i
            JOIN workflows w ON w.workflow_id = i.workflow_id AND w.tenant_id = i.tenant_id
            JOIN workflow_versions v ON v.workflow_id = i.workflow_id
                AND v.version_number = i.workflow_version_number
            WHERE i.tenant_id = @tenant AND i.document_id = @document
              AND i.current_node_id IS NOT NULL
            ORDER BY i.started_at DESC
            LIMIT 1
            """);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("document", documentId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        var instanceId = reader.GetGuid(0);
        var nodeId = reader.GetGuid(1);
        var graph = JsonSerializer.Deserialize<WorkflowGraphDefinition>(reader.GetString(2), JsonOptions)
            ?? throw new WorkflowRuntimeException("WorkflowGraphInvalid", "The activated workflow graph is invalid.");
        var node = graph.Nodes.SingleOrDefault(value => value.NodeId == nodeId)
            ?? throw new WorkflowRuntimeException("WorkflowNodeMissing", "The current workflow stage is not present in the activated definition.");
        return new(instanceId, node.NodeId, StageKey(node), node.Name,
            WorkflowStageFieldPolicyParser.Parse(node.Configuration.GetValueOrDefault("fieldPoliciesJson")));
    }

    public async ValueTask<WorkflowInstanceDetails?> FindInstanceAsync(
        string tenantId,
        Guid workflowInstanceId,
        CancellationToken cancellationToken = default)
    {
        var instance = await FindInstanceByIdAsync(tenantId, workflowInstanceId, cancellationToken);
        if (instance is null) return null;
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        return await ReadDetailsAsync(connection, tenantId, instance, cancellationToken);
    }

    public async ValueTask<IReadOnlyList<WorkflowRuntimeSummary>> ListInstancesAsync(
        string tenantId,
        WorkflowInstanceStatus? status = null,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT i.workflow_instance_id, i.tenant_id, i.room_id, i.document_id, i.document_name,
                   i.document_type_id, i.workflow_id, i.workflow_version_number, i.workflow_name,
                   i.status, i.current_node_id, i.current_node_name, i.row_version, i.started_by,
                   i.started_at, i.updated_at, i.completed_at, i.final_outcome, i.current_iteration,
                   (SELECT count(*) FROM workflow_work_items wi WHERE wi.workflow_instance_id = i.workflow_instance_id AND wi.status = 'Open'),
                   (SELECT count(*) FROM workflow_scheduled_actions a WHERE a.workflow_instance_id = i.workflow_instance_id AND a.status = 'Failed'),
                   (SELECT count(*) FROM workflow_scheduled_actions a WHERE a.workflow_instance_id = i.workflow_instance_id AND a.status IN ('Pending', 'Processing')),
                   (SELECT count(*) FROM workflow_notification_outbox n WHERE n.workflow_instance_id = i.workflow_instance_id AND n.status IN ('Failed', 'DeadLettered')),
                   (SELECT count(*) FROM workflow_notification_outbox n WHERE n.workflow_instance_id = i.workflow_instance_id AND n.status = 'Queued'),
                   (SELECT count(*) FROM workflow_notification_outbox n WHERE n.workflow_instance_id = i.workflow_instance_id AND n.status = 'Sent'),
                   (SELECT count(*) FROM workflow_notification_outbox n WHERE n.workflow_instance_id = i.workflow_instance_id AND n.status = 'DeadLettered'),
                    i.failure_code,
                    CASE WHEN i.failure_message IS NULL THEN NULL ELSE 'Workflow operation failed.' END
            FROM workflow_instances i
            WHERE i.tenant_id = @tenant AND (@status IS NULL OR i.status = @status)
            ORDER BY CASE i.status WHEN 'Failed' THEN 0 WHEN 'Running' THEN 1 ELSE 2 END, i.updated_at DESC
            LIMIT 500
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("status", NpgsqlDbType.Text, status is null ? DBNull.Value : status.Value.ToString());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var values = new List<WorkflowRuntimeSummary>();
        while (await reader.ReadAsync(cancellationToken))
        {
            values.Add(new(
                ReadInstance(reader), checked((int)reader.GetInt64(19)), checked((int)reader.GetInt64(20)), checked((int)reader.GetInt64(21)),
                checked((int)reader.GetInt64(22)), checked((int)reader.GetInt64(23)),
                checked((int)reader.GetInt64(24)), checked((int)reader.GetInt64(25)),
                reader.IsDBNull(26) ? null : reader.GetString(26),
                reader.IsDBNull(27) ? null : reader.GetString(27)));
        }
        return values;
    }

    public async ValueTask<WorkflowRuntimeHealth> GetRuntimeHealthAsync(
        string tenantId,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT
              (SELECT count(*) FROM workflow_start_requests WHERE tenant_id = @tenant AND status IN ('Pending','Failed')),
              (SELECT count(*) FROM workflow_scheduled_actions WHERE tenant_id = @tenant AND status IN ('Pending','Failed')),
              (SELECT count(*) FROM workflow_task_sla_actions WHERE tenant_id = @tenant AND status IN ('Pending','Failed')),
              (SELECT count(*) FROM workflow_notification_outbox WHERE tenant_id = @tenant AND status IN ('Pending','Failed')),
              (SELECT count(*) FROM email_notification_jobs WHERE tenant_id = @tenant AND status IN ('Queued','RetryScheduled','Processing')),
              ((SELECT count(*) FROM workflow_start_requests WHERE tenant_id = @tenant AND status = 'Failed')
                + (SELECT count(*) FROM workflow_scheduled_actions WHERE tenant_id = @tenant AND status = 'Failed')
                + (SELECT count(*) FROM workflow_task_sla_actions WHERE tenant_id = @tenant AND status = 'Failed')
                + (SELECT count(*) FROM workflow_notification_outbox WHERE tenant_id = @tenant AND status = 'Failed')),
              (SELECT count(*) FROM email_notification_jobs WHERE tenant_id = @tenant AND status = 'DeadLettered'),
              ((SELECT count(*) FROM workflow_start_requests WHERE tenant_id = @tenant AND status = 'Processing' AND lease_expires_at >= now())
                + (SELECT count(*) FROM workflow_scheduled_actions WHERE tenant_id = @tenant AND status = 'Processing' AND lease_expires_at >= now())
                + (SELECT count(*) FROM workflow_task_sla_actions WHERE tenant_id = @tenant AND status = 'Processing' AND lease_expires_at >= now())
                + (SELECT count(*) FROM workflow_notification_outbox WHERE tenant_id = @tenant AND status = 'Processing' AND lease_expires_at >= now())),
              ((SELECT count(*) FROM workflow_start_requests WHERE tenant_id = @tenant AND status = 'Processing' AND lease_expires_at < now())
                + (SELECT count(*) FROM workflow_scheduled_actions WHERE tenant_id = @tenant AND status = 'Processing' AND lease_expires_at < now())
                + (SELECT count(*) FROM workflow_task_sla_actions WHERE tenant_id = @tenant AND status = 'Processing' AND lease_expires_at < now())
                + (SELECT count(*) FROM workflow_notification_outbox WHERE tenant_id = @tenant AND status = 'Processing' AND lease_expires_at < now())),
              (SELECT min(created_at) FROM (
                  SELECT created_at FROM workflow_start_requests WHERE tenant_id = @tenant AND status IN ('Pending','Failed')
                  UNION ALL SELECT created_at FROM workflow_scheduled_actions WHERE tenant_id = @tenant AND status IN ('Pending','Failed')
                  UNION ALL SELECT created_at FROM workflow_task_sla_actions WHERE tenant_id = @tenant AND status IN ('Pending','Failed')
                  UNION ALL SELECT created_at FROM workflow_notification_outbox WHERE tenant_id = @tenant AND status IN ('Pending','Failed','Queued')
                  UNION ALL SELECT created_at FROM email_notification_jobs WHERE tenant_id = @tenant AND status IN ('Queued','RetryScheduled','Processing')
              ) pending),
              now()
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);
        return new(
            checked((int)reader.GetInt64(0)), checked((int)reader.GetInt64(1)),
            checked((int)reader.GetInt64(2)), checked((int)reader.GetInt64(3)),
            checked((int)reader.GetInt64(4)), checked((int)reader.GetInt64(5)),
            checked((int)reader.GetInt64(6)), checked((int)reader.GetInt64(7)),
            checked((int)reader.GetInt64(8)),
            reader.IsDBNull(9) ? null : reader.GetFieldValue<DateTimeOffset>(9),
            reader.GetFieldValue<DateTimeOffset>(10));
    }

    private static async ValueTask<WorkflowInstanceDetails> ReadDetailsAsync(
        NpgsqlConnection connection,
        string tenantId,
        WorkflowInstance instance,
        CancellationToken cancellationToken)
    {

        var tasks = new List<WorkflowWorkItem>();
        await using (var command = new NpgsqlCommand("""
            SELECT wi.work_item_id, wi.workflow_instance_id, wi.document_id, i.document_name,
                   wi.room_id, i.workflow_name, wi.node_id, wi.node_name, wi.node_type,
                   wi.assigned_user_id, wi.assigned_role, wi.status, wi.created_at, wi.due_at,
                   wi.completed_at, wi.outcome, wi.comment, wi.row_version,
                   i.workflow_id, i.workflow_version_number, wi.queue_state,
                   wi.opened_at, wi.review_marked_at, wi.signature_requirement,
                   wi.required_signature_fields, wi.signature_required_outcomes,
                   wi.rejection_reason_requirement,
                   EXISTS (SELECT 1 FROM workflow_task_signature_evidence e WHERE e.tenant_id = wi.tenant_id AND e.work_item_id = wi.work_item_id),
                   (SELECT e.signed_at FROM workflow_task_signature_evidence e WHERE e.tenant_id = wi.tenant_id AND e.work_item_id = wi.work_item_id),
                   (SELECT e.signed_outcome FROM workflow_task_signature_evidence e WHERE e.tenant_id = wi.tenant_id AND e.work_item_id = wi.work_item_id),
                   wi.iteration_number, wi.work_item_purpose, wi.resume_node_id,
                   wi.request_changes_enabled, wi.request_changes_target, wi.request_changes_target_node_id,
                   wi.allowed_actions, wi.action_labels, wi.comment_visibility, wi.previous_participant_notifications,
                   wi.input_document_version_id, wi.completed_document_version_id,
                   (SELECT step->'configuration'->>'taskInstructions'
                    FROM workflow_versions definition
                    CROSS JOIN LATERAL jsonb_array_elements(definition.graph_json->'nodes') step
                    WHERE definition.workflow_id = i.workflow_id
                      AND definition.version_number = i.workflow_version_number
                      AND step->>'nodeId' = wi.node_id::text LIMIT 1) AS task_instructions
            FROM workflow_work_items wi
            JOIN workflow_instances i
              ON i.tenant_id = wi.tenant_id
             AND i.workflow_instance_id = wi.workflow_instance_id
            WHERE wi.tenant_id = @tenant AND wi.workflow_instance_id = @instance
            ORDER BY wi.created_at DESC
            """, connection))
        {
            command.Parameters.AddWithValue("tenant", tenantId);
            command.Parameters.AddWithValue("instance", instance.WorkflowInstanceId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken)) tasks.Add(ReadWorkItem(reader));
        }

        var transitions = new List<WorkflowTransition>();
        await using (var command = new NpgsqlCommand("""
            SELECT transition_id, workflow_instance_id, source_node_id, source_node_name,
                   target_node_id, target_node_name, transition_kind, outcome,
                   condition_expression, actor_user_id, occurred_at, iteration_number
            FROM workflow_transition_history
            WHERE tenant_id = @tenant AND workflow_instance_id = @instance
            ORDER BY sequence_number
            """, connection))
        {
            command.Parameters.AddWithValue("tenant", tenantId);
            command.Parameters.AddWithValue("instance", instance.WorkflowInstanceId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
                transitions.Add(new(
                    reader.GetGuid(0), reader.GetGuid(1),
                    reader.IsDBNull(2) ? null : reader.GetGuid(2),
                    reader.IsDBNull(3) ? null : reader.GetString(3),
                    reader.GetGuid(4), reader.GetString(5), reader.GetString(6),
                    reader.IsDBNull(7) ? null : reader.GetString(7),
                    reader.IsDBNull(8) ? null : reader.GetString(8),
                    reader.IsDBNull(9) ? null : reader.GetString(9),
                    reader.GetFieldValue<DateTimeOffset>(10), reader.GetInt32(11)));
        }

        var slaActions = new List<WorkflowSlaActionHistory>();
        await using (var command = new NpgsqlCommand("""
            SELECT history_id, workflow_instance_id, task_group_id, sla_action_id,
                   node_id, node_name, action_type, iteration_number, outcome, reason,
                   configured_by, executed_by, occurred_at
            FROM workflow_sla_action_history
            WHERE tenant_id = @tenant AND workflow_instance_id = @instance
            ORDER BY occurred_at, history_id
            """, connection))
        {
            command.Parameters.AddWithValue("tenant", tenantId);
            command.Parameters.AddWithValue("instance", instance.WorkflowInstanceId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
                slaActions.Add(new(
                    reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetGuid(3),
                    reader.GetGuid(4), reader.GetString(5), reader.GetString(6), reader.GetInt32(7),
                    reader.IsDBNull(8) ? null : reader.GetString(8),
                    reader.IsDBNull(9) ? null : reader.GetString(9),
                    reader.GetString(10), reader.GetString(11),
                    reader.GetFieldValue<DateTimeOffset>(12)));
        }
        var comments = new List<WorkflowCommentActivity>();
        await using (var command = new NpgsqlCommand("""
            SELECT comment_id, workflow_instance_id, work_item_id, node_id, node_name,
                   iteration_number, comment_text, visibility, created_by, created_at
            FROM workflow_comment_activity
            WHERE tenant_id = @tenant AND workflow_instance_id = @instance
            ORDER BY created_at, comment_id
            """, connection))
        {
            command.Parameters.AddWithValue("tenant", tenantId);
            command.Parameters.AddWithValue("instance", instance.WorkflowInstanceId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
                comments.Add(new(
                    reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetGuid(3),
                    reader.GetString(4), reader.GetInt32(5), reader.GetString(6), reader.GetString(7),
                    reader.GetString(8), reader.GetFieldValue<DateTimeOffset>(9)));
        }
        var terminationPolicy = "TenantAdministrators";
        var terminationReasonRequired = true;
        await using (var command = new NpgsqlCommand("""
            SELECT v.graph_json
            FROM workflows w
            JOIN workflow_versions v ON v.workflow_id = w.workflow_id
            WHERE w.tenant_id = @tenant AND w.workflow_id = @workflow
              AND v.version_number = @version
            """, connection))
        {
            command.Parameters.AddWithValue("tenant", tenantId);
            command.Parameters.AddWithValue("workflow", instance.WorkflowId);
            command.Parameters.AddWithValue("version", instance.WorkflowVersionNumber);
            var json = (string?)await command.ExecuteScalarAsync(cancellationToken);
            var graph = string.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize<WorkflowGraphDefinition>(json, JsonOptions);
            var start = graph?.Nodes.SingleOrDefault(node => node.NodeType == WorkflowNodeType.Start);
            terminationPolicy = start?.Configuration.GetValueOrDefault("terminationPolicy") ?? terminationPolicy;
            terminationReasonRequired = (start?.Configuration.GetValueOrDefault("terminationReasonRequirement") ?? "Required") == "Required";
        }
        return new(instance, tasks, transitions, slaActions, comments, terminationPolicy, terminationReasonRequired);
    }

    public async ValueTask<WorkflowInstance> CancelInstanceAsync(
        OperateWorkflowInstanceCommand value,
        CancellationToken cancellationToken = default)
    {
        var reason = value.Reason?.Trim();
        if (reason?.Length > 4000)
            throw new WorkflowRuntimeException("WorkflowOperationReasonInvalid", "Enter a reason of 4,000 characters or fewer.");
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var runtime = await LoadRuntimeAsync(connection, transaction, value.TenantId, value.WorkflowInstanceId, cancellationToken);
        if (runtime.Instance.RowVersion != value.ExpectedRowVersion)
            throw new WorkflowConcurrencyException("The workflow instance changed after it was loaded. Refresh before cancelling it.");
        if (runtime.Instance.Status != WorkflowInstanceStatus.Running)
            throw new WorkflowConcurrencyException("Only a running workflow instance can be cancelled.");

        await StopCancelledLoopBackgroundWorkAsync(connection, transaction, value.TenantId, value.WorkflowInstanceId, runtime.Graph, cancellationToken);

        await ExecuteAsync(connection, transaction, """
            UPDATE workflow_instances
            SET status = 'Cancelled', completed_at = now(), updated_at = now(), row_version = row_version + 1
            WHERE tenant_id = @tenant AND workflow_instance_id = @instance AND status = 'Running' AND row_version = @expected;
            UPDATE workflow_work_items SET status = 'Cancelled', completed_at = now(), row_version = row_version + 1
            WHERE tenant_id = @tenant AND workflow_instance_id = @instance AND status IN ('Open', 'Waiting');
            UPDATE workflow_task_groups SET status = 'Cancelled', completed_at = now(), row_version = row_version + 1
            WHERE tenant_id = @tenant AND workflow_instance_id = @instance AND status = 'Active';
            UPDATE workflow_parallel_joins SET status = 'Cancelled'
            WHERE tenant_id = @tenant AND workflow_instance_id = @instance AND status = 'Waiting';
            UPDATE workflow_repeat_states SET status = 'Cancelled', completed_at = now(), updated_at = now(), row_version = row_version + 1
            WHERE tenant_id = @tenant AND workflow_instance_id = @instance AND status = 'Active';
            UPDATE workflow_task_sla_actions SET status = 'Cancelled', completed_at = now(), locked_by = NULL, locked_at = NULL, lease_expires_at = NULL
            WHERE tenant_id = @tenant AND workflow_instance_id = @instance AND status IN ('Pending', 'Processing', 'Failed');
            UPDATE workflow_scheduled_actions SET status = 'Completed', completed_at = now(), locked_by = NULL, locked_at = NULL, lease_expires_at = NULL
            WHERE tenant_id = @tenant AND workflow_instance_id = @instance AND status IN ('Pending', 'Processing', 'Failed');
            UPDATE workflow_notification_outbox SET status = 'Failed', last_error = 'Workflow instance cancelled', locked_by = NULL, locked_at = NULL, lease_expires_at = NULL
            WHERE tenant_id = @tenant AND workflow_instance_id = @instance AND status IN ('Pending', 'Processing');
            """, value.TenantId, value.WorkflowInstanceId, value.ExpectedRowVersion, cancellationToken);
        await InsertOperationAsync(connection, transaction, value.TenantId, value.WorkflowInstanceId, null,
            "Cancelled", new { status = runtime.Instance.Status.ToString() }, new { status = "Cancelled" }, reason, value.ChangedBy, cancellationToken);
        await ResolveWorkflowInstanceNotificationsAsync(
            connection, transaction, value.TenantId, value.WorkflowInstanceId, cancellationToken);
        await ReleaseWorkflowEditLeasesAsync(
            connection, transaction, value.TenantId, value.WorkflowInstanceId,
            "WorkflowInstanceCancelled", cancellationToken);
        if (!string.Equals(runtime.Instance.StartedBy, value.ChangedBy, StringComparison.OrdinalIgnoreCase))
            await CreateWorkflowCompletedNotificationAsync(
                connection, transaction, value.TenantId, value.WorkflowInstanceId, "Cancelled", cancellationToken);
        await InsertRuntimeAuditAsync(connection, transaction, value.TenantId, value.ChangedBy,
            AuditAction.WorkflowInstanceTerminated, "WorkflowInstance", value.WorkflowInstanceId,
            runtime.Instance.DocumentId, value.WorkflowInstanceId,
            runtime.Instance.CurrentNodeId ?? runtime.Graph.Nodes.Single(node => node.NodeType == WorkflowNodeType.Start).NodeId,
            new Dictionary<string, string>
            {
                ["status"] = "Cancelled",
                ["reason"] = reason ?? string.Empty
            }, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return (await FindInstanceByIdAsync(value.TenantId, value.WorkflowInstanceId, cancellationToken))!;
    }

    public async ValueTask<WorkflowInstance> TerminateInstanceAsync(
        TerminateWorkflowInstanceCommand value,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var runtime = await LoadRuntimeAsync(connection, transaction, value.TenantId, value.WorkflowInstanceId, cancellationToken);
        if (runtime.Instance.RowVersion != value.ExpectedRowVersion)
            throw new WorkflowConcurrencyException("The workflow instance changed after it was loaded. Refresh before terminating it.");
        if (runtime.Instance.Status != WorkflowInstanceStatus.Running)
            throw new WorkflowConcurrencyException("Only a running workflow instance can be terminated.");
        var start = runtime.Graph.Nodes.Single(node => node.NodeType == WorkflowNodeType.Start);
        var policy = start.Configuration.GetValueOrDefault("terminationPolicy") ?? "TenantAdministrators";
        var reason = value.Reason?.Trim();
        if (reason?.Length > 4000)
            throw new WorkflowRuntimeException("WorkflowOperationReasonInvalid", "Enter a reason of 4,000 characters or fewer.");
        if ((start.Configuration.GetValueOrDefault("terminationReasonRequirement") ?? "Required") == "Required"
            && string.IsNullOrWhiteSpace(reason))
            throw new WorkflowRuntimeException("WorkflowTerminationReasonRequired", "Enter a reason for terminating this workflow.");

        var isInitiator = string.Equals(runtime.Instance.StartedBy, value.ActorUserId, StringComparison.OrdinalIgnoreCase)
            || value.ActorCanonicalUserId is Guid canonical
               && string.Equals(runtime.Instance.StartedBy, canonical.ToString(), StringComparison.OrdinalIgnoreCase);
        var isParticipant = isInitiator;
        if (!isParticipant && policy == "Participants")
        {
            await using var participant = new NpgsqlCommand("""
                SELECT EXISTS (
                    SELECT 1 FROM workflow_work_items
                    WHERE tenant_id = @tenant AND workflow_instance_id = @instance
                      AND (lower(COALESCE(assigned_user_id, '')) = lower(@actor)
                           OR lower(COALESCE(completed_by, '')) = lower(@actor)
                           OR assigned_role = ANY(@roles)))
                """, connection, transaction);
            participant.Parameters.AddWithValue("tenant", value.TenantId);
            participant.Parameters.AddWithValue("instance", value.WorkflowInstanceId);
            participant.Parameters.AddWithValue("actor", value.ActorUserId);
            participant.Parameters.AddWithValue("roles", value.ActorRoles.ToArray());
            isParticipant = (bool)(await participant.ExecuteScalarAsync(cancellationToken) ?? false);
        }
        var permitted = policy switch
        {
            "TenantAdministrators" => value.ActorIsTenantAdministrator,
            "Initiator" => isInitiator,
            "Participants" => isParticipant,
            _ => false
        };
        if (!permitted)
            throw new WorkflowTaskAccessException("You do not have permission to terminate this workflow.");

        await StopCancelledLoopBackgroundWorkAsync(connection, transaction, value.TenantId, value.WorkflowInstanceId, runtime.Graph, cancellationToken);

        await ExecuteAsync(connection, transaction, """
            UPDATE workflow_instances
            SET status = 'Cancelled', completed_at = now(), updated_at = now(), row_version = row_version + 1
            WHERE tenant_id = @tenant AND workflow_instance_id = @instance AND status = 'Running' AND row_version = @expected;
            UPDATE workflow_work_items SET status = 'Cancelled', completed_at = now(), row_version = row_version + 1
            WHERE tenant_id = @tenant AND workflow_instance_id = @instance AND status IN ('Open', 'Waiting');
            UPDATE workflow_task_groups SET status = 'Cancelled', completed_at = now(), row_version = row_version + 1
            WHERE tenant_id = @tenant AND workflow_instance_id = @instance AND status = 'Active';
            UPDATE workflow_parallel_joins SET status = 'Cancelled'
            WHERE tenant_id = @tenant AND workflow_instance_id = @instance AND status = 'Waiting';
            UPDATE workflow_repeat_states SET status = 'Cancelled', completed_at = now(), updated_at = now(), row_version = row_version + 1
            WHERE tenant_id = @tenant AND workflow_instance_id = @instance AND status = 'Active';
            UPDATE workflow_task_sla_actions SET status = 'Cancelled', completed_at = now(), locked_by = NULL, locked_at = NULL, lease_expires_at = NULL
            WHERE tenant_id = @tenant AND workflow_instance_id = @instance AND status IN ('Pending', 'Processing', 'Failed');
            UPDATE workflow_scheduled_actions SET status = 'Completed', completed_at = now(), locked_by = NULL, locked_at = NULL, lease_expires_at = NULL
            WHERE tenant_id = @tenant AND workflow_instance_id = @instance AND status IN ('Pending', 'Processing', 'Failed');
            UPDATE workflow_notification_outbox SET status = 'Failed', last_error = 'Workflow instance terminated', locked_by = NULL, locked_at = NULL, lease_expires_at = NULL
            WHERE tenant_id = @tenant AND workflow_instance_id = @instance AND status IN ('Pending', 'Processing');
            """, value.TenantId, value.WorkflowInstanceId, value.ExpectedRowVersion, cancellationToken);
        await InsertOperationAsync(connection, transaction, value.TenantId, value.WorkflowInstanceId, null,
            "Terminated", new { status = runtime.Instance.Status.ToString() }, new { status = "Cancelled", policy },
            reason, value.ActorUserId, cancellationToken);
        await ResolveWorkflowInstanceNotificationsAsync(
            connection, transaction, value.TenantId, value.WorkflowInstanceId, cancellationToken);
        await ReleaseWorkflowEditLeasesAsync(
            connection, transaction, value.TenantId, value.WorkflowInstanceId,
            "WorkflowInstanceTerminated", cancellationToken);
        if (!string.Equals(runtime.Instance.StartedBy, value.ActorUserId, StringComparison.OrdinalIgnoreCase))
            await CreateWorkflowCompletedNotificationAsync(
                connection, transaction, value.TenantId, value.WorkflowInstanceId, "Terminated", cancellationToken);
        await InsertRuntimeAuditAsync(connection, transaction, value.TenantId, value.ActorUserId,
            AuditAction.WorkflowInstanceTerminated, "WorkflowInstance", value.WorkflowInstanceId,
            runtime.Instance.DocumentId, value.WorkflowInstanceId,
            runtime.Instance.CurrentNodeId ?? start.NodeId,
            new Dictionary<string, string>
            {
                ["status"] = "Cancelled",
                ["policy"] = policy,
                ["reason"] = reason ?? string.Empty
            }, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return (await FindInstanceByIdAsync(value.TenantId, value.WorkflowInstanceId, cancellationToken))!;
    }

    public async ValueTask<IReadOnlyList<WorkflowNotificationTemplate>> ListNotificationTemplatesAsync(
        string tenantId, CancellationToken cancellationToken = default)
    {
        await using var command = dataSource.CreateCommand("""
            SELECT template_key, name, subject_template, body_template, body_format, row_version, updated_at
            FROM workflow_notification_templates WHERE tenant_id = @tenant ORDER BY name
            """);
        command.Parameters.AddWithValue("tenant", tenantId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var values = new List<WorkflowNotificationTemplate>();
        while (await reader.ReadAsync(cancellationToken)) values.Add(ReadNotificationTemplate(reader));
        return values;
    }

    public async ValueTask<WorkflowNotificationTemplate> SaveNotificationTemplateAsync(
        SaveWorkflowNotificationTemplateCommand value, CancellationToken cancellationToken = default)
    {
        var key = value.TemplateKey.Trim().ToLowerInvariant();
        var name = value.Name?.Trim();
        var subject = value.SubjectTemplate?.Trim();
        var body = value.BodyTemplate?.Trim();
        if (!Regex.IsMatch(key, "^[a-z0-9][a-z0-9._-]{0,79}$"))
            throw new WorkflowRuntimeException("WorkflowNotificationTemplateKeyInvalid", "The template key is invalid.");
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(subject) || string.IsNullOrWhiteSpace(body))
            throw new WorkflowRuntimeException("WorkflowNotificationTemplateInvalid", "Template name, subject, and body are required.");
        if (name.Length > 160 || subject.Length > 500 || body.Length > 100_000)
            throw new WorkflowRuntimeException(
                "WorkflowNotificationTemplateInvalid",
                "Template names are limited to 160 characters, subjects to 500, and bodies to 100,000.");
        if (subject.Any(char.IsControl) || body.Contains('\0'))
            throw new WorkflowRuntimeException(
                "WorkflowNotificationTemplateInvalid",
                "Template subjects cannot contain control characters and bodies cannot contain null characters.");
        if (value.BodyFormat is not ("PlainText" or "Html"))
            throw new WorkflowRuntimeException("WorkflowNotificationTemplateFormatInvalid", "Body format must be PlainText or Html.");
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using var command = new NpgsqlCommand("""
            INSERT INTO workflow_notification_templates (
                tenant_id, template_key, name, subject_template, body_template, body_format, updated_by)
            VALUES (@tenant, @key, @name, @subject, @body, @format, @user)
            ON CONFLICT (tenant_id, template_key) DO UPDATE
            SET name = EXCLUDED.name, subject_template = EXCLUDED.subject_template,
                body_template = EXCLUDED.body_template, body_format = EXCLUDED.body_format,
                row_version = workflow_notification_templates.row_version + 1,
                updated_by = EXCLUDED.updated_by, updated_at = now()
            WHERE @expected IS NOT NULL
              AND workflow_notification_templates.row_version = @expected
            RETURNING template_key, name, subject_template, body_template, body_format, row_version, updated_at
            """, connection, transaction);
        command.Parameters.AddWithValue("tenant", value.TenantId);
        command.Parameters.AddWithValue("key", key);
        command.Parameters.AddWithValue("name", name);
        command.Parameters.AddWithValue("subject", subject);
        command.Parameters.AddWithValue("body", body);
        command.Parameters.AddWithValue("format", value.BodyFormat);
        command.Parameters.AddWithValue("user", value.ChangedBy);
        command.Parameters.AddWithValue("expected", NpgsqlDbType.Bigint, (object?)value.ExpectedRowVersion ?? DBNull.Value);
        WorkflowNotificationTemplate result;
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            if (!await reader.ReadAsync(cancellationToken))
                throw new WorkflowConcurrencyException("The notification template changed after it was loaded. Refresh before saving it.");
            result = ReadNotificationTemplate(reader);
        }
        await InsertAuditAsync(connection, transaction, value.TenantId, value.ChangedBy,
            AuditAction.WorkflowNotificationTemplateSaved, "WorkflowNotificationTemplate", key,
            new Dictionary<string, string>
            {
                ["bodyFormat"] = result.BodyFormat,
                ["rowVersion"] = result.RowVersion.ToString()
            }, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return result;
    }

    public async ValueTask<WorkflowInstance> RetryInstanceAsync(
        OperateWorkflowInstanceCommand value,
        CancellationToken cancellationToken = default)
    {
        var reason = value.Reason?.Trim();
        if (reason?.Length > 4000)
            throw new WorkflowRuntimeException("WorkflowOperationReasonInvalid", "Enter a reason of 4,000 characters or fewer.");
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var runtime = await LoadRuntimeAsync(connection, transaction, value.TenantId, value.WorkflowInstanceId, cancellationToken);
        if (runtime.Instance.RowVersion != value.ExpectedRowVersion)
            throw new WorkflowConcurrencyException("The workflow instance changed after it was loaded. Refresh before retrying it.");
        if (runtime.Instance.Status is WorkflowInstanceStatus.Completed or WorkflowInstanceStatus.Cancelled)
            throw new WorkflowConcurrencyException("A completed or cancelled workflow instance cannot be retried.");

        await ExecuteAsync(connection, transaction, """
            UPDATE workflow_instances
            SET status = 'Running', failure_code = NULL, failure_message = NULL,
                completed_at = NULL, final_outcome = NULL, updated_at = now(), row_version = row_version + 1
            WHERE tenant_id = @tenant AND workflow_instance_id = @instance AND row_version = @expected;
            UPDATE workflow_scheduled_actions
            SET status = 'Pending', available_at = now(), locked_by = NULL, locked_at = NULL,
                lease_expires_at = NULL, last_error = NULL
            WHERE tenant_id = @tenant AND workflow_instance_id = @instance AND status = 'Failed';
            UPDATE workflow_notification_outbox
            SET status = 'Pending', available_at = now(), locked_by = NULL, locked_at = NULL,
                lease_expires_at = NULL, last_error = NULL
            WHERE tenant_id = @tenant AND workflow_instance_id = @instance AND status = 'Failed'
              AND email_notification_id IS NULL;
            """, value.TenantId, value.WorkflowInstanceId, value.ExpectedRowVersion, cancellationToken);
        await InsertOperationAsync(connection, transaction, value.TenantId, value.WorkflowInstanceId, null,
            "Retried", new { status = runtime.Instance.Status.ToString() }, new { status = "Running" }, reason, value.ChangedBy, cancellationToken);
        await InsertRuntimeAuditAsync(connection, transaction, value.TenantId, value.ChangedBy,
            AuditAction.WorkflowInstanceRetried, "WorkflowInstance", value.WorkflowInstanceId,
            runtime.Instance.DocumentId, value.WorkflowInstanceId,
            runtime.Instance.CurrentNodeId ?? runtime.Graph.Nodes.Single(node => node.NodeType == WorkflowNodeType.Start).NodeId,
            new Dictionary<string, string>
            {
                ["status"] = "Running",
                ["reason"] = reason ?? string.Empty
            }, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return (await FindInstanceByIdAsync(value.TenantId, value.WorkflowInstanceId, cancellationToken))!;
    }

    public async ValueTask<WorkflowWorkItem> ReassignWorkItemAsync(
        ReassignWorkflowWorkItemCommand value,
        CancellationToken cancellationToken = default)
    {
        var user = value.AssignedUserId?.Trim();
        var role = value.AssignedRole?.Trim();
        if (string.IsNullOrWhiteSpace(user) == string.IsNullOrWhiteSpace(role))
            throw new WorkflowRuntimeException("WorkflowAssigneeInvalid", "Choose either one user or one role.");
        if (user?.Length > 320 || role?.Length > 160)
            throw new WorkflowRuntimeException(
                "WorkflowAssigneeInvalid", "User identifiers are limited to 320 characters and roles to 160 characters.");
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var task = await LockWorkItemAsync(connection, transaction, value.TenantId, value.WorkItemId, cancellationToken)
            ?? throw new WorkflowNotFoundException("The workflow task was not found.");
        if (task.Status != WorkflowWorkItemStatus.Open || task.RowVersion != value.ExpectedRowVersion)
            throw new WorkflowConcurrencyException("The workflow task changed after it was loaded. Refresh before reassigning it.");
        await using (var update = new NpgsqlCommand("""
            UPDATE workflow_work_items
            SET assigned_user_id = @user, assigned_role = @role, row_version = row_version + 1
            WHERE tenant_id = @tenant AND work_item_id = @id AND status = 'Open' AND row_version = @expected
            """, connection, transaction))
        {
            update.Parameters.AddWithValue("user", NpgsqlDbType.Text, (object?)user ?? DBNull.Value);
            update.Parameters.AddWithValue("role", NpgsqlDbType.Text, (object?)role ?? DBNull.Value);
            update.Parameters.AddWithValue("tenant", value.TenantId);
            update.Parameters.AddWithValue("id", value.WorkItemId);
            update.Parameters.AddWithValue("expected", value.ExpectedRowVersion);
            if (await update.ExecuteNonQueryAsync(cancellationToken) != 1)
                throw new WorkflowConcurrencyException("The workflow task changed after it was loaded. Refresh before reassigning it.");
        }
        await InsertOperationAsync(connection, transaction, value.TenantId, task.WorkflowInstanceId, task.WorkItemId,
            "Reassigned", new { task.AssignedUserId, task.AssignedRole }, new { AssignedUserId = user, AssignedRole = role }, null, value.ChangedBy, cancellationToken);
        await ReleaseWorkflowEditLeasesAsync(
            connection, transaction, value.TenantId, task.WorkflowInstanceId,
            "WorkflowTaskReassigned", cancellationToken, task.WorkItemId);
        await InsertRuntimeAuditAsync(connection, transaction, value.TenantId, value.ChangedBy,
            AuditAction.WorkflowTaskReassigned, "WorkflowWorkItem", task.WorkItemId,
            task.DocumentId, task.WorkflowInstanceId, task.NodeId,
            new Dictionary<string, string>
            {
                ["previousAssignedUserId"] = task.AssignedUserId ?? string.Empty,
                ["previousAssignedRole"] = task.AssignedRole ?? string.Empty,
                ["assignedUserId"] = user ?? string.Empty,
                ["assignedRole"] = role ?? string.Empty
            }, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return (await FindWorkItemAsync(value.TenantId, value.WorkItemId, cancellationToken))!;
    }

    public async ValueTask<WorkflowRuntimeProcessingResult> ProcessDueActionsAsync(
        string workerId,
        int take,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(workerId) || workerId.Length > 200
            || take is < 1 or > 100)
            throw new ArgumentException("A bounded worker ID and batch size from 1 through 100 are required.");
        await ReconcileNotificationDeliveryAsync(cancellationToken);
        var deadlines = await ProcessAutomaticDeadlinesAsync(workerId, take, cancellationToken);
        var claimedStarts = new List<RuntimeQueueLease>();
        var claimed = new List<RuntimeQueueLease>();
        var claimedSla = new List<RuntimeQueueLease>();
        await using (var connection = await dataSource.OpenConnectionAsync(cancellationToken))
        await using (var transaction = await connection.BeginTransactionAsync(cancellationToken))
        {
            await using (var claimStarts = new NpgsqlCommand("""
                WITH due AS (
                    SELECT start_request_id FROM workflow_start_requests
                    WHERE (status IN ('Pending', 'Failed') AND available_at <= now())
                       OR (status = 'Processing' AND lease_expires_at <= now())
                    ORDER BY created_at FOR UPDATE SKIP LOCKED LIMIT @take)
                UPDATE workflow_start_requests r
                SET status = 'Processing', locked_by = @worker, locked_at = now(),
                    lease_expires_at = now() + interval '5 minutes', attempts = attempts + 1
                FROM due WHERE r.start_request_id = due.start_request_id
                RETURNING r.start_request_id, r.tenant_id, r.attempts
                """, connection, transaction))
            {
                claimStarts.Parameters.AddWithValue("take", take);
                claimStarts.Parameters.AddWithValue("worker", workerId);
                await using var reader = await claimStarts.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                    claimedStarts.Add(new(reader.GetGuid(0), reader.GetString(1), reader.GetInt32(2)));
            }
            await using var claim = new NpgsqlCommand("""
                WITH due AS (
                    SELECT scheduled_action_id
                    FROM workflow_scheduled_actions
                    WHERE (
                            status IN ('Pending', 'Failed')
                            AND due_at <= now() AND available_at <= now()
                          )
                       OR (
                            status = 'Processing'
                            AND lease_expires_at <= now()
                          )
                    ORDER BY due_at
                    FOR UPDATE SKIP LOCKED
                    LIMIT @take
                )
                UPDATE workflow_scheduled_actions a
                SET status = 'Processing', locked_by = @worker, locked_at = now(),
                    lease_expires_at = now() + interval '5 minutes', attempts = attempts + 1
                FROM due
                WHERE a.scheduled_action_id = due.scheduled_action_id
                RETURNING a.scheduled_action_id, a.tenant_id, a.attempts
                """, connection, transaction);
            claim.Parameters.AddWithValue("take", take);
            claim.Parameters.AddWithValue("worker", workerId);
            await using (var reader = await claim.ExecuteReaderAsync(cancellationToken))
            {
                while (await reader.ReadAsync(cancellationToken))
                    claimed.Add(new(reader.GetGuid(0), reader.GetString(1), reader.GetInt32(2)));
            }
            await using var claimSla = new NpgsqlCommand("""
                WITH due AS (
                    SELECT sla_action_id FROM workflow_task_sla_actions
                    WHERE (status IN ('Pending', 'Failed') AND due_at <= now() AND available_at <= now())
                       OR (status = 'Processing' AND lease_expires_at <= now())
                    ORDER BY due_at FOR UPDATE SKIP LOCKED LIMIT @take)
                UPDATE workflow_task_sla_actions a
                SET status = 'Processing', locked_by = @worker, locked_at = now(),
                    lease_expires_at = now() + interval '5 minutes', attempts = attempts + 1
                FROM due WHERE a.sla_action_id = due.sla_action_id
                RETURNING a.sla_action_id, a.tenant_id, a.attempts
                """, connection, transaction);
            claimSla.Parameters.AddWithValue("take", take);
            claimSla.Parameters.AddWithValue("worker", workerId);
            await using (var reader = await claimSla.ExecuteReaderAsync(cancellationToken))
                while (await reader.ReadAsync(cancellationToken))
                    claimedSla.Add(new(reader.GetGuid(0), reader.GetString(1), reader.GetInt32(2)));
            await transaction.CommitAsync(cancellationToken);
        }

        var completed = 0;
        var failed = 0;
        foreach (var lease in claimedStarts)
        {
            try { await ProcessStartRequestAsync(lease.TenantId, lease.Id, workerId, lease.Attempt, cancellationToken); completed++; }
            catch (Exception) { failed++; await MarkStartRequestFailedAsync(lease.TenantId, lease.Id, workerId, lease.Attempt, "Workflow start request failed.", cancellationToken); }
        }
        foreach (var lease in claimed)
        {
            try
            {
                await ProcessScheduledActionAsync(lease.TenantId, lease.Id, workerId, lease.Attempt, cancellationToken);
                completed++;
            }
            catch (Exception)
            {
                failed++;
                await MarkScheduledActionFailedAsync(lease.TenantId, lease.Id, workerId, lease.Attempt, "Workflow scheduled action failed.", cancellationToken);
            }
        }
        foreach (var lease in claimedSla)
        {
            try { await ProcessTaskSlaActionAsync(lease.TenantId, lease.Id, workerId, lease.Attempt, cancellationToken); completed++; }
            catch (Exception) { failed++; await MarkTaskSlaActionFailedAsync(lease.TenantId, lease.Id, workerId, lease.Attempt, "Workflow SLA action failed.", cancellationToken); }
        }

        var notifications = await ClaimNotificationsAsync(workerId, take, cancellationToken);
        foreach (var lease in notifications)
        {
            try
            {
                await QueueNotificationAsync(lease.TenantId, lease.Id, workerId, lease.Attempt, cancellationToken);
                completed++;
            }
            catch (Exception)
            {
                failed++;
                await MarkNotificationFailedAsync(lease.TenantId, lease.Id, workerId, lease.Attempt, "Workflow notification processing failed.", cancellationToken);
            }
        }
        return new(claimedStarts.Count + claimed.Count + claimedSla.Count + notifications.Count + deadlines.Claimed, completed + deadlines.Completed, failed + deadlines.Failed);
    }

    private async ValueTask ReconcileNotificationDeliveryAsync(CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand("""
            UPDATE workflow_notification_outbox n
            SET status = CASE j.status
                    WHEN 'Succeeded' THEN 'Sent'
                    WHEN 'DeadLettered' THEN 'DeadLettered'
                    ELSE 'Queued'
                END,
                sent_at = j.sent_at,
                last_error = CASE WHEN j.status = 'DeadLettered'
                    THEN left(concat_ws(': ', j.last_error_code, j.last_error_message), 2000)
                    ELSE NULL END,
                locked_by = NULL,
                locked_at = NULL,
                lease_expires_at = NULL
            FROM email_notification_jobs j
            WHERE n.email_notification_id = j.notification_id
              AND n.tenant_id = j.tenant_id
              AND n.status IN ('Queued', 'Sent', 'DeadLettered')
              AND n.status IS DISTINCT FROM CASE j.status
                    WHEN 'Succeeded' THEN 'Sent'
                    WHEN 'DeadLettered' THEN 'DeadLettered'
                    ELSE 'Queued'
                  END
            """);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private async ValueTask ProcessStartRequestAsync(
        string tenantId, Guid requestId, string workerId, int expectedAttempt,
        CancellationToken cancellationToken)
    {
        string requestedBy, documentName;
        Guid documentId, roomId, documentTypeId;
        await using (var connection = await dataSource.OpenConnectionAsync(cancellationToken))
        await using (var command = new NpgsqlCommand("""
            SELECT r.tenant_id, r.document_id, r.requested_by,
                   d.room_id, d.document_type_id, d.name
            FROM workflow_start_requests r
            JOIN documents d ON d.tenant_id = r.tenant_id AND d.document_id = r.document_id
            WHERE r.tenant_id = @tenant AND r.start_request_id = @id AND r.status = 'Processing'
              AND r.locked_by = @worker AND r.attempts = @attempt
              AND r.lease_expires_at >= now()
            """, connection))
        {
            command.Parameters.AddWithValue("tenant", tenantId);
            command.Parameters.AddWithValue("id", requestId);
            command.Parameters.AddWithValue("worker", workerId);
            command.Parameters.AddWithValue("attempt", expectedAttempt);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken)) return;
            if (!reader.GetString(0).Equals(tenantId, StringComparison.Ordinal)) return;
            documentId = reader.GetGuid(1); requestedBy = reader.GetString(2);
            roomId = reader.GetGuid(3); documentTypeId = reader.GetGuid(4); documentName = reader.GetString(5);
        }
        var instance = await StartForDocumentAsync(new(
            tenantId, roomId, documentId, documentName, documentTypeId,
            requestedBy, WorkflowStartSource.DocumentCreated), cancellationToken);
        await using var update = dataSource.CreateCommand("""
            UPDATE workflow_start_requests
            SET status = @status, completed_at = now(), locked_by = NULL, locked_at = NULL,
                lease_expires_at = NULL, last_error = NULL
            WHERE tenant_id = @tenant AND start_request_id = @id
              AND status = 'Processing' AND locked_by = @worker
              AND attempts = @attempt AND lease_expires_at >= now()
            """);
        update.Parameters.AddWithValue("status", instance is null ? "Skipped" : "Started");
        update.Parameters.AddWithValue("tenant", tenantId);
        update.Parameters.AddWithValue("id", requestId);
        update.Parameters.AddWithValue("worker", workerId);
        update.Parameters.AddWithValue("attempt", expectedAttempt);
        await update.ExecuteNonQueryAsync(cancellationToken);
    }

    private async ValueTask MarkStartRequestFailedAsync(
        string tenantId, Guid requestId, string workerId, int expectedAttempt, string error,
        CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand("""
            UPDATE workflow_start_requests
            SET status = 'Failed', available_at = now() + (LEAST(attempts, 6) * interval '1 minute'),
                last_error = left(@error, 2000), locked_by = NULL, locked_at = NULL,
                lease_expires_at = NULL
            WHERE tenant_id = @tenant AND start_request_id = @id
              AND status = 'Processing' AND locked_by = @worker
              AND attempts = @attempt AND lease_expires_at >= now()
            """);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("id", requestId);
        command.Parameters.AddWithValue("worker", workerId);
        command.Parameters.AddWithValue("attempt", expectedAttempt);
        command.Parameters.AddWithValue("error", error);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private async ValueTask ProcessTaskSlaActionAsync(
        string tenantId, Guid actionId, string workerId, int expectedAttempt,
        CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using var read = new NpgsqlCommand("""
            SELECT a.tenant_id, a.workflow_instance_id, a.task_group_id, a.node_id,
                   a.node_name, a.action_type, a.template_key, a.recipient,
                   a.escalation_role, g.status, g.completion_rule, g.minimum_completions,
                   g.rejection_rule, g.minimum_rejections, a.decision_reason,
                   a.configured_by, a.iteration_number, i.status, i.current_iteration
            FROM workflow_task_sla_actions a
            JOIN workflow_task_groups g
              ON g.tenant_id = a.tenant_id
             AND g.task_group_id = a.task_group_id
            JOIN workflow_instances i ON i.tenant_id = a.tenant_id
             AND i.workflow_instance_id = a.workflow_instance_id
            WHERE a.tenant_id = @tenant AND a.sla_action_id = @id
              AND a.status = 'Processing' AND a.locked_by = @worker
              AND a.attempts = @attempt AND a.lease_expires_at >= now()
            FOR UPDATE OF a, g, i
            """, connection, transaction);
        read.Parameters.AddWithValue("tenant", tenantId);
        read.Parameters.AddWithValue("id", actionId);
        read.Parameters.AddWithValue("worker", workerId);
        read.Parameters.AddWithValue("attempt", expectedAttempt);
        string nodeName, actionType, template, recipient, groupStatus;
        Guid instanceId, groupId, nodeId;
        string completionRule, rejectionRule, configuredBy, instanceStatus;
        int minimumCompletions, minimumRejections, iterationNumber, currentIteration;
        string? targetRole, decisionReason;
        await using (var reader = await read.ExecuteReaderAsync(cancellationToken))
        {
            if (!await reader.ReadAsync(cancellationToken)) return;
            if (!reader.GetString(0).Equals(tenantId, StringComparison.Ordinal)) return;
            instanceId = reader.GetGuid(1); groupId = reader.GetGuid(2);
            nodeId = reader.GetGuid(3); nodeName = reader.GetString(4); actionType = reader.GetString(5);
            template = reader.GetString(6); recipient = reader.GetString(7);
            targetRole = reader.IsDBNull(8) ? null : reader.GetString(8); groupStatus = reader.GetString(9);
            completionRule = reader.GetString(10); minimumCompletions = reader.GetInt32(11);
            rejectionRule = reader.GetString(12); minimumRejections = reader.GetInt32(13);
            decisionReason = reader.IsDBNull(14) ? null : reader.GetString(14);
            configuredBy = reader.GetString(15); iterationNumber = reader.GetInt32(16);
            instanceStatus = reader.GetString(17); currentIteration = reader.GetInt32(18);
        }
        if (groupStatus != "Active" || instanceStatus != "Running" || iterationNumber != currentIteration)
        {
            await using var cancel = new NpgsqlCommand("UPDATE workflow_task_sla_actions SET status = 'Cancelled', completed_at = now(), locked_by = NULL, locked_at = NULL, lease_expires_at = NULL WHERE tenant_id = @tenant AND sla_action_id = @id AND status = 'Processing' AND locked_by = @worker AND attempts = @attempt AND lease_expires_at >= now()", connection, transaction);
            cancel.Parameters.AddWithValue("tenant", tenantId);
            cancel.Parameters.AddWithValue("id", actionId);
            cancel.Parameters.AddWithValue("worker", workerId);
            cancel.Parameters.AddWithValue("attempt", expectedAttempt);
            await cancel.ExecuteNonQueryAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return;
        }

        var executedBy = $"system:sla:{workerId}";
        object previousValue = new { GroupStatus = groupStatus };
        object newValue = new { Action = actionType };
        string? outcome = null;

        if (actionType is "Reminder" or "Notify" or "Escalation")
            await CreateSlaNotificationsAsync(
                connection, transaction, tenantId, instanceId, groupId,
                nodeName, actionType, cancellationToken);

        if ((actionType == "Reassign" || actionType == "Escalation") && !string.IsNullOrWhiteSpace(targetRole))
        {
            previousValue = new { Assignment = "Existing task assignment" };
            await using var reassign = new NpgsqlCommand("""
                UPDATE workflow_work_items
                SET assigned_user_id = NULL, assigned_role = @role, row_version = row_version + 1
                WHERE tenant_id = @tenant AND task_group_id = @group
                  AND status IN ('Open', 'Waiting')
                """, connection, transaction);
            reassign.Parameters.AddWithValue("role", targetRole);
            reassign.Parameters.AddWithValue("tenant", tenantId);
            reassign.Parameters.AddWithValue("group", groupId);
            await reassign.ExecuteNonQueryAsync(cancellationToken);
            newValue = new { AssignedRole = targetRole };
        }
        else if (actionType is "AutoApprove" or "AutoReject")
        {
            var runtime = await LoadRuntimeAsync(connection, transaction, tenantId, instanceId, cancellationToken);
            var node = runtime.Graph.Nodes.SingleOrDefault(item => item.NodeId == nodeId)
                ?? throw new WorkflowRuntimeException("WorkflowSlaNodeMissing", "The overdue workflow node no longer exists.");
            if (node.NodeType != WorkflowNodeType.Approval)
                throw new WorkflowRuntimeException("WorkflowSlaApprovalRequired", "Automatic approval decisions require an Approval node.");

            await using (var signatureCheck = new NpgsqlCommand("""
                SELECT EXISTS (
                    SELECT 1 FROM workflow_work_items
                    WHERE tenant_id = @tenant AND task_group_id = @group
                      AND status IN ('Open', 'Waiting')
                      AND signature_requirement = 'Required')
                """, connection, transaction))
            {
                signatureCheck.Parameters.AddWithValue("tenant", tenantId);
                signatureCheck.Parameters.AddWithValue("group", groupId);
                if ((bool)(await signatureCheck.ExecuteScalarAsync(cancellationToken) ?? false))
                    throw new WorkflowRuntimeException(
                        "WorkflowSlaSignatureConflict",
                        "The automatic decision was blocked because this approval requires a governed signature.");
            }

            outcome = actionType == "AutoApprove" ? "Approved" : "Rejected";
            await using (var decide = new NpgsqlCommand("""
                UPDATE workflow_work_items
                SET status = 'Completed', outcome = @outcome, comment = @reason,
                    completed_by = @actor, completed_at = now(),
                    completed_document_version_id = (
                        SELECT current_version_id FROM documents d
                        WHERE d.tenant_id = @tenant AND d.document_id = workflow_work_items.document_id),
                    row_version = row_version + 1
                WHERE tenant_id = @tenant AND task_group_id = @group
                  AND status IN ('Open', 'Waiting')
                """, connection, transaction))
            {
                decide.Parameters.AddWithValue("outcome", outcome);
                decide.Parameters.AddWithValue("reason", NpgsqlDbType.Text, (object?)decisionReason ?? DBNull.Value);
                decide.Parameters.AddWithValue("actor", executedBy);
                decide.Parameters.AddWithValue("tenant", tenantId);
                decide.Parameters.AddWithValue("group", groupId);
                await decide.ExecuteNonQueryAsync(cancellationToken);
            }

            var group = new TaskGroupState(
                groupId, completionRule, minimumCompletions,
                rejectionRule, minimumRejections, groupStatus);
            var completion = await EvaluateTaskGroupAsync(
                connection, transaction, tenantId, group, WorkflowNodeType.Approval, cancellationToken);
            if (!completion.ShouldAdvance)
                throw new WorkflowRuntimeException("WorkflowSlaDecisionIncomplete", "The automatic SLA decision could not complete the approval group.");
            await AdvanceAsync(
                connection, transaction, tenantId, instanceId, runtime.Graph, node,
                completion.Outcome, executedBy, cancellationToken);
            newValue = new { Outcome = completion.Outcome, Automated = true };
        }
        else if (actionType == "Terminate")
        {
            previousValue = new { Status = instanceStatus, CurrentIteration = currentIteration };
            await ExecuteInstanceAsync(connection, transaction, """
                UPDATE workflow_instances
                SET status = 'Cancelled', completed_at = now(), updated_at = now(), row_version = row_version + 1
                WHERE tenant_id = @tenant AND workflow_instance_id = @instance AND status = 'Running';
                UPDATE workflow_work_items SET status = 'Cancelled', completed_at = now(), row_version = row_version + 1
                WHERE tenant_id = @tenant AND workflow_instance_id = @instance AND status IN ('Open', 'Waiting');
                UPDATE workflow_task_groups SET status = 'Cancelled', completed_at = now(), row_version = row_version + 1
                WHERE tenant_id = @tenant AND workflow_instance_id = @instance AND status = 'Active';
                UPDATE workflow_parallel_joins SET status = 'Cancelled'
                WHERE tenant_id = @tenant AND workflow_instance_id = @instance AND status = 'Waiting';
                UPDATE workflow_repeat_states SET status = 'Cancelled', completed_at = now(), updated_at = now(), row_version = row_version + 1
                WHERE tenant_id = @tenant AND workflow_instance_id = @instance AND status = 'Active';
                UPDATE workflow_scheduled_actions SET status = 'Completed', completed_at = now(), locked_by = NULL, locked_at = NULL, lease_expires_at = NULL
                WHERE tenant_id = @tenant AND workflow_instance_id = @instance AND status IN ('Pending', 'Processing', 'Failed');
                """, tenantId, instanceId, cancellationToken);
            await using (var cancelSla = new NpgsqlCommand("""
                UPDATE workflow_task_sla_actions
                SET status = 'Cancelled', completed_at = now(), locked_by = NULL, locked_at = NULL,
                    lease_expires_at = NULL
                WHERE tenant_id = @tenant AND workflow_instance_id = @instance
                  AND sla_action_id <> @current_sla AND status IN ('Pending', 'Processing', 'Failed')
                """, connection, transaction))
            {
                cancelSla.Parameters.AddWithValue("tenant", tenantId);
                cancelSla.Parameters.AddWithValue("instance", instanceId);
                cancelSla.Parameters.AddWithValue("current_sla", actionId);
                await cancelSla.ExecuteNonQueryAsync(cancellationToken);
            }
            outcome = "Terminated";
            newValue = new { Status = "Cancelled", Termination = "SLA" };
            await ResolveWorkflowInstanceNotificationsAsync(
                connection, transaction, tenantId, instanceId, cancellationToken);
            await CreateWorkflowCompletedNotificationAsync(
                connection, transaction, tenantId, instanceId, "Terminated", cancellationToken);
        }

        await using (var notification = new NpgsqlCommand("""
            INSERT INTO workflow_notification_outbox (
                notification_id, tenant_id, workflow_instance_id, node_id, template_key, payload_json, iteration_number)
            VALUES (@id, @tenant, @instance, @node, @template,
                    jsonb_build_object('recipient', @recipient, 'nodeName', @name, 'slaAction', @type),
                    (SELECT current_iteration FROM workflow_instances WHERE tenant_id = @tenant AND workflow_instance_id = @instance))
            ON CONFLICT (workflow_instance_id, node_id, template_key, iteration_number) DO NOTHING
            """, connection, transaction))
        {
            notification.Parameters.AddWithValue("id", Guid.NewGuid());
            notification.Parameters.AddWithValue("tenant", tenantId);
            notification.Parameters.AddWithValue("instance", instanceId);
            notification.Parameters.AddWithValue("node", nodeId);
            notification.Parameters.AddWithValue("template", template);
            notification.Parameters.AddWithValue("recipient", recipient);
            notification.Parameters.AddWithValue("name", nodeName);
            notification.Parameters.AddWithValue("type", actionType);
            await notification.ExecuteNonQueryAsync(cancellationToken);
        }

        var operationType = actionType switch
        {
            "Reassign" => "SlaReassigned",
            "Escalation" => "SlaEscalated",
            "AutoApprove" => "SlaAutoApproved",
            "AutoReject" => "SlaAutoRejected",
            "Terminate" => "SlaTerminated",
            _ => "SlaNotified"
        };
        await InsertOperationAsync(
            connection, transaction, tenantId, instanceId, null, operationType,
            previousValue, newValue, decisionReason, executedBy, cancellationToken);
        await InsertSlaActionHistoryAsync(
            connection, transaction, tenantId, instanceId, groupId, actionId,
            nodeId, nodeName, actionType, iterationNumber, outcome, decisionReason,
            previousValue, newValue, configuredBy, executedBy, cancellationToken);

        if (actionType is "Reassign" or "Escalation" or "AutoApprove" or "AutoReject" or "Terminate")
            await ReleaseWorkflowEditLeasesAsync(
                connection, transaction, tenantId, instanceId,
                $"WorkflowSla{actionType}", cancellationToken);

        await using (var complete = new NpgsqlCommand("UPDATE workflow_task_sla_actions SET status = 'Completed', completed_at = now(), locked_by = NULL, locked_at = NULL, lease_expires_at = NULL, last_error = NULL WHERE tenant_id = @tenant AND sla_action_id = @id AND status = 'Processing' AND locked_by = @worker AND attempts = @attempt AND lease_expires_at >= now()", connection, transaction))
        {
            complete.Parameters.AddWithValue("tenant", tenantId);
            complete.Parameters.AddWithValue("id", actionId);
            complete.Parameters.AddWithValue("worker", workerId);
            complete.Parameters.AddWithValue("attempt", expectedAttempt);
            await complete.ExecuteNonQueryAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
    }

    private static async ValueTask InsertSlaActionHistoryAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string tenantId,
        Guid instanceId, Guid groupId, Guid actionId, Guid nodeId, string nodeName,
        string actionType, int iterationNumber, string? outcome, string? reason,
        object previousValue, object newValue, string configuredBy, string executedBy,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            INSERT INTO workflow_sla_action_history (
                history_id, tenant_id, workflow_instance_id, task_group_id, sla_action_id,
                node_id, node_name, action_type, iteration_number, outcome, reason,
                previous_value_json, new_value_json, configured_by, executed_by)
            VALUES (@history, @tenant, @instance, @group, @action, @node, @name, @type,
                    @iteration, @outcome, @reason, @previous, @new, @configured_by, @executed_by)
            ON CONFLICT (sla_action_id) DO NOTHING
            """, connection, transaction);
        command.Parameters.AddWithValue("history", Guid.NewGuid());
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("instance", instanceId);
        command.Parameters.AddWithValue("group", groupId);
        command.Parameters.AddWithValue("action", actionId);
        command.Parameters.AddWithValue("node", nodeId);
        command.Parameters.AddWithValue("name", nodeName);
        command.Parameters.AddWithValue("type", actionType);
        command.Parameters.AddWithValue("iteration", iterationNumber);
        command.Parameters.AddWithValue("outcome", NpgsqlDbType.Text, (object?)outcome ?? DBNull.Value);
        command.Parameters.AddWithValue("reason", NpgsqlDbType.Text, (object?)reason ?? DBNull.Value);
        command.Parameters.AddWithValue("previous", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(previousValue, JsonOptions));
        command.Parameters.AddWithValue("new", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(newValue, JsonOptions));
        command.Parameters.AddWithValue("configured_by", configuredBy);
        command.Parameters.AddWithValue("executed_by", executedBy);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private async ValueTask MarkTaskSlaActionFailedAsync(
        string tenantId, Guid actionId, string workerId, int expectedAttempt, string error,
        CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand("""
            UPDATE workflow_task_sla_actions
            SET status = 'Failed', available_at = now() + (LEAST(attempts, 6) * interval '1 minute'),
                last_error = left(@error, 2000), locked_by = NULL, locked_at = NULL,
                lease_expires_at = NULL
            WHERE tenant_id = @tenant AND sla_action_id = @id
              AND status = 'Processing' AND locked_by = @worker
              AND attempts = @attempt AND lease_expires_at >= now()
            """);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("id", actionId);
        command.Parameters.AddWithValue("worker", workerId);
        command.Parameters.AddWithValue("attempt", expectedAttempt);
        command.Parameters.AddWithValue("error", error);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private async ValueTask<List<RuntimeQueueLease>> ClaimNotificationsAsync(
        string workerId, int take, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using var command = new NpgsqlCommand("""
            WITH due AS (
                SELECT notification_id FROM workflow_notification_outbox
                WHERE (status IN ('Pending', 'Failed') AND available_at <= now())
                   OR (status = 'Processing' AND lease_expires_at <= now())
                ORDER BY created_at FOR UPDATE SKIP LOCKED LIMIT @take
            )
            UPDATE workflow_notification_outbox n
            SET status = 'Processing', locked_by = @worker, locked_at = now(),
                lease_expires_at = now() + interval '5 minutes', attempts = attempts + 1
            FROM due WHERE n.notification_id = due.notification_id
            RETURNING n.notification_id, n.tenant_id, n.attempts
            """, connection, transaction);
        command.Parameters.AddWithValue("take", take);
        command.Parameters.AddWithValue("worker", workerId);
        var values = new List<RuntimeQueueLease>();
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
            while (await reader.ReadAsync(cancellationToken))
                values.Add(new(reader.GetGuid(0), reader.GetString(1), reader.GetInt32(2)));
        await transaction.CommitAsync(cancellationToken);
        return values;
    }

    private async ValueTask QueueNotificationAsync(
        string tenantId, Guid notificationId, string workerId, int expectedAttempt,
        CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using var read = new NpgsqlCommand("""
            SELECT n.tenant_id, n.workflow_instance_id, n.template_key, n.payload_json,
                   i.room_id, i.started_by, i.workflow_name, i.document_name, i.current_node_name
            FROM workflow_notification_outbox n
            JOIN workflow_instances i ON i.tenant_id = n.tenant_id AND i.workflow_instance_id = n.workflow_instance_id
            WHERE n.tenant_id = @tenant AND n.notification_id = @id
              AND n.status = 'Processing' AND n.locked_by = @worker
              AND n.attempts = @attempt AND n.lease_expires_at >= now()
            FOR UPDATE OF n
            """, connection, transaction);
        read.Parameters.AddWithValue("tenant", tenantId);
        read.Parameters.AddWithValue("id", notificationId);
        read.Parameters.AddWithValue("worker", workerId);
        read.Parameters.AddWithValue("attempt", expectedAttempt);
        Guid instanceId;
        string template;
        string payload;
        Guid roomId;
        string startedBy;
        string workflowName;
        string documentName;
        string? nodeName;
        await using (var reader = await read.ExecuteReaderAsync(cancellationToken))
        {
            if (!await reader.ReadAsync(cancellationToken)) return;
            if (!reader.GetString(0).Equals(tenantId, StringComparison.Ordinal)) return;
            instanceId = reader.GetGuid(1);
            template = reader.GetString(2);
            payload = reader.GetString(3);
            roomId = reader.GetGuid(4);
            startedBy = reader.GetString(5);
            workflowName = reader.GetString(6);
            documentName = reader.GetString(7);
            nodeName = reader.IsDBNull(8) ? null : reader.GetString(8);
        }

        using var payloadDocument = JsonDocument.Parse(payload);
        if (payloadDocument.RootElement.TryGetProperty("nodeName", out var configuredNodeName)
            && !string.IsNullOrWhiteSpace(configuredNodeName.GetString()))
            nodeName = configuredNodeName.GetString();
        var recipient = payloadDocument.RootElement.TryGetProperty("recipient", out var configured)
            ? configured.GetString()?.Trim()
            : null;
        var excludedUser = payloadDocument.RootElement.TryGetProperty("excludedUser", out var excluded)
            ? excluded.GetString()?.Trim()
            : null;
        var recipients = await ResolveNotificationRecipientsAsync(
            connection, transaction, tenantId, instanceId, startedBy, recipient, excludedUser, cancellationToken);
        if (recipients.Count == 0)
            throw new WorkflowRuntimeException("WorkflowNotificationRecipientUnavailable", "No active email recipient could be resolved for the workflow notification.");

        var templateValue = await ReadNotificationTemplateAsync(connection, transaction, tenantId, template, cancellationToken)
            ?? await ReadNotificationTemplateAsync(connection, transaction, tenantId, "workflow-notification", cancellationToken)
            ?? throw new WorkflowRuntimeException("WorkflowNotificationTemplateUnavailable", "No governed workflow notification template is configured.");
        var subjectTokens = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["workflowInstanceId"] = instanceId.ToString(),
            ["workflowName"] = SanitizeEmailSubjectValue(workflowName),
            ["documentName"] = SanitizeEmailSubjectValue(documentName),
            ["nodeName"] = SanitizeEmailSubjectValue(nodeName ?? "Notification")
        };
        var bodyTokens = templateValue.Format == "Html"
            ? subjectTokens.ToDictionary(token => token.Key,
                token => WebUtility.HtmlEncode(token.Value), StringComparer.OrdinalIgnoreCase)
            : subjectTokens;
        var subject = SanitizeEmailSubjectValue(RenderTemplate(templateValue.Subject, subjectTokens));
        var body = RenderTemplate(templateValue.Body, bodyTokens);
        if (subject.Length is < 1 or > 998 || body.Length > 200_000)
            throw new WorkflowRuntimeException(
                "WorkflowNotificationRenderedContentInvalid",
                "The rendered notification subject or body exceeds its governed delivery limit.");
        await using (var insert = new NpgsqlCommand("""
            INSERT INTO email_notification_jobs (
                notification_id, tenant_id, room_id, requested_by_user_id, idempotency_key,
                correlation_id, to_addresses_json, subject, body, body_format, max_attempts)
            VALUES (@id, @tenant, @room, @requested_by, @idempotency, @correlation,
                    @to, @subject, @body, @format, 5)
            ON CONFLICT (tenant_id, idempotency_key) WHERE idempotency_key IS NOT NULL DO NOTHING
            """, connection, transaction))
        {
            insert.Parameters.AddWithValue("id", notificationId);
            insert.Parameters.AddWithValue("tenant", tenantId);
            insert.Parameters.AddWithValue("room", roomId);
            insert.Parameters.AddWithValue("requested_by", startedBy);
            insert.Parameters.AddWithValue("idempotency", $"workflow:{instanceId}:{notificationId}");
            insert.Parameters.AddWithValue("correlation", instanceId.ToString());
            insert.Parameters.AddWithValue("to", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(recipients));
            insert.Parameters.AddWithValue("subject", subject);
            insert.Parameters.AddWithValue("body", body);
            insert.Parameters.AddWithValue("format", templateValue.Format);
            await insert.ExecuteNonQueryAsync(cancellationToken);
        }
        await using var update = new NpgsqlCommand("""
            UPDATE workflow_notification_outbox
            SET status = 'Queued', email_notification_id = @email, sent_at = NULL,
                locked_by = NULL, locked_at = NULL, lease_expires_at = NULL, last_error = NULL
            WHERE tenant_id = @tenant AND notification_id = @id
              AND status = 'Processing' AND locked_by = @worker
              AND attempts = @attempt AND lease_expires_at >= now()
            """, connection, transaction);
        update.Parameters.AddWithValue("tenant", tenantId);
        update.Parameters.AddWithValue("email", notificationId);
        update.Parameters.AddWithValue("id", notificationId);
        update.Parameters.AddWithValue("worker", workerId);
        update.Parameters.AddWithValue("attempt", expectedAttempt);
        await update.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private static async ValueTask<(string Subject, string Body, string Format)?> ReadNotificationTemplateAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string tenantId,
        string templateKey, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            SELECT subject_template, body_template, body_format
            FROM workflow_notification_templates WHERE tenant_id = @tenant AND template_key = @key
            """, connection, transaction);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("key", templateKey.ToLowerInvariant());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken)
            ? (reader.GetString(0), reader.GetString(1), reader.GetString(2))
            : null;
    }

    private static string RenderTemplate(string template, IReadOnlyDictionary<string, string> tokens)
    {
        foreach (var token in tokens) template = template.Replace($"{{{token.Key}}}", token.Value, StringComparison.OrdinalIgnoreCase);
        return template;
    }

    private static string SanitizeEmailSubjectValue(string value) =>
        string.Concat(value.Select(character => char.IsControl(character) ? ' ' : character)).Trim();

    private static async ValueTask<IReadOnlyList<string>> ResolveNotificationRecipientsAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string tenantId,
        Guid instanceId, string startedBy, string? recipient, string? excludedUser,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(recipient) && recipient.Contains('@')) return [recipient];
        if (string.Equals(recipient, "prior-participants", StringComparison.OrdinalIgnoreCase)
            || string.Equals(recipient, "previous-participants", StringComparison.OrdinalIgnoreCase))
        {
            await using var prior = new NpgsqlCommand("""
                SELECT DISTINCT u.email
                FROM workflow_work_items wi
                JOIN users u ON u.tenant_id = wi.tenant_id AND u.is_active
                LEFT JOIN external_user_identities e ON e.user_id = u.user_id
                WHERE wi.tenant_id = @tenant AND wi.workflow_instance_id = @instance
                  AND (@all_iterations OR wi.iteration_number < (
                      SELECT current_iteration FROM workflow_instances
                      WHERE tenant_id = @tenant AND workflow_instance_id = @instance))
                  AND (@excluded = '' OR lower(COALESCE(wi.completed_by, wi.assigned_user_id, '')) <> lower(@excluded))
                  AND (
                      u.user_id::text = COALESCE(wi.completed_by, wi.assigned_user_id)
                      OR lower(u.email) = lower(COALESCE(wi.completed_by, wi.assigned_user_id))
                      OR e.provider_subject = COALESCE(wi.completed_by, wi.assigned_user_id))
                """, connection, transaction);
            prior.Parameters.AddWithValue("tenant", tenantId);
            prior.Parameters.AddWithValue("instance", instanceId);
            prior.Parameters.AddWithValue("all_iterations", string.Equals(recipient, "previous-participants", StringComparison.OrdinalIgnoreCase));
            prior.Parameters.AddWithValue("excluded", excludedUser ?? string.Empty);
            var participantEmails = new List<string>();
            await using var priorReader = await prior.ExecuteReaderAsync(cancellationToken);
            while (await priorReader.ReadAsync(cancellationToken)) participantEmails.Add(priorReader.GetString(0));
            return participantEmails;
        }
        var role = recipient?.StartsWith("role:", StringComparison.OrdinalIgnoreCase) == true
            ? recipient[5..].Trim()
            : null;
        await using var command = new NpgsqlCommand(role is null ? """
            SELECT DISTINCT u.email FROM users u
            LEFT JOIN external_user_identities e ON e.user_id = u.user_id
            WHERE u.tenant_id = @tenant AND u.is_active
              AND (u.user_id::text = @started_by OR lower(u.email) = lower(@started_by) OR e.provider_subject = @started_by)
            """ : """
            SELECT DISTINCT u.email FROM users u
            LEFT JOIN saas_memberships m ON m.tenant_id = u.tenant_id AND m.user_id = u.user_id AND m.status = 'Active'
            LEFT JOIN user_roles ur ON ur.user_id = u.user_id
            LEFT JOIN roles r ON r.role_id = ur.role_id AND r.tenant_id = u.tenant_id
            WHERE u.tenant_id = @tenant AND u.is_active
              AND (lower(m.content_role) = lower(@role) OR lower(r.role_code) = lower(@role) OR lower(r.display_name) = lower(@role))
            """, connection, transaction);
        command.Parameters.AddWithValue("tenant", tenantId);
        if (role is null) command.Parameters.AddWithValue("started_by", startedBy);
        else command.Parameters.AddWithValue("role", role);
        var values = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) values.Add(reader.GetString(0));
        return values;
    }

    private async ValueTask ProcessScheduledActionAsync(
        string tenantId,
        Guid actionId,
        string workerId,
        int expectedAttempt,
        CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        const string sql = """
            SELECT a.tenant_id, a.workflow_instance_id, a.node_id
            FROM workflow_scheduled_actions a
            WHERE a.tenant_id = @tenant AND a.scheduled_action_id = @id
              AND a.status = 'Processing' AND a.locked_by = @worker
              AND a.attempts = @attempt AND a.lease_expires_at >= now()
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("id", actionId);
        command.Parameters.AddWithValue("worker", workerId);
        command.Parameters.AddWithValue("attempt", expectedAttempt);
        Guid instanceId;
        Guid nodeId;
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            if (!await reader.ReadAsync(cancellationToken)) return;
            if (!reader.GetString(0).Equals(tenantId, StringComparison.Ordinal)) return;
            instanceId = reader.GetGuid(1);
            nodeId = reader.GetGuid(2);
        }
        var runtime = await LoadRuntimeAsync(connection, transaction, tenantId, instanceId, cancellationToken);
        await using (var lease = new NpgsqlCommand("""
            SELECT 1 FROM workflow_scheduled_actions WHERE tenant_id=@tenant AND scheduled_action_id=@id
              AND status='Processing' AND locked_by=@worker AND attempts=@attempt AND lease_expires_at>=now() FOR UPDATE
            """, connection, transaction))
        {
            lease.Parameters.AddWithValue("tenant",tenantId);lease.Parameters.AddWithValue("id",actionId);
            lease.Parameters.AddWithValue("worker",workerId);lease.Parameters.AddWithValue("attempt",expectedAttempt);
            if (await lease.ExecuteScalarAsync(cancellationToken) is null || runtime.Instance.Status != WorkflowInstanceStatus.Running) return;
        }
        var node = runtime.Graph.Nodes.Single(item => item.NodeId == nodeId);
        if (node.NodeType == WorkflowNodeType.WaitForEvidence
            && !await IsEvidenceGateSatisfiedAsync(
                connection, transaction, tenantId, instanceId, node, cancellationToken))
        {
            await using var retry = new NpgsqlCommand("""
                UPDATE workflow_scheduled_actions
                SET status = 'Pending', due_at = now() + interval '30 seconds',
                    available_at = now(), locked_by = NULL, locked_at = NULL,
                    lease_expires_at = NULL, last_error = NULL
                WHERE tenant_id = @tenant AND scheduled_action_id = @id
                  AND status = 'Processing'
                  AND locked_by = @worker AND attempts = @attempt AND lease_expires_at >= now()
                """, connection, transaction);
            retry.Parameters.AddWithValue("tenant", tenantId);
            retry.Parameters.AddWithValue("id", actionId);
            retry.Parameters.AddWithValue("worker", workerId);
            retry.Parameters.AddWithValue("attempt", expectedAttempt);
            await retry.ExecuteNonQueryAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return;
        }
        string scheduledOutcome;
        if (node.NodeType == WorkflowNodeType.ValidateEvidence)
        {
            var evidenceState = await ReadEvidenceValidationOutcomeAsync(
                connection, transaction, tenantId, instanceId, node, cancellationToken);
            if (evidenceState is null)
            {
                await RescheduleGateAsync(connection, transaction, tenantId, actionId,
                    workerId, expectedAttempt, cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return;
            }
            scheduledOutcome = evidenceState;
        }
        else if (node.NodeType == WorkflowNodeType.GenerateDocument)
        {
            var generationState = await ReadGenerationGateOutcomeAsync(
                connection, transaction, tenantId, instanceId, node, cancellationToken);
            if (generationState is null)
            {
                await RescheduleGateAsync(connection, transaction, tenantId, actionId,
                    workerId, expectedAttempt, cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return;
            }
            scheduledOutcome = generationState;
        }
        else if (node.NodeType is WorkflowNodeType.IntegrationAction or WorkflowNodeType.WebhookApiCall)
        {
            var integrationState = await ReadIntegrationGateOutcomeAsync(
                connection, transaction, tenantId, instanceId, node, cancellationToken);
            if (integrationState is null)
            {
                await RescheduleGateAsync(connection, transaction, tenantId, actionId,
                    workerId, expectedAttempt, cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return;
            }
            scheduledOutcome = integrationState;
        }
        else if (node.NodeType == WorkflowNodeType.RequestSignature)
        {
            var signatureState = await ReadSignatureGateOutcomeAsync(
                connection, transaction, tenantId, instanceId, node, cancellationToken);
            if (signatureState is null)
            {
                await RescheduleGateAsync(connection, transaction, tenantId, actionId,
                    workerId, expectedAttempt, cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return;
            }
            scheduledOutcome = signatureState;
        }
        else if (node.NodeType is WorkflowNodeType.ExternalRequest or WorkflowNodeType.RequestCorrection)
        {
            var externalState = await ReadExternalRequestGateOutcomeAsync(
                connection, transaction, tenantId, instanceId, node, cancellationToken);
            if (externalState is null)
            {
                await RescheduleGateAsync(connection, transaction, tenantId, actionId,
                    workerId, expectedAttempt, cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return;
            }
            scheduledOutcome = externalState;
        }
        else if (node.NodeType == WorkflowNodeType.RepeatUntil)
        {
            scheduledOutcome = "Repeat";
        }
        else
        {
            scheduledOutcome = node.NodeType == WorkflowNodeType.WaitForEvidence
                ? "Satisfied" : "Elapsed";
        }
        await AdvanceAsync(
            connection, transaction, tenantId, instanceId, runtime.Graph, node,
            scheduledOutcome,
            $"worker:{workerId}", cancellationToken);
        await using var complete = new NpgsqlCommand("""
            UPDATE workflow_scheduled_actions
            SET status = 'Completed', completed_at = now(), locked_by = NULL, locked_at = NULL,
                lease_expires_at = NULL
            WHERE tenant_id = @tenant AND scheduled_action_id = @id
              AND status = 'Processing' AND locked_by = @worker
              AND attempts = @attempt AND lease_expires_at >= now()
            """, connection, transaction);
        complete.Parameters.AddWithValue("tenant", tenantId);
        complete.Parameters.AddWithValue("id", actionId);
        complete.Parameters.AddWithValue("worker", workerId);
        complete.Parameters.AddWithValue("attempt", expectedAttempt);
        await complete.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private async ValueTask AdvanceAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid instanceId,
        WorkflowGraphDefinition graph,
        WorkflowNodeDefinition current,
        string? outcome,
        string actorUserId,
        CancellationToken cancellationToken,
        Guid? arrivedFromNodeId = null)
    {
        var metadata = new Dictionary<string, string?>(
            await ReadDecisionContextAsync(connection, transaction, tenantId, instanceId, cancellationToken),
            StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(outcome)) metadata["task.outcome"] = outcome;
        for (var guard = 0; guard < graph.Nodes.Count * 25; guard++)
        {
            if (WorkflowExternalRequestSetupPolicy.IsConfigured(current) && outcome is not null)
            {
                outcome = WorkflowConfiguredExternalRequest.NormalizeOutcome(outcome);
                await RecordConfiguredExternalOutcomeAsync(connection, transaction, tenantId, instanceId, current, outcome, actorUserId, cancellationToken);
                metadata["task.outcome"] = outcome;
            }
            var requirementStates = await SynchronizeRequirementsAsync(connection, transaction, tenantId, instanceId, graph, current.NodeId, actorUserId, cancellationToken);
            WorkflowRequirementPolicy.EnsureCheckpoint(graph, current.NodeId, requirementStates);
            var checkedItems = WorkflowRequirementPolicy.Selected(graph, current.NodeId, WorkflowRequirementBindingPurpose.Check);
            if (checkedItems.Count > 0)
                metadata["requirements.complete"] = checkedItems.All(id => WorkflowRequirementPolicy.IsSatisfied(requirementStates.GetValueOrDefault(id))) ? "true" : "false";
            var reviewedItems = WorkflowRequirementPolicy.Selected(graph, current.NodeId, WorkflowRequirementBindingPurpose.Review);
            if (current.NodeType == WorkflowNodeType.HumanTask && outcome is null && reviewedItems.Count > 0
                && WorkflowRequirementPolicy.Selected(graph, current.NodeId, WorkflowRequirementBindingPurpose.Fulfil).Count == 0
                && !reviewedItems.Any(id => requirementStates.GetValueOrDefault(id) == WorkflowRequirementStatus.AwaitingReview))
            {
                outcome = "Completed";
                metadata["task.outcome"] = outcome;
            }
            if (current.NodeType == WorkflowNodeType.ParallelJoin)
            {
                if (arrivedFromNodeId is null)
                    throw new WorkflowRuntimeException("ParallelArrivalMissing", $"Parallel join '{current.Name}' did not receive a source branch.");
                var incomingCount = graph.Edges.Count(edge => edge.TargetNodeId == current.NodeId);
                if (!await ArriveAtParallelJoinAsync(
                        connection, transaction, tenantId, instanceId, current,
                        arrivedFromNodeId.Value, incomingCount, cancellationToken))
                {
                    await SetCurrentNodeAsync(connection, transaction, tenantId, instanceId, current, cancellationToken);
                    return;
                }
                await InsertTransitionAsync(
                    connection, transaction, tenantId, instanceId, current.NodeId, current.Name,
                    current, "ParallelJoined", null, JoinDescription(current), actorUserId, cancellationToken);
                arrivedFromNodeId = null;
            }

            if (current.NodeType is WorkflowNodeType.HumanTask or WorkflowNodeType.Approval && outcome is null)
            {
                await CreateWorkItemAsync(
                    connection, transaction, tenantId, instanceId, current, actorUserId, cancellationToken);
                await SetCurrentNodeAsync(connection, transaction, tenantId, instanceId, current, cancellationToken);
                return;
            }

            if (current.NodeType is WorkflowNodeType.Timer or WorkflowNodeType.Escalation && outcome is null)
            {
                await ScheduleAsync(connection, transaction, tenantId, instanceId, current, cancellationToken);
                await SetCurrentNodeAsync(connection, transaction, tenantId, instanceId, current, cancellationToken);
                return;
            }

            if (current.NodeType == WorkflowNodeType.WaitForEvidence && outcome is null
                && !await IsEvidenceGateSatisfiedAsync(
                    connection, transaction, tenantId, instanceId, current, cancellationToken))
            {
                await ScheduleEvidenceGateAsync(
                    connection, transaction, tenantId, instanceId, current, cancellationToken);
                await SetCurrentNodeAsync(connection, transaction, tenantId, instanceId, current, cancellationToken);
                return;
            }

            if (current.NodeType == WorkflowNodeType.ValidateEvidence && outcome is null)
            {
                await InitializeEvidenceValidationAsync(
                    connection, transaction, tenantId, instanceId, current, actorUserId,
                    cancellationToken);
                var evidenceState = await ReadEvidenceValidationOutcomeAsync(
                    connection, transaction, tenantId, instanceId, current, cancellationToken);
                if (evidenceState is null)
                {
                    await ScheduleEvidenceValidationGateAsync(
                        connection, transaction, tenantId, instanceId, current, cancellationToken);
                    await SetCurrentNodeAsync(
                        connection, transaction, tenantId, instanceId, current, cancellationToken);
                    return;
                }
                outcome = evidenceState;
                metadata["task.outcome"] = outcome;
            }

            if (outcome is null && WorkflowAutomaticDeadlinePolicy.IsBackgroundOperation(current)
                && graph.Nodes.Any(WorkflowAutomaticDeadlinePolicy.Enabled))
                await EnsureNoUncertainBackgroundWorkAsync(connection, transaction, tenantId, instanceId, cancellationToken);

            if (current.NodeType == WorkflowNodeType.RequestSignature && outcome is null)
            {
                await CreateRuntimeSignatureEnvelopeAsync(
                    connection, transaction, tenantId, instanceId, graph, current, actorUserId,
                    cancellationToken);
                await ScheduleSignatureGateAsync(
                    connection, transaction, tenantId, instanceId, current, cancellationToken);
                await SetCurrentNodeAsync(
                    connection, transaction, tenantId, instanceId, current, cancellationToken);
                return;
            }

            if (current.NodeType is WorkflowNodeType.IntegrationAction or WorkflowNodeType.WebhookApiCall
                && outcome is null)
            {
                await CreateRuntimeIntegrationJobAsync(
                    connection, transaction, tenantId, instanceId, current, actorUserId,
                    metadata, cancellationToken);
                await ScheduleIntegrationGateAsync(
                    connection, transaction, tenantId, instanceId, current, cancellationToken);
                await SetCurrentNodeAsync(
                    connection, transaction, tenantId, instanceId, current, cancellationToken);
                return;
            }

            if (current.NodeType == WorkflowNodeType.GenerateDocument && outcome is null)
            {
                await CreateRuntimeGenerationJobAsync(
                    connection, transaction, tenantId, instanceId, current, actorUserId,
                    cancellationToken);
                await ScheduleGenerationGateAsync(
                    connection, transaction, tenantId, instanceId, current, cancellationToken);
                await SetCurrentNodeAsync(
                    connection, transaction, tenantId, instanceId, current, cancellationToken);
                return;
            }

            if (current.NodeType is WorkflowNodeType.ExternalRequest or WorkflowNodeType.RequestCorrection
                && outcome is null)
            {
                outcome = await CreateRuntimeExternalRequestAsync(
                    connection, transaction, tenantId, instanceId, current, actorUserId,
                    cancellationToken);
                if (outcome is not null)
                {
                    metadata["task.outcome"] = outcome;
                    continue;
                }
                await ScheduleExternalRequestGateAsync(
                    connection, transaction, tenantId, instanceId, current, cancellationToken);
                await SetCurrentNodeAsync(
                    connection, transaction, tenantId, instanceId, current, cancellationToken);
                return;
            }

            if (current.NodeType is WorkflowNodeType.SetMetadata or WorkflowNodeType.ChangeDocumentStatus
                or WorkflowNodeType.MoveDocument or WorkflowNodeType.AssignOwner
                or WorkflowNodeType.EvidenceRequirement or WorkflowNodeType.ResolveParticipant
                or WorkflowNodeType.UpdateParticipant or WorkflowNodeType.AddSupportingFile)
            {
                await ExecuteDocumentActionAsync(
                    connection, transaction, tenantId, instanceId, current, actorUserId, cancellationToken);
                if (current.NodeType == WorkflowNodeType.SetMetadata)
                    await RefreshDecisionContextAsync(
                        connection, transaction, tenantId, instanceId, metadata, cancellationToken);
            }

            if (current.NodeType == WorkflowNodeType.Notification)
                await EnqueueNotificationAsync(connection, transaction, tenantId, instanceId, current, cancellationToken);

            if (current.NodeType is WorkflowNodeType.SendEmail or WorkflowNodeType.SendSms)
                await EnqueueParticipantCommunicationAsync(
                    connection, transaction, tenantId, instanceId, current, actorUserId,
                    cancellationToken);

            if (current.NodeType == WorkflowNodeType.OcrClassificationExtraction)
                await QueueEvidenceAnalysisAsync(
                    connection, transaction, tenantId, instanceId, current, actorUserId,
                    cancellationToken);

            if (current.NodeType == WorkflowNodeType.SlaGate && outcome is null)
            {
                outcome = await EvaluateSlaGateAsync(
                    connection, transaction, tenantId, instanceId, current, actorUserId,
                    cancellationToken);
                metadata["task.outcome"] = outcome;
            }

            if (current.NodeType == WorkflowNodeType.RepeatUntil && outcome is null)
            {
                var evaluatedNode = checkedItems.Count == 0 ? current : current with
                {
                    Configuration = new Dictionary<string, string>(current.Configuration)
                    {
                        ["successCondition"] = "{\"rules\":[{\"field\":\"requirements.complete\",\"operator\":\"Equals\",\"value\":\"true\"}]}"
                    }
                };
                outcome = await EvaluateRepeatUntilAsync(
                    connection, transaction, tenantId, instanceId, evaluatedNode,
                    metadata, actorUserId, cancellationToken);
                if (outcome == "TimedOut" && WorkflowAutomaticDeadlinePolicy.Enabled(current))
                    await CloseTimedOutRepeatWorkAsync(connection, transaction, tenantId, instanceId, graph, current, cancellationToken);
                if(outcome=="NeedsAttention" && WorkflowRepeatConditionPolicy.TryRead(current,out var integrationPreset)
                    && integrationPreset is {Kind:"IntegrationResult",IntegrationNodeId: {} integrationNode})
                    await StopRepeatBackgroundWorkAsync(connection,transaction,tenantId,instanceId,
                        WorkflowAutomaticDeadlinePolicy.Body(graph,current).Append(integrationNode).Distinct().ToArray(),cancellationToken,
                        "Pending or uncertain integration result. Automatic processing stopped for internal review; no new request was sent.",actorUserId);
                if (outcome is null)
                {
                    await SetCurrentNodeAsync(
                        connection, transaction, tenantId, instanceId, current, cancellationToken);
                    return;
                }
                metadata["task.outcome"] = outcome;
            }

            if (current.NodeType == WorkflowNodeType.InsuranceClaimDecision && outcome is null)
            {
                outcome = await EvaluateInsuranceClaimDecisionAsync(connection, transaction,
                    tenantId, instanceId, current, metadata, actorUserId, cancellationToken);
                metadata["task.outcome"] = outcome;
            }

            if (current.NodeType == WorkflowNodeType.End)
            {
                var finalOutcome = await ResolveFinalOutcomeAsync(
                    connection, transaction, tenantId, instanceId, current, cancellationToken);
                WorkflowRequirementPolicy.EnsureCheckpoint(graph, current.NodeId, requirementStates, finalOutcome is "Completed" or "Approved");
                await using var complete = new NpgsqlCommand("""
                    UPDATE workflow_instances
                    SET status = 'Completed', current_node_id = @node, current_node_name = @name,
                        current_stage_key = @stage_key, current_stage_name = @name,
                        final_outcome = @outcome, completed_at = now(), updated_at = now(), row_version = row_version + 1
                    WHERE tenant_id = @tenant AND workflow_instance_id = @instance
                      AND status = 'Running'
                    """, connection, transaction);
                complete.Parameters.AddWithValue("node", current.NodeId);
                complete.Parameters.AddWithValue("name", current.Name);
                complete.Parameters.AddWithValue("stage_key", StageKey(current));
                complete.Parameters.AddWithValue("outcome", finalOutcome);
                complete.Parameters.AddWithValue("tenant", tenantId);
                complete.Parameters.AddWithValue("instance", instanceId);
                await complete.ExecuteNonQueryAsync(cancellationToken);
                await CreateWorkflowCompletedNotificationAsync(
                    connection, transaction, tenantId, instanceId, finalOutcome, cancellationToken);
                return;
            }

            var outgoing = graph.Edges.Where(edge => edge.SourceNodeId == current.NodeId).ToArray();
            if (current.NodeType == WorkflowNodeType.ParallelSplit)
            {
                await SetCurrentNodeAsync(connection, transaction, tenantId, instanceId, current, cancellationToken);
                foreach (var branch in outgoing)
                {
                    var branchStart = graph.Nodes.Single(node => node.NodeId == branch.TargetNodeId);
                    await InsertTransitionAsync(
                        connection, transaction, tenantId, instanceId, current.NodeId, current.Name,
                        branchStart, "ParallelBranch", null, null, actorUserId, cancellationToken);
                    await AdvanceAsync(
                        connection, transaction, tenantId, instanceId, graph, branchStart,
                        null, actorUserId, cancellationToken, current.NodeId);
                }
                return;
            }
            var edge = SelectEdge(current, outgoing, outcome, metadata);
            if (edge is null)
                throw new WorkflowRuntimeException(
                    "WorkflowTransitionUnavailable",
                    $"No transition is available from workflow node '{current.Name}'.");
            var next = graph.Nodes.Single(node => node.NodeId == edge.TargetNodeId);
            await CloseEscapedAutomaticDeadlineAsync(connection, transaction, tenantId, instanceId, graph, current.NodeId, next.NodeId, actorUserId, cancellationToken);
            await InsertTransitionAsync(
                connection, transaction, tenantId, instanceId, current.NodeId, current.Name,
                next, current.NodeType is WorkflowNodeType.Decision or WorkflowNodeType.InsuranceClaimDecision
                    ? "Decision" : "Transition",
                outcome, current.NodeType == WorkflowNodeType.Decision
                    ? WorkflowDecisionEvaluator.Describe(edge.Condition) : edge.Condition,
                actorUserId, cancellationToken);
            var appliedStageDefaults = await SetCurrentNodeAsync(
                connection, transaction, tenantId, instanceId, next, cancellationToken);
            if (appliedStageDefaults)
                await RefreshDecisionContextAsync(
                    connection, transaction, tenantId, instanceId, metadata, cancellationToken);
            arrivedFromNodeId = current.NodeId;
            current = next;
            outcome = null;
        }
        throw new WorkflowRuntimeException("WorkflowCycleDetected", "Workflow execution exceeded the safe automatic-transition limit.");
    }

    private static async ValueTask<string?> EvaluateRepeatUntilAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid instanceId,
        WorkflowNodeDefinition node,
        IReadOnlyDictionary<string, string?> context,
        string actorUserId,
        CancellationToken cancellationToken)
    {
        var maximum = ConfiguredInt(node, "maximumIterations", 1, 1, 20);
        if (!TryDuration(node.Configuration.GetValueOrDefault("overallDeadline"), out var deadlineDuration)
            || deadlineDuration < TimeSpan.FromMinutes(1) || deadlineDuration > TimeSpan.FromDays(365))
            throw new WorkflowRuntimeException("WorkflowRepeatDeadlineInvalid",
                $"Node '{node.Name}' requires an overall deadline between one minute and 365 days.");
        var maximumReminders = ConfiguredInt(node, "maximumReminders", 0, 0, 20);
        await using (var create = new NpgsqlCommand("""
            INSERT INTO workflow_repeat_states (
                repeat_state_id, tenant_id, workflow_instance_id, node_id, node_name,
                current_iteration, maximum_iterations, deadline_at, maximum_reminders,
                idempotency_policy, status, row_version)
            VALUES (@id, @tenant, @instance, @node, @name, 0, @maximum,
                    now() + @deadline, @maximum_reminders, @idempotency, 'Active', 1)
            ON CONFLICT (tenant_id, workflow_instance_id, node_id) DO NOTHING
            """, connection, transaction))
        {
            create.Parameters.AddWithValue("id", Guid.NewGuid());
            create.Parameters.AddWithValue("tenant", tenantId);
            create.Parameters.AddWithValue("instance", instanceId);
            create.Parameters.AddWithValue("node", node.NodeId);
            create.Parameters.AddWithValue("name", node.Name);
            create.Parameters.AddWithValue("maximum", maximum);
            create.Parameters.AddWithValue("deadline", deadlineDuration);
            create.Parameters.AddWithValue("maximum_reminders", maximumReminders);
            create.Parameters.AddWithValue("idempotency",
                node.Configuration.GetValueOrDefault("idempotencyPolicy") ?? "PerIteration");
            await create.ExecuteNonQueryAsync(cancellationToken);
        }

        Guid stateId;
        Guid documentId;
        int currentIteration;
        DateTimeOffset deadlineAt;
        string status;
        await using (var read = new NpgsqlCommand("""
            SELECT repeat.repeat_state_id, repeat.current_iteration, repeat.deadline_at,
                   repeat.status, instance.document_id
            FROM workflow_repeat_states repeat
            JOIN workflow_instances instance
              ON instance.tenant_id=repeat.tenant_id
             AND instance.workflow_instance_id=repeat.workflow_instance_id
            WHERE repeat.tenant_id=@tenant AND repeat.workflow_instance_id=@instance
              AND repeat.node_id=@node
            FOR UPDATE OF repeat
            """, connection, transaction))
        {
            read.Parameters.AddWithValue("tenant", tenantId);
            read.Parameters.AddWithValue("instance", instanceId);
            read.Parameters.AddWithValue("node", node.NodeId);
            await using var reader = await read.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
                throw new WorkflowRuntimeException("WorkflowRepeatStateUnavailable",
                    $"Node '{node.Name}' could not create its governed repeat state.");
            stateId = reader.GetGuid(0);
            currentIteration = reader.GetInt32(1);
            deadlineAt = reader.GetFieldValue<DateTimeOffset>(2);
            status = reader.GetString(3);
            documentId = reader.GetGuid(4);
        }
        if (status != "Active")
            throw new WorkflowRuntimeException("WorkflowRepeatAlreadyCompleted",
                $"Node '{node.Name}' has already left its governed repeat scope.");

        var presetContext = await ReadRepeatPresetContextAsync(connection, transaction, tenantId, instanceId, node, context, cancellationToken);
        string result;
        if (WorkflowAutomaticDeadlinePolicy.Enabled(node) && DateTimeOffset.UtcNow >= deadlineAt) result = "TimedOut";
        else if (!presetContext.Available) result = "NeedsAttention";
        else if (WorkflowDecisionEvaluator.Evaluate(
                node.Configuration.GetValueOrDefault("successCondition"), presetContext.Context))
            result = "Satisfied";
        else if (DateTimeOffset.UtcNow >= deadlineAt)
            result = "TimedOut";
        else if (currentIteration >= maximum)
            result = "LimitReached";
        else
            result = "Repeat";

        var nextIteration = result == "Repeat" ? currentIteration + 1 : currentIteration;
        await using (var update = new NpgsqlCommand("""
            UPDATE workflow_repeat_states
            SET current_iteration=@iteration,
                status=CASE WHEN @outcome='Satisfied' THEN 'Satisfied'
                            WHEN @outcome='TimedOut' THEN 'TimedOut'
                            WHEN @outcome='LimitReached' THEN 'LimitReached'
                            WHEN @outcome='NeedsAttention' THEN 'NeedsAttention'
                            ELSE status END,
                completed_at=CASE WHEN @outcome='Repeat' THEN NULL ELSE now() END,
                row_version=row_version+1, updated_at=now()
            WHERE tenant_id=@tenant AND repeat_state_id=@state AND status='Active';
            INSERT INTO workflow_repeat_iteration_history (
                repeat_iteration_id, tenant_id, repeat_state_id, workflow_instance_id,
                node_id, iteration_number, outcome, condition_description, actor_user_id)
            VALUES (@history, @tenant, @state, @instance, @node, @iteration,
                    @outcome, @condition, @actor)
            ON CONFLICT (repeat_state_id, iteration_number, outcome) DO NOTHING
            """, connection, transaction))
        {
            update.Parameters.AddWithValue("iteration", nextIteration);
            update.Parameters.AddWithValue("outcome", result);
            update.Parameters.AddWithValue("tenant", tenantId);
            update.Parameters.AddWithValue("state", stateId);
            update.Parameters.AddWithValue("history", Guid.NewGuid());
            update.Parameters.AddWithValue("instance", instanceId);
            update.Parameters.AddWithValue("node", node.NodeId);
            update.Parameters.AddWithValue("condition", WorkflowDecisionEvaluator.Describe(
                node.Configuration.GetValueOrDefault("successCondition")));
            update.Parameters.AddWithValue("actor", actorUserId);
            await update.ExecuteNonQueryAsync(cancellationToken);
        }
        if (result == "Repeat" && nextIteration > 1)
        {
            await using var advanceIteration = new NpgsqlCommand("""
                UPDATE workflow_instances SET current_iteration=current_iteration+1,
                    updated_at=now(), row_version=row_version+1
                WHERE tenant_id=@tenant AND workflow_instance_id=@instance AND status='Running'
                """, connection, transaction);
            advanceIteration.Parameters.AddWithValue("tenant", tenantId);
            advanceIteration.Parameters.AddWithValue("instance", instanceId);
            await advanceIteration.ExecuteNonQueryAsync(cancellationToken);
        }
        await InsertRuntimeAuditAsync(connection, transaction, tenantId, actorUserId,
            AuditAction.WorkflowRepeatIterationEvaluated, "WorkflowRepeatState", stateId,
            documentId, instanceId, node.NodeId,
            new Dictionary<string, string>
            {
                ["iteration"] = nextIteration.ToString(CultureInfo.InvariantCulture),
                ["maximumIterations"] = maximum.ToString(CultureInfo.InvariantCulture),
                ["outcome"] = result,
                ["deadlineAt"] = deadlineAt.ToUniversalTime().ToString("O")
            }, cancellationToken);

        // delayBetweenIterations separates completed attempts. The first attempt must
        // begin immediately; otherwise a new workflow appears stalled before anyone
        // has received work.
        if (result != "Repeat" || nextIteration <= 1
            || !TryDuration(node.Configuration.GetValueOrDefault("delayBetweenIterations"), out var delay)
            || delay <= TimeSpan.Zero) return result;
        await using var schedule = new NpgsqlCommand("""
            INSERT INTO workflow_scheduled_actions (
                scheduled_action_id, tenant_id, workflow_instance_id, node_id,
                node_name, action_type, due_at, iteration_number)
            SELECT @id, @tenant, @instance, @node, @name, 'RepeatDelay', now()+@delay,
                   current_iteration
            FROM workflow_instances
            WHERE tenant_id=@tenant AND workflow_instance_id=@instance
            ON CONFLICT (workflow_instance_id, node_id, iteration_number) DO NOTHING
            """, connection, transaction);
        schedule.Parameters.AddWithValue("id", Guid.NewGuid());
        schedule.Parameters.AddWithValue("tenant", tenantId);
        schedule.Parameters.AddWithValue("instance", instanceId);
        schedule.Parameters.AddWithValue("node", node.NodeId);
        schedule.Parameters.AddWithValue("name", node.Name);
        schedule.Parameters.AddWithValue("delay", delay);
        await schedule.ExecuteNonQueryAsync(cancellationToken);
        return null;
    }

    private static async ValueTask EnqueueParticipantCommunicationAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid instanceId,
        WorkflowNodeDefinition node,
        string actorUserId,
        CancellationToken cancellationToken)
    {
        var role = node.Configuration.GetValueOrDefault("participantRoleCode")?.Trim()
            ?? throw new WorkflowRuntimeException("WorkflowParticipantRoleMissing",
                $"Node '{node.Name}' requires a participant role.");
        var template = node.Configuration.GetValueOrDefault("messageTemplateKey")?.Trim()
            ?? throw new WorkflowRuntimeException("WorkflowCommunicationTemplateMissing",
                $"Node '{node.Name}' requires a governed message template.");
        var channel = node.NodeType == WorkflowNodeType.SendEmail ? "Email" : "Sms";
        Guid documentId;
        Guid participantId;
        await using (var target = new NpgsqlCommand("""
            SELECT instance.document_id, participant.participant_id
            FROM workflow_instances instance
            JOIN workflow_document_participants participant
              ON participant.tenant_id = instance.tenant_id
             AND participant.document_id = instance.document_id
             AND (participant.workflow_instance_id = instance.workflow_instance_id
                  OR participant.workflow_instance_id IS NULL)
            WHERE instance.tenant_id = @tenant
              AND instance.workflow_instance_id = @instance
              AND participant.is_active
              AND lower(participant.role_code) = lower(@role)
              AND participant.consent_status IN ('Granted','NotRequired')
              AND EXISTS (SELECT 1 FROM workflow_participant_contact_points contact
                  WHERE contact.tenant_id = participant.tenant_id
                    AND contact.participant_id = participant.participant_id
                    AND contact.channel = @channel AND contact.is_primary
                    AND contact.is_active AND contact.verification_status = 'Verified')
            ORDER BY CASE participant.preferred_channel WHEN @channel THEN 0 ELSE 1 END,
                     participant.updated_at DESC, participant.participant_id
            LIMIT 1 FOR SHARE OF participant
            """, connection, transaction))
        {
            target.Parameters.AddWithValue("tenant", tenantId);
            target.Parameters.AddWithValue("instance", instanceId);
            target.Parameters.AddWithValue("role", role);
            target.Parameters.AddWithValue("channel", channel);
            await using var reader = await target.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
                throw new WorkflowRuntimeException("WorkflowCommunicationTargetUnavailable",
                    $"Node '{node.Name}' could not resolve a consenting participant with a verified {channel} contact.");
            documentId = reader.GetGuid(0);
            participantId = reader.GetGuid(1);
        }
        var deliveryId = Guid.NewGuid();
        await using var insert = new NpgsqlCommand("""
            INSERT INTO workflow_communication_deliveries (
                communication_delivery_id, tenant_id, document_id,
                workflow_instance_id, external_request_id, participant_id,
                channel, provider_key, template_key, idempotency_key, state)
            VALUES (@id, @tenant, @document, @instance, NULL, @participant,
                @channel, 'participant-preference', @template, @idempotency, 'Queued')
            ON CONFLICT (tenant_id, idempotency_key) DO NOTHING
            """, connection, transaction);
        insert.Parameters.AddWithValue("id", deliveryId);
        insert.Parameters.AddWithValue("tenant", tenantId);
        insert.Parameters.AddWithValue("document", documentId);
        insert.Parameters.AddWithValue("instance", instanceId);
        insert.Parameters.AddWithValue("participant", participantId);
        insert.Parameters.AddWithValue("channel", channel);
        insert.Parameters.AddWithValue("template", template);
        insert.Parameters.AddWithValue("idempotency", $"runtime:{instanceId:N}:{node.NodeId:N}");
        if (await insert.ExecuteNonQueryAsync(cancellationToken) == 0) return;
        await QueueWorkflowProjectionEventAsync(connection, transaction, tenantId,
            documentId, "CommunicationChanged", deliveryId, 1, cancellationToken);
        await InsertRuntimeAuditAsync(connection, transaction, tenantId, actorUserId,
            AuditAction.WorkflowCommunicationQueued, "WorkflowCommunicationDelivery",
            deliveryId, documentId, instanceId, node.NodeId,
            new Dictionary<string, string>
            {
                ["channel"] = channel,
                ["participantRoleCode"] = role,
                ["templateKey"] = template
            }, cancellationToken);
    }

    private static async ValueTask QueueEvidenceAnalysisAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid instanceId,
        WorkflowNodeDefinition node,
        string actorUserId,
        CancellationToken cancellationToken)
    {
        var profile = node.Configuration.GetValueOrDefault("processingProfileKey")?.Trim()
            ?? throw new WorkflowRuntimeException("WorkflowProcessingProfileMissing",
                $"Node '{node.Name}' requires a governed processing profile.");
        Guid documentId;
        int fileCount;
        await using (var context = new NpgsqlCommand("""
            SELECT instance.document_id,
                (SELECT count(*)::integer
                 FROM workflow_evidence_files file
                 JOIN workflow_evidence_requirements requirement
                   ON requirement.tenant_id = file.tenant_id
                  AND requirement.evidence_requirement_id = file.evidence_requirement_id
                 WHERE requirement.tenant_id = instance.tenant_id
                   AND requirement.workflow_instance_id = instance.workflow_instance_id
                   AND file.review_state <> 'Superseded')
            FROM workflow_instances instance
            WHERE instance.tenant_id = @tenant
              AND instance.workflow_instance_id = @instance
            """, connection, transaction))
        {
            context.Parameters.AddWithValue("tenant", tenantId);
            context.Parameters.AddWithValue("instance", instanceId);
            await using var reader = await context.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
                throw new WorkflowRuntimeException("WorkflowInstanceUnavailable",
                    "The running Workflow instance is unavailable.");
            documentId = reader.GetGuid(0);
            fileCount = reader.GetInt32(1);
        }
        if (fileCount == 0)
            throw new WorkflowRuntimeException("WorkflowEvidenceUnavailable",
                $"Node '{node.Name}' requires at least one current evidence file.");
        await using (var requirements = new NpgsqlCommand("""
            UPDATE workflow_evidence_requirements
            SET verification_policy_json = jsonb_set(
                    COALESCE(verification_policy_json, '{}'::jsonb),
                    '{processingProfileKey}', to_jsonb(@profile::text), true),
                state = CASE WHEN state NOT IN ('Accepted','Waived','Superseded')
                    THEN 'AutomatedChecks' ELSE state END,
                updated_at = now(), row_version = row_version + 1
            WHERE tenant_id = @tenant AND workflow_instance_id = @instance
              AND EXISTS (SELECT 1 FROM workflow_evidence_files file
                  WHERE file.tenant_id = workflow_evidence_requirements.tenant_id
                    AND file.evidence_requirement_id = workflow_evidence_requirements.evidence_requirement_id
                    AND file.review_state <> 'Superseded')
            """, connection, transaction))
        {
            requirements.Parameters.AddWithValue("profile", profile);
            requirements.Parameters.AddWithValue("tenant", tenantId);
            requirements.Parameters.AddWithValue("instance", instanceId);
            await requirements.ExecuteNonQueryAsync(cancellationToken);
        }
        await using (var jobs = new NpgsqlCommand("""
            INSERT INTO workflow_evidence_processing_jobs (
                evidence_processing_job_id, tenant_id, document_id,
                evidence_requirement_id, evidence_file_id, status, available_at)
            SELECT gen_random_uuid(), file.tenant_id, file.document_id,
                file.evidence_requirement_id, file.evidence_file_id, 'Pending', now()
            FROM workflow_evidence_files file
            JOIN workflow_evidence_requirements requirement
              ON requirement.tenant_id = file.tenant_id
             AND requirement.evidence_requirement_id = file.evidence_requirement_id
            WHERE requirement.tenant_id = @tenant
              AND requirement.workflow_instance_id = @instance
              AND requirement.state NOT IN ('Accepted','Waived','Superseded')
              AND file.review_state <> 'Superseded'
            ON CONFLICT (tenant_id, evidence_file_id) DO NOTHING
            """, connection, transaction))
        {
            jobs.Parameters.AddWithValue("tenant", tenantId);
            jobs.Parameters.AddWithValue("instance", instanceId);
            await jobs.ExecuteNonQueryAsync(cancellationToken);
        }
        await using (var requeue = new NpgsqlCommand("""
            UPDATE workflow_evidence_processing_jobs job
            SET status = 'Pending', attempt_count = 0, available_at = now(),
                locked_by=NULL,locked_at=NULL,lease_expires_at=NULL,completed_at=NULL,
                last_error_code = NULL
            FROM workflow_evidence_requirements requirement
            WHERE requirement.tenant_id = job.tenant_id
              AND requirement.evidence_requirement_id = job.evidence_requirement_id
              AND requirement.tenant_id = @tenant
              AND requirement.workflow_instance_id = @instance
              AND requirement.state NOT IN ('Accepted','Waived','Superseded')
              AND job.status <> 'Processing'
            """, connection, transaction))
        {
            requeue.Parameters.AddWithValue("tenant", tenantId);
            requeue.Parameters.AddWithValue("instance", instanceId);
            await requeue.ExecuteNonQueryAsync(cancellationToken);
        }
        await InsertRuntimeAuditAsync(connection, transaction, tenantId, actorUserId,
            AuditAction.WorkflowEvidenceAnalysisQueued, "WorkflowInstance", instanceId,
            documentId, instanceId, node.NodeId,
            new Dictionary<string, string>
            {
                ["processingProfileKey"] = profile,
                ["evidenceFileCount"] = fileCount.ToString()
            }, cancellationToken);
    }

    private static async ValueTask<string> EvaluateSlaGateAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid instanceId,
        WorkflowNodeDefinition node,
        string actorUserId,
        CancellationToken cancellationToken)
    {
        Guid documentId;
        DateTimeOffset? dueAt;
        await using (var read = new NpgsqlCommand("""
            SELECT document_id, due_at FROM workflow_instances
            WHERE tenant_id = @tenant AND workflow_instance_id = @instance
            FOR UPDATE
            """, connection, transaction))
        {
            read.Parameters.AddWithValue("tenant", tenantId);
            read.Parameters.AddWithValue("instance", instanceId);
            await using var reader = await read.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
                throw new WorkflowRuntimeException("WorkflowInstanceUnavailable",
                    "The running Workflow instance is unavailable.");
            documentId = reader.GetGuid(0);
            dueAt = reader.IsDBNull(1) ? null : reader.GetFieldValue<DateTimeOffset>(1);
        }
        if (dueAt is null)
        {
            if (!TryConfiguredDuration(node.Configuration.GetValueOrDefault("dueDuration"), out var duration)
                || duration < TimeSpan.FromMinutes(1) || duration > TimeSpan.FromDays(365))
                throw new WorkflowRuntimeException("WorkflowSlaDurationInvalid",
                    $"Node '{node.Name}' requires an SLA duration between one minute and one year.");
            dueAt = DateTimeOffset.UtcNow.Add(duration);
        }
        var outcome = dueAt <= DateTimeOffset.UtcNow ? "Breached" : "WithinSla";
        await using var update = new NpgsqlCommand("""
            UPDATE workflow_instances
            SET due_at = @due, sla_state = @state,
                updated_at = now(), row_version = row_version + 1
            WHERE tenant_id = @tenant AND workflow_instance_id = @instance
            """, connection, transaction);
        update.Parameters.AddWithValue("due", dueAt.Value);
        update.Parameters.AddWithValue("state", outcome == "Breached" ? "Breached" : "OnTrack");
        update.Parameters.AddWithValue("tenant", tenantId);
        update.Parameters.AddWithValue("instance", instanceId);
        await update.ExecuteNonQueryAsync(cancellationToken);
        await InsertRuntimeAuditAsync(connection, transaction, tenantId, actorUserId,
            AuditAction.WorkflowSlaGateEvaluated, "WorkflowInstance", instanceId,
            documentId, instanceId, node.NodeId,
            new Dictionary<string, string>
            {
                ["outcome"] = outcome,
                ["dueAt"] = dueAt.Value.ToUniversalTime().ToString("O")
            }, cancellationToken);
        return outcome;
    }

    private static WorkflowEdgeDefinition? SelectEdge(
        WorkflowNodeDefinition node,
        IReadOnlyList<WorkflowEdgeDefinition> outgoing,
        string? outcome,
        IReadOnlyDictionary<string, string?> metadata)
    {
        if (outgoing.Count == 0) return null;
        if (node.NodeType == WorkflowNodeType.Decision)
            return WorkflowDecisionEvaluator.Select(outgoing, metadata);
        if (outcome is not null)
        {
            var exact = outgoing.FirstOrDefault(edge =>
                       string.Equals(edge.Label, outcome, StringComparison.OrdinalIgnoreCase)
                       || string.Equals(edge.Condition, outcome, StringComparison.OrdinalIgnoreCase));
            if (exact is not null) return exact;
            var fallback = outgoing.FirstOrDefault(edge =>
                WorkflowDecisionEvaluator.IsDefault(edge.Condition));
            if (node.NodeType is WorkflowNodeType.ExternalRequest or WorkflowNodeType.RequestCorrection
                or WorkflowNodeType.RequestSignature
                or WorkflowNodeType.IntegrationAction or WorkflowNodeType.WebhookApiCall
                or WorkflowNodeType.GenerateDocument
                or WorkflowNodeType.ValidateEvidence
                or WorkflowNodeType.InsuranceClaimDecision
                && !string.Equals(outcome, "Completed", StringComparison.OrdinalIgnoreCase))
                return fallback;
            // Activated legacy definitions may have one implicit approval path. Never allow
            // a rejection to fall through that path, because that can create an approved result.
            if (node.NodeType == WorkflowNodeType.Approval
                && string.Equals(outcome, "Rejected", StringComparison.OrdinalIgnoreCase)) return null;
            return fallback ?? (outgoing.Count == 1 ? outgoing[0] : null);
        }
        return outgoing[0];
    }

    private static async ValueTask<string> EvaluateInsuranceClaimDecisionAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid instanceId,
        WorkflowNodeDefinition node,
        IReadOnlyDictionary<string, string?> metadata,
        string actorUserId,
        CancellationToken cancellationToken)
    {
        var policyCode = node.Configuration.GetValueOrDefault("policyCode")?.Trim();
        if (string.IsNullOrWhiteSpace(policyCode))
            throw new WorkflowRuntimeException("WorkflowInsuranceDecisionPolicyMissing",
                $"Node '{node.Name}' requires an insurance decision policy.");

        Guid policyId;
        int policyVersion;
        InsuranceClaimDecisionPolicyDefinition definition;
        await using (var policy = new NpgsqlCommand("""
            SELECT policy_id, version_number, definition_json::text
            FROM insurance_claim_decision_policies
            WHERE tenant_id=@tenant AND lower(policy_code)=lower(@code) AND status='Active'
            FOR SHARE
            """, connection, transaction))
        {
            policy.Parameters.AddWithValue("tenant", tenantId);
            policy.Parameters.AddWithValue("code", policyCode);
            await using var reader = await policy.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
                throw new WorkflowRuntimeException("WorkflowInsuranceDecisionPolicyInactive",
                    $"Insurance decision policy '{policyCode}' is not active.");
            policyId = reader.GetGuid(0);
            policyVersion = reader.GetInt32(1);
            definition = JsonSerializer.Deserialize<InsuranceClaimDecisionPolicyDefinition>(
                reader.GetString(2), JsonOptions)
                ?? throw new WorkflowRuntimeException("WorkflowInsuranceDecisionPolicyInvalid",
                    $"Insurance decision policy '{policyCode}' is invalid.");
        }

        string? Value(string configurationKey, string defaultFieldKey)
        {
            var fieldKey = node.Configuration.GetValueOrDefault(configurationKey)?.Trim();
            return metadata.GetValueOrDefault(string.IsNullOrWhiteSpace(fieldKey)
                ? defaultFieldKey : fieldKey);
        }
        static bool? Boolean(string? value) => bool.TryParse(value, out var parsed) ? parsed : null;
        static decimal? Decimal(string? value) => decimal.TryParse(value,
            NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;
        static InsuranceMoney? Money(decimal? amount, string? currency) => amount is null
            ? null : new InsuranceMoney(amount.Value, currency?.Trim().ToUpperInvariant() ?? string.Empty);

        var currency = Value("currencyFieldKey", "insurance.currency");
        var context = new InsuranceClaimDecisionContext(
            Value("claimIdFieldKey", "insurance.claimId"),
            Guid.TryParse(metadata.GetValueOrDefault("document.id"), out var documentId)
                ? documentId : null,
            instanceId,
            Boolean(Value("policyInForceFieldKey", "insurance.policyInForce")),
            Boolean(Value("coverageConfirmedFieldKey", "insurance.coverageConfirmed")),
            Decimal(Value("duplicateScoreFieldKey", "insurance.duplicateScore")),
            Decimal(Value("fraudScoreFieldKey", "insurance.fraudRiskScore")),
            Money(Decimal(Value("requestedReserveAmountFieldKey", "insurance.requestedReserve")), currency),
            Money(Decimal(Value("reserveAuthorityAmountFieldKey", "insurance.reserveAuthority")), currency),
            Money(Decimal(Value("requestedPaymentAmountFieldKey", "insurance.requestedPayment")), currency),
            Money(Decimal(Value("paymentAuthorityAmountFieldKey", "insurance.paymentAuthority")), currency),
            Value("claimStatusFieldKey", "insurance.claimStatus"),
            Value("businessApprovalReferenceFieldKey", "insurance.businessApprovalReference"));
        var evaluated = InsuranceClaimDecisionEngine.Evaluate(definition, context);
        var decisionId = Guid.NewGuid();

        await using var insert = new NpgsqlCommand("""
            INSERT INTO insurance_claim_decisions (
                decision_id, tenant_id, policy_id, policy_code, policy_version_number,
                context_sha256, outcome, dimensions_json, claim_id, document_id,
                workflow_instance_id, workflow_node_id, workflow_iteration_number, evaluated_by)
            SELECT @decision, @tenant, @policy, @code, @version, @hash, @outcome,
                @dimensions, @claim, i.document_id, i.workflow_instance_id, @node,
                i.current_iteration, @actor
            FROM workflow_instances i
            WHERE i.tenant_id=@tenant AND i.workflow_instance_id=@instance
            ON CONFLICT (tenant_id, workflow_instance_id, workflow_node_id, workflow_iteration_number)
                WHERE workflow_instance_id IS NOT NULL AND workflow_node_id IS NOT NULL
                  AND workflow_iteration_number IS NOT NULL
            DO NOTHING
            RETURNING decision_id
            """, connection, transaction);
        insert.Parameters.AddWithValue("decision", decisionId);
        insert.Parameters.AddWithValue("tenant", tenantId);
        insert.Parameters.AddWithValue("policy", policyId);
        insert.Parameters.AddWithValue("code", policyCode);
        insert.Parameters.AddWithValue("version", policyVersion);
        insert.Parameters.AddWithValue("hash", InsuranceClaimDecisionEngine.ContextSha256(context));
        insert.Parameters.AddWithValue("outcome", evaluated.Outcome.ToString());
        insert.Parameters.AddWithValue("dimensions", NpgsqlDbType.Jsonb,
            JsonSerializer.Serialize(evaluated.Dimensions, JsonOptions));
        insert.Parameters.AddWithValue("claim", NpgsqlDbType.Text,
            (object?)context.ClaimId?.Trim()[..Math.Min(context.ClaimId.Trim().Length, 200)] ?? DBNull.Value);
        insert.Parameters.AddWithValue("node", node.NodeId);
        insert.Parameters.AddWithValue("actor", actorUserId);
        insert.Parameters.AddWithValue("instance", instanceId);
        var inserted = await insert.ExecuteScalarAsync(cancellationToken) is Guid;
        if (inserted)
            await InsertRuntimeAuditAsync(connection, transaction, tenantId, actorUserId,
                "InsuranceClaimDecisionEvaluated", "InsuranceClaimDecision", decisionId,
                context.DocumentId ?? Guid.Empty, instanceId, node.NodeId,
                new Dictionary<string, string>
                {
                    ["policyCode"] = policyCode,
                    ["policyVersion"] = policyVersion.ToString(CultureInfo.InvariantCulture),
                    ["outcome"] = evaluated.Outcome.ToString()
                }, cancellationToken);
        else
        {
            await using var existing = new NpgsqlCommand("""
                SELECT outcome FROM insurance_claim_decisions d
                JOIN workflow_instances i ON i.tenant_id=d.tenant_id
                    AND i.workflow_instance_id=d.workflow_instance_id
                WHERE d.tenant_id=@tenant AND d.workflow_instance_id=@instance
                  AND d.workflow_node_id=@node AND d.workflow_iteration_number=i.current_iteration
                """, connection, transaction);
            existing.Parameters.AddWithValue("tenant", tenantId);
            existing.Parameters.AddWithValue("instance", instanceId);
            existing.Parameters.AddWithValue("node", node.NodeId);
            return (string?)await existing.ExecuteScalarAsync(cancellationToken)
                ?? throw new WorkflowRuntimeException("WorkflowInsuranceDecisionUnavailable",
                    "The idempotent insurance decision could not be read.");
        }
        return evaluated.Outcome.ToString();
    }

    private static async ValueTask<string> ResolveFinalOutcomeAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid instanceId,
        WorkflowNodeDefinition endNode,
        CancellationToken cancellationToken)
    {
        var configured = NormalizeFinalOutcome(endNode.Configuration.GetValueOrDefault("finalOutcome"));
        if (configured is not null) return configured;
        await using var command = new NpgsqlCommand("""
            SELECT outcome
            FROM workflow_transition_history
            WHERE tenant_id = @tenant AND workflow_instance_id = @instance
              AND lower(outcome) IN ('approved', 'rejected', 'changesrequested')
            ORDER BY sequence_number DESC
            LIMIT 1
            """, connection, transaction);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("instance", instanceId);
        return NormalizeFinalOutcome((string?)await command.ExecuteScalarAsync(cancellationToken)) ?? "Completed";
    }

    private static string? NormalizeFinalOutcome(string? value)
        => value?.Trim().ToLowerInvariant() switch
        {
            "completed" => "Completed",
            "approved" => "Approved",
            "rejected" => "Rejected",
            "changesrequested" or "changes requested" => "ChangesRequested",
            _ => null
        };

    private async ValueTask ExecuteDocumentActionAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid instanceId,
        WorkflowNodeDefinition node,
        string actorUserId,
        CancellationToken cancellationToken)
    {
        await using (var applied = new NpgsqlCommand("""
            SELECT EXISTS (
                SELECT 1 FROM workflow_document_action_history
                WHERE tenant_id = @tenant AND workflow_instance_id = @instance AND node_id = @node
                  AND iteration_number = (SELECT current_iteration FROM workflow_instances WHERE tenant_id = @tenant AND workflow_instance_id = @instance))
            """, connection, transaction))
        {
            applied.Parameters.AddWithValue("tenant", tenantId);
            applied.Parameters.AddWithValue("instance", instanceId);
            applied.Parameters.AddWithValue("node", node.NodeId);
            if ((bool)(await applied.ExecuteScalarAsync(cancellationToken) ?? false)) return;
        }

        object previous;
        object next;
        switch (node.NodeType)
        {
            case WorkflowNodeType.ResolveParticipant:
            case WorkflowNodeType.UpdateParticipant:
            {
                var role = node.Configuration.GetValueOrDefault("participantRoleCode")?.Trim()
                    ?? throw new WorkflowRuntimeException("WorkflowParticipantRoleMissing",
                        $"Node '{node.Name}' requires a participant role.");
                var source = node.NodeType == WorkflowNodeType.ResolveParticipant
                    ? node.Configuration.GetValueOrDefault("resolutionSource")?.Trim()
                    : null;
                Guid participantId;
                Guid documentId;
                long participantVersion;
                string displayName;
                string? organizationName;
                string preferredChannel;
                string? languageCode;
                string? timeZoneId;
                string verificationStatus;
                string consentStatus;
                Guid? attachedInstanceId;
                await using (var participant = new NpgsqlCommand("""
                    SELECT p.participant_id, p.document_id, p.row_version, p.display_name,
                           p.organization_name, p.preferred_channel, p.language_code,
                           p.time_zone_id, p.verification_status, p.consent_status,
                           p.workflow_instance_id
                    FROM workflow_document_participants p
                    JOIN workflow_instances i
                      ON i.tenant_id = p.tenant_id AND i.document_id = p.document_id
                    WHERE p.tenant_id = @tenant AND i.workflow_instance_id = @instance
                      AND (p.workflow_instance_id = @instance OR p.workflow_instance_id IS NULL)
                      AND p.is_active AND lower(p.role_code) = lower(@role)
                      AND (@source IS NULL OR lower(p.source_type) = lower(@source))
                    ORDER BY CASE p.verification_status WHEN 'Verified' THEN 0 ELSE 1 END,
                             p.updated_at DESC, p.participant_id
                    LIMIT 1
                    FOR UPDATE
                    """, connection, transaction))
                {
                    participant.Parameters.AddWithValue("tenant", tenantId);
                    participant.Parameters.AddWithValue("instance", instanceId);
                    participant.Parameters.AddWithValue("role", role);
                    participant.Parameters.Add("source", NpgsqlDbType.Text).Value =
                        (object?)source ?? DBNull.Value;
                    await using var reader = await participant.ExecuteReaderAsync(cancellationToken);
                    if (!await reader.ReadAsync(cancellationToken))
                        throw new WorkflowRuntimeException("WorkflowParticipantUnavailable",
                            $"No active {source ?? "governed"} participant is resolved for role '{role}'.");
                    participantId = reader.GetGuid(0);
                    documentId = reader.GetGuid(1);
                    participantVersion = reader.GetInt64(2);
                    displayName = reader.GetString(3);
                    organizationName = reader.IsDBNull(4) ? null : reader.GetString(4);
                    preferredChannel = reader.GetString(5);
                    languageCode = reader.IsDBNull(6) ? null : reader.GetString(6);
                    timeZoneId = reader.IsDBNull(7) ? null : reader.GetString(7);
                    verificationStatus = reader.GetString(8);
                    consentStatus = reader.GetString(9);
                    attachedInstanceId = reader.IsDBNull(10) ? null : reader.GetGuid(10);
                }
                if (attachedInstanceId is null)
                {
                    await using var attach = new NpgsqlCommand("""
                        UPDATE workflow_document_participants
                        SET workflow_instance_id = @instance, updated_by = @actor,
                            updated_at = now(), row_version = row_version + 1
                        WHERE tenant_id = @tenant AND participant_id = @participant
                          AND workflow_instance_id IS NULL AND row_version = @version
                        """, connection, transaction);
                    attach.Parameters.AddWithValue("instance", instanceId);
                    attach.Parameters.AddWithValue("actor", actorUserId);
                    attach.Parameters.AddWithValue("tenant", tenantId);
                    attach.Parameters.AddWithValue("participant", participantId);
                    attach.Parameters.AddWithValue("version", participantVersion);
                    if (await attach.ExecuteNonQueryAsync(cancellationToken) != 1)
                        throw new WorkflowConcurrencyException(
                            "The participant changed while the workflow was resolving it.");
                    participantVersion++;
                }
                previous = new
                {
                    participantId, role, displayName, organizationName, preferredChannel,
                    languageCode, timeZoneId, verificationStatus, consentStatus,
                    rowVersion = participantVersion
                };
                if (node.NodeType == WorkflowNodeType.UpdateParticipant)
                {
                    var mappings = ParseParticipantMappings(
                        node.Configuration.GetValueOrDefault("mappingJson"), node.Name);
                    if (mappings.Keys.Any(key => key.Equals("verificationStatus", StringComparison.OrdinalIgnoreCase)
                            || key.Equals("consentStatus", StringComparison.OrdinalIgnoreCase))
                        && !string.Equals(node.Configuration.GetValueOrDefault("allowTrustStateMappings"),
                            "true", StringComparison.OrdinalIgnoreCase))
                        throw new WorkflowRuntimeException("WorkflowParticipantTrustMappingNotAuthorized",
                            $"Node '{node.Name}' must explicitly authorize automatic consent or verification-state mapping.");
                    var context = await ReadDecisionContextAsync(
                        connection, transaction, tenantId, instanceId, cancellationToken);
                    string? Mapped(string key, string? fallback)
                    {
                        if (!mappings.TryGetValue(key, out var expression)) return fallback;
                        return ResolveParticipantMappingValue(expression, context);
                    }
                    displayName = Mapped("displayName", displayName)?.Trim() ?? displayName;
                    organizationName = NullIfBlank(Mapped("organizationName", organizationName));
                    preferredChannel = Mapped("preferredChannel", preferredChannel)?.Trim() ?? preferredChannel;
                    languageCode = NullIfBlank(Mapped("languageCode", languageCode));
                    timeZoneId = NullIfBlank(Mapped("timeZoneId", timeZoneId));
                    verificationStatus = Mapped("verificationStatus", verificationStatus)?.Trim()
                        ?? verificationStatus;
                    consentStatus = Mapped("consentStatus", consentStatus)?.Trim() ?? consentStatus;
                    if (displayName.Length is < 1 or > 240
                        || preferredChannel is not ("Email" or "Sms" or "None")
                        || verificationStatus is not ("Unverified" or "Pending" or "Verified" or "Failed" or "Expired")
                        || consentStatus is not ("Unknown" or "Granted" or "Denied" or "Withdrawn" or "NotRequired"))
                        throw new WorkflowRuntimeException("WorkflowParticipantMappingInvalid",
                            $"Node '{node.Name}' produced an invalid governed participant value.");
                    await using var update = new NpgsqlCommand("""
                        UPDATE workflow_document_participants
                        SET display_name = @display_name, organization_name = @organization_name,
                            preferred_channel = @preferred_channel, language_code = @language_code,
                            time_zone_id = @time_zone_id, verification_status = @verification_status,
                            consent_status = @consent_status, updated_by = @actor,
                            updated_at = now(), row_version = row_version + 1
                        WHERE tenant_id = @tenant AND participant_id = @participant
                          AND row_version = @version
                        """, connection, transaction);
                    update.Parameters.AddWithValue("display_name", displayName);
                    update.Parameters.Add("organization_name", NpgsqlDbType.Text).Value =
                        (object?)organizationName ?? DBNull.Value;
                    update.Parameters.AddWithValue("preferred_channel", preferredChannel);
                    update.Parameters.Add("language_code", NpgsqlDbType.Text).Value =
                        (object?)languageCode ?? DBNull.Value;
                    update.Parameters.Add("time_zone_id", NpgsqlDbType.Text).Value =
                        (object?)timeZoneId ?? DBNull.Value;
                    update.Parameters.AddWithValue("verification_status", verificationStatus);
                    update.Parameters.AddWithValue("consent_status", consentStatus);
                    update.Parameters.AddWithValue("actor", actorUserId);
                    update.Parameters.AddWithValue("tenant", tenantId);
                    update.Parameters.AddWithValue("participant", participantId);
                    update.Parameters.AddWithValue("version", participantVersion);
                    if (await update.ExecuteNonQueryAsync(cancellationToken) != 1)
                        throw new WorkflowConcurrencyException(
                            "The participant changed while the workflow was updating it.");
                    participantVersion++;
                    await using var participantHistory = new NpgsqlCommand("""
                        INSERT INTO workflow_participant_history (
                            participant_history_id, tenant_id, participant_id,
                            workflow_instance_id, node_id, actor_id, before_json, after_json)
                        VALUES (@id, @tenant, @participant, @instance, @node, @actor,
                            @before, @after)
                        """, connection, transaction);
                    participantHistory.Parameters.AddWithValue("id", Guid.NewGuid());
                    participantHistory.Parameters.AddWithValue("tenant", tenantId);
                    participantHistory.Parameters.AddWithValue("participant", participantId);
                    participantHistory.Parameters.AddWithValue("instance", instanceId);
                    participantHistory.Parameters.AddWithValue("node", node.NodeId);
                    participantHistory.Parameters.AddWithValue("actor", actorUserId);
                    participantHistory.Parameters.AddWithValue("before", NpgsqlDbType.Jsonb,
                        JsonSerializer.Serialize(previous, JsonOptions));
                    participantHistory.Parameters.AddWithValue("after", NpgsqlDbType.Jsonb,
                        JsonSerializer.Serialize(new
                        {
                            displayName, organizationName, preferredChannel, languageCode,
                            timeZoneId, verificationStatus, consentStatus,
                            rowVersion = participantVersion
                        }, JsonOptions));
                    await participantHistory.ExecuteNonQueryAsync(cancellationToken);
                    await QueueWorkflowProjectionEventAsync(connection, transaction, tenantId,
                        documentId, "ParticipantChanged", participantId, participantVersion,
                        cancellationToken);
                    await InsertRuntimeAuditAsync(connection, transaction, tenantId, actorUserId,
                        AuditAction.WorkflowParticipantSaved, "WorkflowParticipant", participantId,
                        documentId, instanceId, node.NodeId,
                        new Dictionary<string, string> { ["roleCode"] = role }, cancellationToken);
                }
                next = new
                {
                    participantId, role, displayName, organizationName, preferredChannel,
                    languageCode, timeZoneId, verificationStatus, consentStatus,
                    rowVersion = participantVersion
                };
                break;
            }
            case WorkflowNodeType.SetMetadata:
            {
                var fieldKey = node.Configuration.GetValueOrDefault("fieldKey")?.Trim()
                    ?? throw new WorkflowRuntimeException("WorkflowMetadataFieldMissing", $"Node '{node.Name}' requires a metadata field key.");
                var expression = node.Configuration.GetValueOrDefault("fieldExpressionJson")?.Trim();
                string fieldValue;
                if (!string.IsNullOrWhiteSpace(expression))
                {
                    var context = await ReadDecisionContextAsync(
                        connection, transaction, tenantId, instanceId, cancellationToken);
                    try { fieldValue = WorkflowMetadataExpression.Evaluate(expression, context); }
                    catch (WorkflowMetadataExpressionException exception)
                    {
                        throw new WorkflowRuntimeException("WorkflowMetadataExpressionFailed",
                            $"Node '{node.Name}' could not calculate its governed metadata value: {exception.Message}");
                    }
                }
                else fieldValue = node.Configuration.GetValueOrDefault("fieldValue") ?? string.Empty;
                var mutation = await ApplyMetadataValuesAsync(connection, transaction, tenantId,
                    instanceId, new Dictionary<string, string> { [fieldKey] = fieldValue }, cancellationToken);
                previous = new { fieldKey, value = mutation.Before.GetValueOrDefault(fieldKey) };
                next = new { fieldKey, value = mutation.After.GetValueOrDefault(fieldKey) };
                await InsertRuntimeAuditAsync(connection, transaction, tenantId, actorUserId,
                    AuditAction.DocumentMetadataChanged, "Document", mutation.DocumentId,
                    mutation.DocumentId, instanceId, node.NodeId, new Dictionary<string, string>
                    {
                        ["fieldKeys"] = fieldKey,
                        ["fieldCount"] = "1",
                        ["valueSource"] = string.IsNullOrWhiteSpace(expression) ? "Literal" : "Expression"
                    }, cancellationToken);
                break;
            }
            case WorkflowNodeType.ChangeDocumentStatus:
            {
                var status = node.Configuration.GetValueOrDefault("documentStatus")?.Trim();
                if (status is not ("Active" or "Archived" or "Quarantined"))
                    throw new WorkflowRuntimeException("WorkflowDocumentStatusInvalid", $"Node '{node.Name}' has an unsupported document status.");
                var oldStatus = await UpdateDocumentScalarAsync(connection, transaction, tenantId, instanceId,
                    "status", status, cancellationToken);
                previous = new { status = oldStatus };
                next = new { status };
                break;
            }
            case WorkflowNodeType.MoveDocument:
            {
                Guid? folderId = Guid.TryParse(node.Configuration.GetValueOrDefault("folderId"), out var parsedFolder) ? parsedFolder : null;
                if (folderId is not null)
                {
                    await using var folder = new NpgsqlCommand("""
                        SELECT EXISTS (
                            SELECT 1 FROM workflow_instances i
                            JOIN repository_folders f ON f.tenant_id = i.tenant_id AND f.room_id = i.room_id
                            WHERE i.tenant_id = @tenant AND i.workflow_instance_id = @instance
                              AND f.folder_id = @folder AND f.status = 'Active')
                        """, connection, transaction);
                    folder.Parameters.AddWithValue("tenant", tenantId);
                    folder.Parameters.AddWithValue("instance", instanceId);
                    folder.Parameters.AddWithValue("folder", folderId.Value);
                    if (!(bool)(await folder.ExecuteScalarAsync(cancellationToken) ?? false))
                        throw new WorkflowRuntimeException("WorkflowFolderUnavailable", "The configured destination folder is not active in the document room.");
                }
                var oldFolder = await UpdateDocumentScalarAsync(connection, transaction, tenantId, instanceId,
                    "folder_id", folderId, cancellationToken);
                previous = new { folderId = oldFolder };
                next = new { folderId };
                break;
            }
            case WorkflowNodeType.AssignOwner:
            {
                var source = node.Configuration.GetValueOrDefault("ownerSource") ?? "Initiator";
                string owner;
                if (source == "Initiator")
                {
                    await using var initiator = new NpgsqlCommand("SELECT started_by FROM workflow_instances WHERE tenant_id = @tenant AND workflow_instance_id = @instance", connection, transaction);
                    initiator.Parameters.AddWithValue("tenant", tenantId);
                    initiator.Parameters.AddWithValue("instance", instanceId);
                    owner = (string)(await initiator.ExecuteScalarAsync(cancellationToken)
                        ?? throw new WorkflowRuntimeException("WorkflowInitiatorUnavailable", "The workflow initiator could not be resolved."));
                }
                else
                {
                    owner = node.Configuration.GetValueOrDefault("ownerUserId")?.Trim()
                        ?? throw new WorkflowRuntimeException("WorkflowOwnerUnavailable", "The configured document owner is missing.");
                    await using var user = new NpgsqlCommand("SELECT EXISTS (SELECT 1 FROM users WHERE tenant_id = @tenant AND user_id::text = @owner AND is_active)", connection, transaction);
                    user.Parameters.AddWithValue("tenant", tenantId);
                    user.Parameters.AddWithValue("owner", owner);
                    if (!(bool)(await user.ExecuteScalarAsync(cancellationToken) ?? false))
                        throw new WorkflowRuntimeException("WorkflowOwnerUnavailable", "The configured document owner is no longer active.");
                }
                var oldOwner = await UpdateDocumentScalarAsync(connection, transaction, tenantId, instanceId,
                    "owner_user_id", owner, cancellationToken);
                previous = new { ownerUserId = oldOwner };
                next = new { ownerUserId = owner };
                break;
            }
            case WorkflowNodeType.EvidenceRequirement:
            {
                var code = node.Configuration.GetValueOrDefault("requirementCode")?.Trim()
                    ?? throw new WorkflowRuntimeException("WorkflowEvidenceRequirementCodeMissing",
                        $"Node '{node.Name}' requires an evidence requirement code.");
                var label = node.Configuration.GetValueOrDefault("requirementLabel")?.Trim()
                    ?? throw new WorkflowRuntimeException("WorkflowEvidenceRequirementLabelMissing",
                        $"Node '{node.Name}' requires an evidence requirement label.");
                var minimum = int.TryParse(node.Configuration.GetValueOrDefault("minimumFileCount"), out var parsedMinimum)
                    ? parsedMinimum : 1;
                var maximum = int.TryParse(node.Configuration.GetValueOrDefault("maximumFileCount"), out var parsedMaximum)
                    ? parsedMaximum : Math.Max(1, minimum);
                var mediaTypes = (node.Configuration.GetValueOrDefault("acceptedMediaTypes") ?? string.Empty)
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Distinct(StringComparer.OrdinalIgnoreCase).Take(50).ToArray();
                long? maximumFileSizeBytes = long.TryParse(
                    node.Configuration.GetValueOrDefault("maximumFileSizeBytes"), out var parsedMaximumBytes)
                    ? parsedMaximumBytes : null;
                if (maximumFileSizeBytes is < 1 or > 104_857_600)
                    throw new WorkflowRuntimeException("WorkflowEvidenceFileSizeInvalid",
                        $"Node '{node.Name}' maximum file size must be between 1 byte and 100 MB.");
                DateTimeOffset? dueAt = null;
                if (!string.IsNullOrWhiteSpace(node.Configuration.GetValueOrDefault("dueDuration")))
                {
                    if (!TryConfiguredDuration(node.Configuration.GetValueOrDefault("dueDuration"), out var dueDuration)
                        || dueDuration < TimeSpan.FromMinutes(1) || dueDuration > TimeSpan.FromDays(90))
                        throw new WorkflowRuntimeException("WorkflowEvidenceDueDurationInvalid",
                            $"Node '{node.Name}' due duration must be between one minute and ninety days.");
                    dueAt = DateTimeOffset.UtcNow.Add(dueDuration);
                }
                var requirementRule = node.Configuration.GetValueOrDefault("requirementRuleJson")?.Trim();
                var requirementState = "Required";
                if (!string.IsNullOrWhiteSpace(requirementRule))
                {
                    if (!WorkflowDecisionEvaluator.IsValidStructuredCondition(requirementRule))
                        throw new WorkflowRuntimeException("WorkflowEvidenceRequirementRuleInvalid",
                            $"Node '{node.Name}' has an invalid evidence requirement condition.");
                    var conditionContext = await ReadDecisionContextAsync(
                        connection, transaction, tenantId, instanceId, cancellationToken);
                    requirementState = WorkflowDecisionEvaluator.Evaluate(requirementRule, conditionContext)
                        ? "Required" : "NotRequired";
                }
                var requirementId = Guid.NewGuid();
                await using (var insert = new NpgsqlCommand("""
                    INSERT INTO workflow_evidence_requirements (
                        evidence_requirement_id, tenant_id, document_id, workflow_instance_id,
                        definition_node_id, requirement_code, label, responsible_role_code,
                        requirement_rule_json, minimum_file_count, maximum_file_count,
                        accepted_media_types_json, maximum_file_size_bytes,
                        destination_json, verification_policy_json,
                        reminder_policy_json, correction_policy_json, state, due_at)
                    SELECT @id, i.tenant_id, i.document_id, i.workflow_instance_id, @node,
                        @code, @label, @role, @requirement_rule, @minimum, @maximum, @media_types, @maximum_bytes,
                        @destination, @verification, @reminder, @correction, @state, @due
                    FROM workflow_instances i
                    WHERE i.tenant_id = @tenant AND i.workflow_instance_id = @instance
                    ON CONFLICT (workflow_instance_id, requirement_code) DO NOTHING
                    """, connection, transaction))
                {
                    insert.Parameters.AddWithValue("id", requirementId);
                    insert.Parameters.AddWithValue("tenant", tenantId);
                    insert.Parameters.AddWithValue("instance", instanceId);
                    insert.Parameters.AddWithValue("node", node.NodeId);
                    insert.Parameters.AddWithValue("code", code);
                    insert.Parameters.AddWithValue("label", label);
                    insert.Parameters.Add("role", NpgsqlDbType.Text).Value =
                        (object?)node.Configuration.GetValueOrDefault("participantRoleCode") ?? DBNull.Value;
                    insert.Parameters.AddWithValue("requirement_rule", NpgsqlDbType.Jsonb,
                        string.IsNullOrWhiteSpace(requirementRule) ? "{}" : requirementRule);
                    insert.Parameters.AddWithValue("minimum", minimum);
                    insert.Parameters.AddWithValue("maximum", maximum);
                    insert.Parameters.AddWithValue("media_types", NpgsqlDbType.Jsonb,
                        JsonSerializer.Serialize(mediaTypes));
                    insert.Parameters.Add("maximum_bytes", NpgsqlDbType.Bigint).Value =
                        (object?)maximumFileSizeBytes ?? DBNull.Value;
                    insert.Parameters.AddWithValue("destination", NpgsqlDbType.Jsonb,
                        JsonObjectOrEmpty(node.Configuration.GetValueOrDefault("destinationJson")));
                    insert.Parameters.AddWithValue("verification", NpgsqlDbType.Jsonb,
                        JsonObjectOrEmpty(node.Configuration.GetValueOrDefault("verificationPolicyJson")));
                    insert.Parameters.AddWithValue("reminder", NpgsqlDbType.Jsonb,
                        JsonObjectOrEmpty(node.Configuration.GetValueOrDefault("reminderPolicyJson")));
                    insert.Parameters.AddWithValue("correction", NpgsqlDbType.Jsonb,
                        JsonObjectOrEmpty(node.Configuration.GetValueOrDefault("correctionPolicyJson")));
                    insert.Parameters.AddWithValue("state", requirementState);
                    insert.Parameters.Add("due", NpgsqlDbType.TimestampTz).Value = (object?)dueAt ?? DBNull.Value;
                    await insert.ExecuteNonQueryAsync(cancellationToken);
                }
                await using (var find = new NpgsqlCommand("""
                    SELECT evidence_requirement_id, document_id, row_version
                    FROM workflow_evidence_requirements
                    WHERE tenant_id = @tenant AND workflow_instance_id = @instance
                      AND requirement_code = @code
                    """, connection, transaction))
                {
                    find.Parameters.AddWithValue("tenant", tenantId);
                    find.Parameters.AddWithValue("instance", instanceId);
                    find.Parameters.AddWithValue("code", code);
                    await using var reader = await find.ExecuteReaderAsync(cancellationToken);
                    if (!await reader.ReadAsync(cancellationToken))
                        throw new WorkflowRuntimeException("WorkflowEvidenceRequirementUnavailable",
                            $"Node '{node.Name}' could not materialize its evidence requirement.");
                    requirementId = reader.GetGuid(0);
                    var documentId = reader.GetGuid(1);
                    var version = reader.GetInt64(2);
                    await reader.DisposeAsync();
                    await QueueUnifiedProjectionEventAsync(connection, transaction, tenantId, documentId,
                        requirementId, version, cancellationToken);
                }
                previous = new { exists = false };
                next = new
                {
                    evidenceRequirementId = requirementId,
                    requirementCode = code,
                    label,
                    minimum,
                    maximum,
                    acceptedMediaTypes = mediaTypes,
                    maximumFileSizeBytes,
                    requirementState,
                    dueAt
                };
                break;
            }
            case WorkflowNodeType.AddSupportingFile:
            {
                var source = node.Configuration.GetValueOrDefault("source")?.Trim()
                    ?? throw new WorkflowRuntimeException("WorkflowSupportingFileSourceMissing",
                        $"Node '{node.Name}' requires a governed source.");
                var destination = node.Configuration.GetValueOrDefault("destination")?.Trim()
                    ?? throw new WorkflowRuntimeException("WorkflowSupportingFileDestinationMissing",
                        $"Node '{node.Name}' requires a content destination.");
                if (destination.Length > 120)
                    throw new WorkflowRuntimeException("WorkflowSupportingFileDestinationInvalid",
                        "Supporting-file destination cannot exceed 120 characters.");
                Guid documentId;
                Guid contentItemId;
                Guid itemVersionId;
                var sql = source switch
                {
                    "GeneratedDocument" => """
                        SELECT job.document_id, job.generated_content_item_id,
                               job.generated_item_version_id
                        FROM workflow_generation_jobs job
                        JOIN document_content_item_versions version
                          ON version.tenant_id = job.tenant_id
                         AND version.document_id = job.document_id
                         AND version.content_item_id = job.generated_content_item_id
                         AND version.item_version_id = job.generated_item_version_id
                        WHERE job.tenant_id = @tenant
                          AND job.workflow_instance_id = @instance
                          AND job.status = 'Succeeded'
                          AND job.generated_content_item_id IS NOT NULL
                          AND job.generated_item_version_id IS NOT NULL
                        ORDER BY job.completed_at DESC, job.created_at DESC LIMIT 1
                        """,
                    "Evidence" => """
                        SELECT file.document_id, file.content_item_id, file.item_version_id
                        FROM workflow_evidence_files file
                        JOIN workflow_evidence_requirements requirement
                          ON requirement.tenant_id = file.tenant_id
                         AND requirement.evidence_requirement_id = file.evidence_requirement_id
                        WHERE requirement.tenant_id = @tenant
                          AND requirement.workflow_instance_id = @instance
                          AND file.review_state <> 'Superseded'
                        ORDER BY file.created_at DESC, file.evidence_file_id DESC LIMIT 1
                        """,
                    "ExistingContent" => """
                        SELECT instance.document_id, item.content_item_id,
                               item.current_item_version_id
                        FROM workflow_instances instance
                        JOIN document_content_items item
                          ON item.tenant_id = instance.tenant_id
                         AND item.document_id = instance.document_id
                        WHERE instance.tenant_id = @tenant
                          AND instance.workflow_instance_id = @instance
                          AND item.ordinal = @ordinal AND item.status = 'Active'
                          AND item.current_item_version_id IS NOT NULL
                        LIMIT 1
                        """,
                    _ => throw new WorkflowRuntimeException("WorkflowSupportingFileSourceInvalid",
                        "Supporting-file source must be GeneratedDocument, Evidence, or ExistingContent.")
                };
                await using (var sourceFile = new NpgsqlCommand(sql, connection, transaction))
                {
                    sourceFile.Parameters.AddWithValue("tenant", tenantId);
                    sourceFile.Parameters.AddWithValue("instance", instanceId);
                    if (source == "ExistingContent")
                        sourceFile.Parameters.AddWithValue("ordinal", ConfiguredInt(
                            node, "contentItemOrdinal", 1, 1, 10_000));
                    await using var reader = await sourceFile.ExecuteReaderAsync(cancellationToken);
                    if (!await reader.ReadAsync(cancellationToken))
                        throw new WorkflowRuntimeException("WorkflowSupportingFileUnavailable",
                            $"Node '{node.Name}' could not resolve a current same-Document content item from {source}.");
                    documentId = reader.GetGuid(0);
                    contentItemId = reader.GetGuid(1);
                    itemVersionId = reader.GetGuid(2);
                }
                var linkId = Guid.NewGuid();
                await using (var link = new NpgsqlCommand("""
                    INSERT INTO workflow_supporting_file_links (
                        supporting_file_link_id, tenant_id, document_id,
                        workflow_instance_id, node_id, content_item_id,
                        item_version_id, source_kind, destination, created_by)
                    VALUES (@id, @tenant, @document, @instance, @node,
                        @content_item, @item_version, @source, @destination, @actor)
                    ON CONFLICT (tenant_id, workflow_instance_id, node_id) DO NOTHING
                    RETURNING supporting_file_link_id
                    """, connection, transaction))
                {
                    link.Parameters.AddWithValue("id", linkId);
                    link.Parameters.AddWithValue("tenant", tenantId);
                    link.Parameters.AddWithValue("document", documentId);
                    link.Parameters.AddWithValue("instance", instanceId);
                    link.Parameters.AddWithValue("node", node.NodeId);
                    link.Parameters.AddWithValue("content_item", contentItemId);
                    link.Parameters.AddWithValue("item_version", itemVersionId);
                    link.Parameters.AddWithValue("source", source);
                    link.Parameters.AddWithValue("destination", destination);
                    link.Parameters.AddWithValue("actor", actorUserId);
                    var inserted = await link.ExecuteScalarAsync(cancellationToken);
                    if (inserted is Guid persistedLinkId)
                        linkId = persistedLinkId;
                    else
                    {
                        await using var existing = new NpgsqlCommand("""
                            SELECT supporting_file_link_id
                            FROM workflow_supporting_file_links
                            WHERE tenant_id = @tenant AND workflow_instance_id = @instance
                              AND node_id = @node
                            """, connection, transaction);
                        existing.Parameters.AddWithValue("tenant", tenantId);
                        existing.Parameters.AddWithValue("instance", instanceId);
                        existing.Parameters.AddWithValue("node", node.NodeId);
                        linkId = (Guid)(await existing.ExecuteScalarAsync(cancellationToken)
                            ?? throw new WorkflowRuntimeException(
                                "WorkflowSupportingFileUnavailable",
                                $"Node '{node.Name}' could not persist its supporting-file link."));
                    }
                }
                previous = new { exists = false };
                next = new { supportingFileLinkId = linkId, contentItemId, itemVersionId, source, destination };
                break;
            }
            default: return;
        }

        await using var history = new NpgsqlCommand("""
            INSERT INTO workflow_document_action_history (
                action_id, tenant_id, workflow_instance_id, node_id, node_name,
                action_type, previous_value_json, new_value_json, actor_user_id, iteration_number)
            VALUES (@id, @tenant, @instance, @node, @name, @type, @previous, @next, @actor,
                    (SELECT current_iteration FROM workflow_instances WHERE tenant_id = @tenant AND workflow_instance_id = @instance))
            """, connection, transaction);
        history.Parameters.AddWithValue("id", Guid.NewGuid());
        history.Parameters.AddWithValue("tenant", tenantId);
        history.Parameters.AddWithValue("instance", instanceId);
        history.Parameters.AddWithValue("node", node.NodeId);
        history.Parameters.AddWithValue("name", node.Name);
        history.Parameters.AddWithValue("type", node.NodeType.ToString());
        history.Parameters.AddWithValue("previous", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(previous));
        history.Parameters.AddWithValue("next", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(next));
        history.Parameters.AddWithValue("actor", actorUserId);
        await history.ExecuteNonQueryAsync(cancellationToken);
    }

    private sealed record MetadataMutationResult(
        Guid DocumentId,
        IReadOnlyDictionary<string, string?> Before,
        IReadOnlyDictionary<string, string> After);

    private static async ValueTask ValidateStageRequirementsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid instanceId,
        Guid nodeId,
        CancellationToken cancellationToken)
    {
        await using var graphCommand = new NpgsqlCommand("""
            SELECT v.graph_json, i.document_id
            FROM workflow_instances i
            JOIN workflows w
              ON w.tenant_id = i.tenant_id AND w.workflow_id = i.workflow_id
            JOIN workflow_versions v ON v.workflow_id = w.workflow_id
              AND v.version_number = i.workflow_version_number
            WHERE i.tenant_id = @tenant AND i.workflow_instance_id = @instance
            """, connection, transaction);
        graphCommand.Parameters.AddWithValue("tenant", tenantId);
        graphCommand.Parameters.AddWithValue("instance", instanceId);
        string graphJson;
        Guid documentId;
        await using (var reader = await graphCommand.ExecuteReaderAsync(cancellationToken))
        {
            if (!await reader.ReadAsync(cancellationToken))
                throw new WorkflowNotFoundException("The Workflow instance was not found.");
            graphJson = reader.GetString(0);
            documentId = reader.GetGuid(1);
        }
        var graph = JsonSerializer.Deserialize<WorkflowGraphDefinition>(graphJson, JsonOptions)
            ?? throw new WorkflowRuntimeException("WorkflowGraphInvalid",
                "The activated Workflow graph is invalid.");
        var node = graph.Nodes.SingleOrDefault(item => item.NodeId == nodeId)
            ?? throw new WorkflowRuntimeException("WorkflowNodeMissing",
                "The current Workflow stage is unavailable.");
        var policies = WorkflowStageFieldPolicyParser.Parse(
            node.Configuration.GetValueOrDefault("fieldPoliciesJson"));
        if (policies.All(policy => !policy.Required && string.IsNullOrWhiteSpace(policy.ValidationPattern)))
            return;
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        await using (var metadata = new NpgsqlCommand("""
            SELECT field_key, value_json::text
            FROM document_metadata_values
            WHERE tenant_id = @tenant AND document_id = @document
              AND lower(field_key) = ANY(@keys)
            """, connection, transaction))
        {
            metadata.Parameters.AddWithValue("tenant", tenantId);
            metadata.Parameters.AddWithValue("document", documentId);
            metadata.Parameters.AddWithValue("keys", policies.Select(policy =>
                policy.FieldKey.ToLowerInvariant()).ToArray());
            await using var reader = await metadata.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
                values[reader.GetString(0)] = reader.GetString(1);
        }
        foreach (var policy in policies)
        {
            if (policy.Required && (!values.TryGetValue(policy.FieldKey, out var required) ||
                    IsEmptyMetadataValue(required)))
                throw new WorkflowRuntimeException("WorkflowStageFieldRequired",
                    $"Metadata field '{policy.FieldKey}' is required before completing '{node.Name}'.");
            if (!string.IsNullOrWhiteSpace(policy.ValidationPattern) &&
                values.TryGetValue(policy.FieldKey, out var candidate) &&
                !MatchesStagePattern(MetadataValueText(candidate), policy.ValidationPattern))
                throw new WorkflowRuntimeException("WorkflowStageFieldInvalid",
                    policy.ValidationMessage ??
                    $"Metadata field '{policy.FieldKey}' is not valid in '{node.Name}'.");
        }
    }

    private static bool IsEmptyMetadataValue(string json)
    {
        using var value = JsonDocument.Parse(json);
        return value.RootElement.ValueKind == JsonValueKind.Null ||
            value.RootElement.ValueKind == JsonValueKind.String &&
                string.IsNullOrWhiteSpace(value.RootElement.GetString()) ||
            value.RootElement.ValueKind == JsonValueKind.Array &&
                value.RootElement.GetArrayLength() == 0;
    }

    private static string MetadataValueText(string json)
    {
        using var value = JsonDocument.Parse(json);
        return value.RootElement.ValueKind switch
        {
            JsonValueKind.String => value.RootElement.GetString() ?? string.Empty,
            JsonValueKind.Array => string.Join(',', value.RootElement.EnumerateArray().Select(item =>
                item.ValueKind == JsonValueKind.String ? item.GetString() : item.GetRawText())),
            _ => value.RootElement.GetRawText()
        };
    }

    private static bool MatchesStagePattern(string value, string pattern)
    {
        try
        {
            return Regex.IsMatch(value, pattern, RegexOptions.CultureInvariant,
                TimeSpan.FromMilliseconds(100));
        }
        catch (RegexMatchTimeoutException) { return false; }
    }

    private async ValueTask<MetadataMutationResult> ApplyMetadataValuesAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid instanceId,
        IReadOnlyDictionary<string, string> configuredValues,
        CancellationToken cancellationToken,
        bool onlyWhenMissing = false)
    {
        Guid documentId;
        Guid roomId;
        Guid documentTypeId;
        await using (var instance = new NpgsqlCommand("""
            SELECT document_id, room_id, document_type_id
            FROM workflow_instances
            WHERE tenant_id = @tenant AND workflow_instance_id = @instance
              AND document_type_id IS NOT NULL
            """, connection, transaction))
        {
            instance.Parameters.AddWithValue("tenant", tenantId);
            instance.Parameters.AddWithValue("instance", instanceId);
            await using var reader = await instance.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
                throw new WorkflowRuntimeException("WorkflowMetadataDocumentTypeMissing",
                    "The Workflow document does not have an active Document Type.");
            documentId = reader.GetGuid(0);
            roomId = reader.GetGuid(1);
            documentTypeId = reader.GetGuid(2);
        }

        var definition = await new PostgreSqlDocumentTypeRepository(dataSource).FindAsync(
            tenantId, documentTypeId, cancellationToken)
            ?? throw new WorkflowRuntimeException("WorkflowMetadataDocumentTypeMissing",
                "The Workflow document's Document Type is unavailable.");
        var fields = definition.Fields.Where(field => !field.IsRetired)
            .ToDictionary(field => field.FieldKey, StringComparer.OrdinalIgnoreCase);
        var unknown = configuredValues.Keys.FirstOrDefault(key => !fields.ContainsKey(key));
        if (unknown is not null)
            throw new WorkflowRuntimeException("WorkflowMetadataFieldUnavailable",
                $"Metadata field '{unknown}' is not active on this Document Type.");
        if (configuredValues.Keys.Any(key =>
                fields[key].FieldType == DocumentMetadataFieldType.AutoSequence))
            throw new WorkflowRuntimeException("WorkflowMetadataFieldReadOnly",
                "Workflow automation cannot overwrite an AutoSequence metadata field.");

        var keys = configuredValues.Keys.Select(key => key.ToLowerInvariant()).ToArray();
        var existing = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        await using (var current = new NpgsqlCommand("""
            SELECT field_key, value_json::text
            FROM document_metadata_values
            WHERE tenant_id = @tenant AND document_id = @document
              AND lower(field_key) = ANY(@keys)
            FOR UPDATE
            """, connection, transaction))
        {
            current.Parameters.AddWithValue("tenant", tenantId);
            current.Parameters.AddWithValue("document", documentId);
            current.Parameters.AddWithValue("keys", keys);
            await using var reader = await current.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
                existing[reader.GetString(0)] = reader.GetString(1);
        }

        var pending = configuredValues.Where(item => !onlyWhenMissing || !existing.ContainsKey(item.Key))
            .ToDictionary(item => item.Key, item => item.Value, StringComparer.OrdinalIgnoreCase);
        if (pending.Count == 0)
            return new(documentId, new Dictionary<string, string?>(), new Dictionary<string, string>());
        IReadOnlyList<ValidatedDocumentMetadataValue> validated;
        try
        {
            validated = DocumentMetadataValueValidator.Validate(definition, pending.Select(item =>
                new DocumentMetadataInput(item.Key, MetadataDefaultToJson(fields[item.Key], item.Value))).ToArray(),
                requireRequiredFields: false);
        }
        catch (DocumentMetadataValidationException exception)
        {
            throw new WorkflowRuntimeException("WorkflowMetadataValueInvalid", exception.Message);
        }
        if (validated.Count != pending.Count || validated.Any(item => item.ValueJson is null))
            throw new WorkflowRuntimeException("WorkflowMetadataValueInvalid",
                "A Workflow metadata value cannot be empty.");

        var before = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var after = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var metadata in validated)
        {
            var field = fields[metadata.FieldKey];
            before[metadata.FieldKey] = field.IsSensitive ? "Sensitive" : existing.GetValueOrDefault(metadata.FieldKey);
            after[metadata.FieldKey] = field.IsSensitive ? "Sensitive" : metadata.ValueJson!;
            await using var upsert = new NpgsqlCommand("""
                INSERT INTO document_metadata_values (
                    document_id, tenant_id, room_id, document_type_id, field_id,
                    field_key, field_label, field_type, value_json, is_searchable,
                    is_sensitive, uniqueness_scope, normalized_value_hash)
                VALUES (@document, @tenant, @room, @document_type, @field,
                    @key, @label, @type, @value, @searchable, @sensitive,
                    @uniqueness, @hash)
                ON CONFLICT (document_id, field_id) DO UPDATE SET
                    field_key = EXCLUDED.field_key,
                    field_label = EXCLUDED.field_label,
                    field_type = EXCLUDED.field_type,
                    value_json = EXCLUDED.value_json,
                    is_searchable = EXCLUDED.is_searchable,
                    is_sensitive = EXCLUDED.is_sensitive,
                    uniqueness_scope = EXCLUDED.uniqueness_scope,
                    normalized_value_hash = EXCLUDED.normalized_value_hash
                """, connection, transaction);
            upsert.Parameters.AddWithValue("document", documentId);
            upsert.Parameters.AddWithValue("tenant", tenantId);
            upsert.Parameters.AddWithValue("room", roomId);
            upsert.Parameters.AddWithValue("document_type", documentTypeId);
            upsert.Parameters.AddWithValue("field", metadata.FieldId);
            upsert.Parameters.AddWithValue("key", metadata.FieldKey);
            upsert.Parameters.AddWithValue("label", metadata.Label);
            upsert.Parameters.AddWithValue("type", metadata.FieldType.ToString());
            upsert.Parameters.AddWithValue("value", NpgsqlDbType.Jsonb, metadata.ValueJson!);
            upsert.Parameters.AddWithValue("searchable", metadata.IsSearchable);
            upsert.Parameters.AddWithValue("sensitive", metadata.IsSensitive);
            upsert.Parameters.AddWithValue("uniqueness", metadata.UniquenessScope.ToString());
            upsert.Parameters.AddWithValue("hash", NpgsqlDbType.Text,
                metadata.UniquenessScope == DocumentFieldUniquenessScope.None ||
                    metadata.NormalizedValue is null ? DBNull.Value : Sha256(metadata.NormalizedValue));
            await upsert.ExecuteNonQueryAsync(cancellationToken);
        }
        await using (var document = new NpgsqlCommand("""
            UPDATE documents SET row_version = row_version + 1, updated_at = now()
            WHERE tenant_id = @tenant AND document_id = @document
            """, connection, transaction))
        {
            document.Parameters.AddWithValue("tenant", tenantId);
            document.Parameters.AddWithValue("document", documentId);
            await document.ExecuteNonQueryAsync(cancellationToken);
        }
        return new(documentId, before, after);
    }

    private static string MetadataDefaultToJson(
        DocumentMetadataFieldDefinition field,
        string value) => field.FieldType switch
        {
            DocumentMetadataFieldType.Number or DocumentMetadataFieldType.Currency => value.Trim(),
            DocumentMetadataFieldType.Checkbox => value.Trim().ToLowerInvariant(),
            DocumentMetadataFieldType.MultiSelect => JsonSerializer.Serialize(
                value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)),
            _ => JsonSerializer.Serialize(value.Trim())
        };

    private static async ValueTask<object?> UpdateDocumentScalarAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string tenantId,
        Guid instanceId, string column, object? value, CancellationToken cancellationToken)
    {
        var allowed = column is "status" or "folder_id" or "owner_user_id" ? column
            : throw new InvalidOperationException("Unsupported document automation column.");
        await using var command = new NpgsqlCommand($"""
            WITH target AS (
                SELECT d.tenant_id, d.document_id, d.{allowed} AS previous
                FROM workflow_instances i
                JOIN documents d ON d.tenant_id = i.tenant_id AND d.document_id = i.document_id
                WHERE i.tenant_id = @tenant AND i.workflow_instance_id = @instance
                FOR UPDATE OF d)
            UPDATE documents d SET {allowed} = @value, updated_at = now(), row_version = row_version + 1
            FROM target
            WHERE d.tenant_id = target.tenant_id AND d.document_id = target.document_id
            RETURNING target.previous
            """, connection, transaction);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("instance", instanceId);
        command.Parameters.Add(value switch
        {
            Guid guid => new NpgsqlParameter("value", NpgsqlDbType.Uuid) { Value = guid },
            null => new NpgsqlParameter("value", column == "folder_id" ? NpgsqlDbType.Uuid : NpgsqlDbType.Text) { Value = DBNull.Value },
            _ => new NpgsqlParameter("value", NpgsqlDbType.Text) { Value = value }
        });
        return await command.ExecuteScalarAsync(cancellationToken);
    }

    private static string Sha256(string value)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value.Trim().ToLowerInvariant()))).ToLowerInvariant();

    private static async ValueTask<bool> ArriveAtParallelJoinAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid instanceId,
        WorkflowNodeDefinition join,
        Guid sourceNodeId,
        int incomingCount,
        CancellationToken cancellationToken)
    {
        var rule = join.Configuration.GetValueOrDefault("joinRule")?.Trim() ?? "Everyone";
        var minimum = int.TryParse(join.Configuration.GetValueOrDefault("minimumBranches"), out var parsed)
            ? Math.Clamp(parsed, 1, incomingCount) : 1;
        var joinId = Guid.NewGuid();
        await using (var create = new NpgsqlCommand("""
            INSERT INTO workflow_parallel_joins (
                parallel_join_id, tenant_id, workflow_instance_id, node_id, node_name,
                join_rule, minimum_branches, required_branches, iteration_number)
            VALUES (@id, @tenant, @instance, @node, @name, @rule, @minimum, @required,
                    (SELECT current_iteration FROM workflow_instances WHERE tenant_id = @tenant AND workflow_instance_id = @instance))
            ON CONFLICT (workflow_instance_id, node_id, iteration_number) DO NOTHING
            """, connection, transaction))
        {
            create.Parameters.AddWithValue("id", joinId);
            create.Parameters.AddWithValue("tenant", tenantId);
            create.Parameters.AddWithValue("instance", instanceId);
            create.Parameters.AddWithValue("node", join.NodeId);
            create.Parameters.AddWithValue("name", join.Name);
            create.Parameters.AddWithValue("rule", rule);
            create.Parameters.AddWithValue("minimum", minimum);
            create.Parameters.AddWithValue("required", incomingCount);
            await create.ExecuteNonQueryAsync(cancellationToken);
        }

        string status;
        await using (var read = new NpgsqlCommand("""
            SELECT parallel_join_id, join_rule, minimum_branches, required_branches, status
            FROM workflow_parallel_joins
            WHERE tenant_id = @tenant AND workflow_instance_id = @instance AND node_id = @node
              AND iteration_number = (SELECT current_iteration FROM workflow_instances WHERE tenant_id = @tenant AND workflow_instance_id = @instance)
            FOR UPDATE
            """, connection, transaction))
        {
            read.Parameters.AddWithValue("tenant", tenantId);
            read.Parameters.AddWithValue("instance", instanceId);
            read.Parameters.AddWithValue("node", join.NodeId);
            await using var reader = await read.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
                throw new WorkflowRuntimeException("ParallelJoinUnavailable", $"Parallel join '{join.Name}' could not be initialized.");
            joinId = reader.GetGuid(0);
            rule = reader.GetString(1);
            minimum = reader.GetInt32(2);
            incomingCount = reader.GetInt32(3);
            status = reader.GetString(4);
        }
        if (status != "Waiting") return false;

        await using (var arrive = new NpgsqlCommand("""
            INSERT INTO workflow_parallel_join_arrivals (parallel_join_id, source_node_id)
            VALUES (@join, @source)
            ON CONFLICT DO NOTHING
            """, connection, transaction))
        {
            arrive.Parameters.AddWithValue("join", joinId);
            arrive.Parameters.AddWithValue("source", sourceNodeId);
            await arrive.ExecuteNonQueryAsync(cancellationToken);
        }
        int arrivals;
        await using (var count = new NpgsqlCommand("""
            SELECT count(*)
            FROM workflow_parallel_join_arrivals arrival
            JOIN workflow_parallel_joins join_state
              ON join_state.parallel_join_id = arrival.parallel_join_id
            WHERE join_state.tenant_id = @tenant
              AND join_state.workflow_instance_id = @instance
              AND arrival.parallel_join_id = @join
            """, connection, transaction))
        {
            count.Parameters.AddWithValue("tenant", tenantId);
            count.Parameters.AddWithValue("instance", instanceId);
            count.Parameters.AddWithValue("join", joinId);
            arrivals = Convert.ToInt32(await count.ExecuteScalarAsync(cancellationToken));
        }
        var threshold = rule switch { "Any" => 1, "Minimum" => minimum, _ => incomingCount };
        if (arrivals < threshold) return false;

        await using (var release = new NpgsqlCommand("""
            UPDATE workflow_parallel_joins
            SET status = 'Released', released_at = now()
            WHERE tenant_id = @tenant AND workflow_instance_id = @instance
              AND parallel_join_id = @join AND status = 'Waiting'
            """, connection, transaction))
        {
            release.Parameters.AddWithValue("tenant", tenantId);
            release.Parameters.AddWithValue("instance", instanceId);
            release.Parameters.AddWithValue("join", joinId);
            if (await release.ExecuteNonQueryAsync(cancellationToken) != 1) return false;
        }
        if (threshold < incomingCount)
        {
            await ExecuteInstanceAsync(connection, transaction, """
                UPDATE workflow_work_items SET status = 'Cancelled', row_version = row_version + 1
                WHERE tenant_id = @tenant AND workflow_instance_id = @instance AND status IN ('Waiting', 'Open');
                UPDATE workflow_task_groups SET status = 'Cancelled', row_version = row_version + 1
                WHERE tenant_id = @tenant AND workflow_instance_id = @instance AND status = 'Active';
                UPDATE workflow_task_sla_actions SET status = 'Cancelled', completed_at = now(), locked_by = NULL, locked_at = NULL, lease_expires_at = NULL
                WHERE tenant_id = @tenant AND workflow_instance_id = @instance AND status IN ('Pending', 'Processing', 'Failed');
                DELETE FROM workflow_scheduled_actions
                WHERE tenant_id = @tenant AND workflow_instance_id = @instance AND status IN ('Pending', 'Failed');
                """, tenantId, instanceId, cancellationToken);
        }
        return true;
    }

    private static string JoinDescription(WorkflowNodeDefinition join)
    {
        var rule = join.Configuration.GetValueOrDefault("joinRule") ?? "Everyone";
        return rule == "Minimum" ? $"Minimum {join.Configuration.GetValueOrDefault("minimumBranches") ?? "1"} branches" : $"{rule} branches";
    }

    private static async ValueTask<IReadOnlyDictionary<string, string?>> ReadDocumentContextAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid documentId,
        string startedBy,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            SELECT d.name, d.document_id, d.document_type_id, d.room_id,
                   r.display_name, m.field_key, m.value_json
            FROM documents d
            JOIN rooms r ON r.tenant_id = d.tenant_id AND r.room_id = d.room_id
            LEFT JOIN document_metadata_values m
              ON m.tenant_id = d.tenant_id AND m.document_id = d.document_id
            WHERE d.tenant_id = @tenant AND d.document_id = @document
            """, connection, transaction);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("document", documentId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var initialized = false;
        while (await reader.ReadAsync(cancellationToken))
        {
            if (!initialized)
            {
                values["document.name"] = reader.GetString(0);
                values["document.id"] = reader.GetGuid(1).ToString();
                values["document.typeId"] = reader.GetGuid(2).ToString();
                values["document.roomId"] = reader.GetGuid(3).ToString();
                values["workflow.startedBy"] = startedBy;
                values["document.roomName"] = reader.GetString(4);
                initialized = true;
            }
            if (reader.IsDBNull(5)) continue;
            var json = reader.IsDBNull(6) ? null : reader.GetString(6);
            var key = reader.GetString(5);
            values[key] = ScalarJson(json);
            values[$"metadata.{key}"] = ScalarJson(json);
        }
        return values;
    }

    private static async ValueTask<IReadOnlyDictionary<string, string?>> ReadDecisionContextAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid instanceId,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            SELECT i.document_name, i.document_id, i.document_type_id, i.room_id,
                   i.started_by, r.display_name, m.field_key, m.value_json
            FROM workflow_instances i
            JOIN rooms r ON r.tenant_id = i.tenant_id AND r.room_id = i.room_id
            LEFT JOIN document_metadata_values m
              ON m.tenant_id = i.tenant_id AND m.document_id = i.document_id
            WHERE i.tenant_id = @tenant AND i.workflow_instance_id = @instance
            """, connection, transaction);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("instance", instanceId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var initialized = false;
        while (await reader.ReadAsync(cancellationToken))
        {
            if (!initialized)
            {
                values["document.name"] = reader.GetString(0);
                values["document.id"] = reader.GetGuid(1).ToString();
                values["document.typeId"] = reader.GetGuid(2).ToString();
                values["document.roomId"] = reader.GetGuid(3).ToString();
                values["workflow.startedBy"] = reader.GetString(4);
                values["document.roomName"] = reader.GetString(5);
                initialized = true;
            }
            if (reader.IsDBNull(6)) continue;
            var json = reader.IsDBNull(7) ? null : reader.GetString(7);
            var key = reader.GetString(6);
            values[key] = ScalarJson(json);
            values[$"metadata.{key}"] = ScalarJson(json);
        }
        return values;
    }

    private static async ValueTask RefreshDecisionContextAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid instanceId,
        IDictionary<string, string?> context,
        CancellationToken cancellationToken)
    {
        context.TryGetValue("task.outcome", out var taskOutcome);
        var current = await ReadDecisionContextAsync(
            connection, transaction, tenantId, instanceId, cancellationToken);
        context.Clear();
        foreach (var value in current) context[value.Key] = value.Value;
        if (taskOutcome is not null) context["task.outcome"] = taskOutcome;
    }

    private static string? ScalarJson(string? json)
    {
        if (json is null) return null;
        using var document = JsonDocument.Parse(json);
        return document.RootElement.ValueKind switch
        {
            JsonValueKind.String => document.RootElement.GetString(),
            JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => document.RootElement.GetRawText(),
            _ => document.RootElement.GetRawText()
        };
    }

    private static async ValueTask CreateWorkItemAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid instanceId,
        WorkflowNodeDefinition node,
        string initiator,
        CancellationToken cancellationToken)
    {
        int iterationNumber;
        await using (var iteration = new NpgsqlCommand("""
            SELECT current_iteration FROM workflow_instances
            WHERE tenant_id = @tenant AND workflow_instance_id = @instance
            """, connection, transaction))
        {
            iteration.Parameters.AddWithValue("tenant", tenantId);
            iteration.Parameters.AddWithValue("instance", instanceId);
            iterationNumber = (int)(await iteration.ExecuteScalarAsync(cancellationToken)
                ?? throw new WorkflowNotFoundException("The workflow instance was not found."));
        }
        var assignee = node.Configuration.GetValueOrDefault("assignee")?.Trim();
        var assignmentMode = node.Configuration.GetValueOrDefault("assignmentMode")?.Trim();
        if (string.IsNullOrWhiteSpace(assignmentMode))
            assignmentMode = string.IsNullOrWhiteSpace(assignee)
                ? "Initiator"
                : assignee.StartsWith("user:", StringComparison.OrdinalIgnoreCase) ? "Users" : "Legacy";
        var completionRule = node.Configuration.GetValueOrDefault("completionRule")?.Trim() ?? "AnyOne";
        var rejectionRule = node.Configuration.GetValueOrDefault("rejectionRule")?.Trim() ?? "AnyRejects";
        var minimum = int.TryParse(node.Configuration.GetValueOrDefault("minimumCompletions"), out var parsedMinimum)
            ? Math.Max(1, parsedMinimum) : 1;
        var requiredPercentage = decimal.TryParse(
            node.Configuration.GetValueOrDefault("requiredPercentage"),
            System.Globalization.NumberStyles.Number,
            System.Globalization.CultureInfo.InvariantCulture,
            out var parsedPercentage) ? Math.Clamp(parsedPercentage, 0.01m, 100m) : (decimal?)null;
        var minimumRejections = int.TryParse(node.Configuration.GetValueOrDefault("minimumRejections"), out var parsedRejections)
            ? Math.Max(1, parsedRejections) : 1;
        var participants = await ResolveParticipantsAsync(
            connection, transaction, tenantId, instanceId, assignmentMode, assignee,
            node.Configuration, initiator, cancellationToken);
        if (participants.Count == 0)
            throw new WorkflowRuntimeException("WorkflowParticipantsUnavailable", $"Node '{node.Name}' did not resolve any active room participant.");
        // An explicit order cannot enlarge the tenant/room-authorized participant snapshot.
        // Absent keys retain legacy ordering; new group members follow configured people.
        if (completionRule == "Sequential" && node.Configuration.TryGetValue("participantSequence", out var sequence))
        {
            var orderedIds = sequence.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            participants = participants.OrderBy(p => {
                var index = Array.FindIndex(orderedIds, id => string.Equals(id, p.UserId, StringComparison.OrdinalIgnoreCase));
                return index < 0 ? int.MaxValue : index;
            }).ToArray();
        }
        minimum = WorkflowAssignmentPolicy.RequiredCompletions(
            completionRule, participants.Count,
            node.Configuration.GetValueOrDefault("minimumCompletions"),
            node.Configuration.GetValueOrDefault("requiredPercentage"));
        minimum = Math.Min(minimum, participants.Count);
        minimumRejections = Math.Min(minimumRejections, participants.Count);
        var groupId = Guid.NewGuid();
        DateTimeOffset? dueAt = !string.IsNullOrWhiteSpace(node.Configuration.GetValueOrDefault("dueDuration"))
            && TryDuration(node.Configuration.GetValueOrDefault("dueDuration"), out var dueDuration)
                ? DateTimeOffset.UtcNow.Add(dueDuration) : null;
        var signatureRequirement = node.Configuration.GetValueOrDefault("signatureRequirement") == "Required"
            ? "Required" : "None";
        var signatureFields = (node.Configuration.GetValueOrDefault("signatureFieldNames") ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(20)
            .ToArray();
        var signatureRequiredOutcomes = (node.Configuration.GetValueOrDefault("signatureRequiredOutcomes")
                ?? (node.NodeType == WorkflowNodeType.Approval ? "Approved" : "Completed"))
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var rejectionReasonRequirement = node.NodeType == WorkflowNodeType.Approval
            && node.Configuration.GetValueOrDefault("rejectionReasonRequirement") == "Required"
                ? "Required" : "Optional";
        var requestChangesEnabled = node.NodeType == WorkflowNodeType.Approval
            && string.Equals(node.Configuration.GetValueOrDefault("requestChangesEnabled"), "true", StringComparison.OrdinalIgnoreCase);
        var requestChangesTarget = requestChangesEnabled
            ? node.Configuration.GetValueOrDefault("requestChangesTarget") ?? "Originator"
            : null;
        var requestChangesTargetNodeId = requestChangesTarget == "Node"
            && Guid.TryParse(node.Configuration.GetValueOrDefault("requestChangesTargetNodeId"), out var configuredTarget)
                ? configuredTarget : (Guid?)null;
        var defaultActions = node.NodeType == WorkflowNodeType.Approval
            ? requestChangesEnabled
                ? new[] { "Approved", "Rejected", "ChangesRequested", "Comment" }
                : new[] { "Approved", "Rejected", "Comment" }
            : new[] { "Completed", "Comment" };
        var allowedActions = (node.Configuration.GetValueOrDefault("allowedActions") ?? string.Join(',', defaultActions))
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var actionLabels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Approved"] = node.Configuration.GetValueOrDefault("approvedActionLabel")?.Trim() ?? "Approve",
            ["Rejected"] = node.Configuration.GetValueOrDefault("rejectedActionLabel")?.Trim() ?? "Reject",
            ["ChangesRequested"] = node.Configuration.GetValueOrDefault("requestChangesActionLabel")?.Trim() ?? "Request changes",
            ["Completed"] = node.Configuration.GetValueOrDefault("completedActionLabel")?.Trim() ?? "Complete"
        };
        var commentVisibility = node.Configuration.GetValueOrDefault("commentVisibility") ?? "ParticipantsAndAdministrators";
        var previousParticipantNotifications = node.Configuration.GetValueOrDefault("previousParticipantNotifications") ?? "OnResubmission";
        await using (var group = new NpgsqlCommand("""
            INSERT INTO workflow_task_groups (
                task_group_id, tenant_id, workflow_instance_id, node_id, node_name, node_type,
                assignment_mode, completion_rule, minimum_completions, rejection_rule,
                minimum_rejections, participant_snapshot_json, iteration_number, required_percentage)
            VALUES (@id, @tenant, @instance, @node, @name, @type, @assignment,
                    @completion, @minimum, @rejection, @minimum_rejections, @participants, @iteration, @percentage)
            ON CONFLICT (workflow_instance_id, node_id, iteration_number) DO NOTHING
            """, connection, transaction))
        {
            group.Parameters.AddWithValue("id", groupId);
            group.Parameters.AddWithValue("tenant", tenantId);
            group.Parameters.AddWithValue("instance", instanceId);
            group.Parameters.AddWithValue("node", node.NodeId);
            group.Parameters.AddWithValue("name", node.Name);
            group.Parameters.AddWithValue("type", node.NodeType.ToString());
            group.Parameters.AddWithValue("assignment", assignmentMode);
            group.Parameters.AddWithValue("completion", completionRule);
            group.Parameters.AddWithValue("minimum", minimum);
            group.Parameters.AddWithValue("rejection", rejectionRule);
            group.Parameters.AddWithValue("minimum_rejections", minimumRejections);
            group.Parameters.AddWithValue("iteration", iterationNumber);
            group.Parameters.AddWithValue("percentage", NpgsqlDbType.Numeric,
                (object?)requiredPercentage ?? DBNull.Value);
            group.Parameters.AddWithValue("participants", NpgsqlDbType.Jsonb,
                JsonSerializer.Serialize(participants.Select((item, index) => new
                {
                    order = index + 1, userId = item.UserId, role = item.Role
                }), JsonOptions));
            if (await group.ExecuteNonQueryAsync(cancellationToken) == 0) return;
        }

        for (var index = 0; index < participants.Count; index++)
        {
            var participant = participants[index];
            var workItemId = Guid.NewGuid();
            await using var command = new NpgsqlCommand("""
                INSERT INTO workflow_work_items (
                    work_item_id, tenant_id, workflow_instance_id, document_id, room_id,
                    node_id, node_name, node_type, assigned_user_id, assigned_role, status,
                    due_at, task_group_id, participant_order,
                    signature_requirement, required_signature_fields,
                    signature_required_outcomes, rejection_reason_requirement,
                    iteration_number, request_changes_enabled, request_changes_target,
                    request_changes_target_node_id, allowed_actions, action_labels,
                    comment_visibility, previous_participant_notifications,
                    input_document_version_id)
                SELECT @id, i.tenant_id, i.workflow_instance_id, i.document_id, i.room_id,
                       @node, @name, @type, @user, @role, @status, @due, @group, @order,
                       @signature_requirement, @signature_fields, @signature_outcomes, @rejection_reason,
                       @iteration, @request_changes_enabled, @request_changes_target,
                       @request_changes_target_node, @allowed_actions, @action_labels,
                       @comment_visibility, @previous_participant_notifications, d.current_version_id
                FROM workflow_instances i
                JOIN documents d ON d.tenant_id = i.tenant_id AND d.document_id = i.document_id
                WHERE i.tenant_id = @tenant AND i.workflow_instance_id = @instance
                """, connection, transaction);
            command.Parameters.AddWithValue("id", workItemId);
            command.Parameters.AddWithValue("node", node.NodeId);
            command.Parameters.AddWithValue("name", node.Name);
            command.Parameters.AddWithValue("type", node.NodeType.ToString());
            command.Parameters.AddWithValue("user", NpgsqlDbType.Text, (object?)participant.UserId ?? DBNull.Value);
            command.Parameters.AddWithValue("role", NpgsqlDbType.Text, (object?)participant.Role ?? DBNull.Value);
            command.Parameters.AddWithValue("status", completionRule == "Sequential" && index > 0 ? "Waiting" : "Open");
            command.Parameters.AddWithValue("due", NpgsqlDbType.TimestampTz, (object?)dueAt ?? DBNull.Value);
            command.Parameters.AddWithValue("group", groupId);
            command.Parameters.AddWithValue("order", index + 1);
            command.Parameters.AddWithValue("signature_requirement", signatureRequirement);
            command.Parameters.AddWithValue("signature_fields", signatureFields);
            command.Parameters.AddWithValue("signature_outcomes", signatureRequiredOutcomes);
            command.Parameters.AddWithValue("rejection_reason", rejectionReasonRequirement);
            command.Parameters.AddWithValue("iteration", iterationNumber);
            command.Parameters.AddWithValue("request_changes_enabled", requestChangesEnabled);
            command.Parameters.AddWithValue("request_changes_target", NpgsqlDbType.Text,
                (object?)requestChangesTarget ?? DBNull.Value);
            command.Parameters.AddWithValue("request_changes_target_node", NpgsqlDbType.Uuid,
                (object?)requestChangesTargetNodeId ?? DBNull.Value);
            command.Parameters.AddWithValue("allowed_actions", allowedActions);
            command.Parameters.AddWithValue("action_labels", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(actionLabels, JsonOptions));
            command.Parameters.AddWithValue("comment_visibility", commentVisibility);
            command.Parameters.AddWithValue("previous_participant_notifications", previousParticipantNotifications);
            command.Parameters.AddWithValue("tenant", tenantId);
            command.Parameters.AddWithValue("instance", instanceId);
            await command.ExecuteNonQueryAsync(cancellationToken);
            if (completionRule != "Sequential" || index == 0)
                await CreateTaskNotificationAsync(
                    connection, transaction, tenantId, instanceId, workItemId,
                    node.Name, node.NodeType, participant.UserId,
                    "WorkflowTaskAssigned", "Attention", dueAt, false, cancellationToken);
        }
        if (dueAt is not null)
            await ScheduleTaskSlaAsync(connection, transaction, tenantId, instanceId, groupId, node, dueAt.Value, cancellationToken);
        if (iterationNumber > 1 && node.NodeType == WorkflowNodeType.Approval
            && previousParticipantNotifications != "Never")
            await EnqueuePriorParticipantNotificationAsync(
                connection, transaction, tenantId, instanceId, node, iterationNumber, cancellationToken);
    }

    private static async ValueTask ScheduleTaskSlaAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string tenantId, Guid instanceId,
        Guid groupId, WorkflowNodeDefinition node, DateTimeOffset dueAt, CancellationToken cancellationToken)
    {
        var actions = new List<(string Type, DateTimeOffset Due, string Template, string Recipient, string? TargetRole, string? Reason)>();
        if (TryConfiguredDuration(node.Configuration.GetValueOrDefault("reminderBefore"), out var reminder))
            actions.Add(("Reminder", dueAt.Subtract(reminder), "workflow-task-reminder",
                node.Configuration.GetValueOrDefault("reminderRecipient")?.Trim() ?? "initiator", null, null));

        var overdueAction = node.Configuration.GetValueOrDefault("overdueAction")?.Trim();
        if (!string.IsNullOrWhiteSpace(overdueAction)
            && TryConfiguredDuration(node.Configuration.GetValueOrDefault("overdueAfter"), out var overdueAfter))
            actions.Add((overdueAction, dueAt.Add(overdueAfter), "workflow-task-overdue",
                node.Configuration.GetValueOrDefault("overdueRecipient")?.Trim() ?? "initiator",
                node.Configuration.GetValueOrDefault("overdueRole")?.Trim(),
                node.Configuration.GetValueOrDefault("overdueReason")?.Trim()));
        else if (TryConfiguredDuration(node.Configuration.GetValueOrDefault("escalationAfter"), out var escalation))
            actions.Add(("Escalation", dueAt.Add(escalation), "workflow-task-escalation",
                node.Configuration.GetValueOrDefault("escalationRecipient")?.Trim() ?? "role:TenantAdministrator",
                node.Configuration.GetValueOrDefault("escalationRole")?.Trim(), null));
        foreach (var action in actions)
        {
            await using var command = new NpgsqlCommand("""
                INSERT INTO workflow_task_sla_actions (
                    sla_action_id, tenant_id, workflow_instance_id, task_group_id,
                    node_id, node_name, action_type, template_key, recipient,
                    escalation_role, due_at, decision_reason, configured_by, iteration_number)
                VALUES (@id, @tenant, @instance, @group, @node, @name, @type,
                        @template, @recipient, @role, @due, @reason,
                        (SELECT v.updated_by
                         FROM workflow_instances i
                         JOIN workflows w
                           ON w.tenant_id = i.tenant_id AND w.workflow_id = i.workflow_id
                         JOIN workflow_versions v ON v.workflow_id = w.workflow_id
                          AND v.version_number = i.workflow_version_number
                         WHERE i.tenant_id = @tenant AND i.workflow_instance_id = @instance),
                        (SELECT current_iteration FROM workflow_instances
                         WHERE tenant_id = @tenant AND workflow_instance_id = @instance))
                ON CONFLICT (task_group_id, action_type, iteration_number) DO NOTHING
                """, connection, transaction);
            command.Parameters.AddWithValue("id", Guid.NewGuid());
            command.Parameters.AddWithValue("tenant", tenantId);
            command.Parameters.AddWithValue("instance", instanceId);
            command.Parameters.AddWithValue("group", groupId);
            command.Parameters.AddWithValue("node", node.NodeId);
            command.Parameters.AddWithValue("name", node.Name);
            command.Parameters.AddWithValue("type", action.Type);
            command.Parameters.AddWithValue("template", action.Template);
            command.Parameters.AddWithValue("recipient", action.Recipient);
            command.Parameters.AddWithValue("role", NpgsqlDbType.Text, (object?)action.TargetRole ?? DBNull.Value);
            command.Parameters.AddWithValue("due", action.Due);
            command.Parameters.AddWithValue("reason", NpgsqlDbType.Text, (object?)action.Reason ?? DBNull.Value);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    private static bool TryConfiguredDuration(string? value, out TimeSpan duration)
    {
        if (string.IsNullOrWhiteSpace(value)) { duration = default; return false; }
        return TryDuration(value, out duration);
    }

    private static async ValueTask<IReadOnlyList<TaskParticipant>> ResolveParticipantsAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string tenantId, Guid instanceId,
        string assignmentMode, string? legacyAssignee, IReadOnlyDictionary<string, string> configuration,
        string initiator, CancellationToken cancellationToken)
    {
        if (assignmentMode == "Initiator") return [new(initiator, null)];
        if (assignmentMode == "Legacy")
        {
            if (legacyAssignee?.StartsWith("user:", StringComparison.OrdinalIgnoreCase) == true)
                return [new(legacyAssignee[5..].Trim(), null)];
            var role = legacyAssignee?.StartsWith("role:", StringComparison.OrdinalIgnoreCase) == true
                ? legacyAssignee[5..].Trim() : legacyAssignee;
            return [new(null, string.IsNullOrWhiteSpace(role) ? "Member" : role)];
        }

        var requestedUsers = (configuration.GetValueOrDefault("participantUserIds") ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(value => Guid.TryParse(value, out _)).Select(Guid.Parse).Distinct().ToArray();
        var roleValue = configuration.GetValueOrDefault("assigneeRole")?.Trim();
        var requestedGroup = Guid.TryParse(configuration.GetValueOrDefault("participantGroupId"), out var groupId)
            ? groupId : Guid.Empty;
        var sql = assignmentMode switch
        {
            "Users" => """
                SELECT DISTINCT u.user_id::text
                FROM workflow_instances i
                JOIN users u ON u.tenant_id = i.tenant_id AND u.user_id = ANY(@users) AND u.is_active
                LEFT JOIN saas_memberships m ON m.tenant_id = u.tenant_id AND m.user_id = u.user_id
                WHERE i.tenant_id = @tenant AND i.workflow_instance_id = @instance
                  AND (NOT EXISTS (SELECT 1 FROM saas_subscriptions s WHERE s.tenant_id = i.tenant_id)
                       OR (m.status = 'Active' AND (m.all_rooms_access OR EXISTS (
                           SELECT 1 FROM saas_membership_rooms mr
                           WHERE mr.tenant_id = m.tenant_id AND mr.user_id = m.user_id AND mr.room_id = i.room_id))))
                ORDER BY u.user_id::text
                """,
            "Role" => """
                SELECT DISTINCT u.user_id::text
                FROM workflow_instances i
                JOIN users u ON u.tenant_id = i.tenant_id AND u.is_active
                JOIN saas_memberships m ON m.tenant_id = u.tenant_id AND m.user_id = u.user_id AND m.status = 'Active'
                LEFT JOIN user_roles ur ON ur.user_id = u.user_id
                LEFT JOIN roles r ON r.role_id = ur.role_id AND r.tenant_id = u.tenant_id
                WHERE i.tenant_id = @tenant AND i.workflow_instance_id = @instance
                  AND (lower(m.content_role) = lower(@role) OR lower(r.role_code) = lower(@role) OR lower(r.display_name) = lower(@role)
                       OR (lower(@role) = 'tenant administrators' AND m.is_tenant_administrator))
                  AND (m.is_tenant_administrator OR m.all_rooms_access OR EXISTS (
                      SELECT 1 FROM saas_membership_rooms mr
                      WHERE mr.tenant_id = m.tenant_id AND mr.user_id = m.user_id AND mr.room_id = i.room_id))
                ORDER BY u.user_id::text
                """,
            "Group" => """
                SELECT DISTINCT u.user_id::text
                FROM workflow_instances i
                JOIN repository_groups g
                  ON g.tenant_id = i.tenant_id AND g.group_id = @group AND g.is_active
                JOIN repository_group_memberships gm
                  ON gm.tenant_id = g.tenant_id AND gm.group_id = g.group_id
                JOIN users u
                  ON u.tenant_id = gm.tenant_id AND u.user_id = gm.user_id AND u.is_active
                LEFT JOIN saas_memberships m ON m.tenant_id = u.tenant_id AND m.user_id = u.user_id
                WHERE i.tenant_id = @tenant AND i.workflow_instance_id = @instance
                  AND (NOT EXISTS (SELECT 1 FROM saas_subscriptions s WHERE s.tenant_id = i.tenant_id)
                       OR (m.status = 'Active' AND (m.all_rooms_access OR EXISTS (
                           SELECT 1 FROM saas_membership_rooms mr
                           WHERE mr.tenant_id = m.tenant_id AND mr.user_id = m.user_id AND mr.room_id = i.room_id))))
                ORDER BY u.user_id::text
                """,
            "RoomMembers" => """
                SELECT DISTINCT u.user_id::text
                FROM workflow_instances i
                JOIN users u ON u.tenant_id = i.tenant_id AND u.is_active
                JOIN saas_memberships m ON m.tenant_id = u.tenant_id AND m.user_id = u.user_id AND m.status = 'Active'
                WHERE i.tenant_id = @tenant AND i.workflow_instance_id = @instance
                  AND (m.is_tenant_administrator OR m.all_rooms_access OR EXISTS (
                      SELECT 1 FROM saas_membership_rooms mr
                      WHERE mr.tenant_id = m.tenant_id AND mr.user_id = m.user_id AND mr.room_id = i.room_id))
                ORDER BY u.user_id::text
                """,
            _ => throw new WorkflowRuntimeException("WorkflowAssignmentModeInvalid", $"Assignment mode '{assignmentMode}' is not supported.")
        };
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("instance", instanceId);
        if (assignmentMode == "Users") command.Parameters.AddWithValue("users", requestedUsers);
        if (assignmentMode == "Role") command.Parameters.AddWithValue("role", roleValue ?? "Member");
        if (assignmentMode == "Group") command.Parameters.AddWithValue("group", requestedGroup);
        var values = new List<TaskParticipant>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) values.Add(new(reader.GetString(0), null));
        return values;
    }

    private static async ValueTask ScheduleAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid instanceId,
        WorkflowNodeDefinition node,
        CancellationToken cancellationToken)
    {
        if (!TryDuration(node.Configuration.GetValueOrDefault("duration"), out var duration))
            throw new WorkflowRuntimeException(
                "WorkflowDurationInvalid",
                $"Node '{node.Name}' requires an ISO-8601 duration such as PT24H.");
        await using var command = new NpgsqlCommand("""
            INSERT INTO workflow_scheduled_actions (
                scheduled_action_id, tenant_id, workflow_instance_id, node_id,
                node_name, action_type, due_at, iteration_number)
            VALUES (@id, @tenant, @instance, @node, @name, @type, @due,
                    (SELECT current_iteration FROM workflow_instances WHERE tenant_id = @tenant AND workflow_instance_id = @instance))
            ON CONFLICT (workflow_instance_id, node_id, iteration_number) DO NOTHING
            """, connection, transaction);
        command.Parameters.AddWithValue("id", Guid.NewGuid());
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("instance", instanceId);
        command.Parameters.AddWithValue("node", node.NodeId);
        command.Parameters.AddWithValue("name", node.Name);
        command.Parameters.AddWithValue("type", node.NodeType.ToString());
        command.Parameters.AddWithValue("due", DateTimeOffset.UtcNow.Add(duration));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async ValueTask ScheduleEvidenceGateAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid instanceId,
        WorkflowNodeDefinition node,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            INSERT INTO workflow_scheduled_actions (
                scheduled_action_id, tenant_id, workflow_instance_id, node_id,
                node_name, action_type, due_at, iteration_number)
            VALUES (@id, @tenant, @instance, @node, @name, 'EvidenceGate',
                    now() + interval '30 seconds',
                    (SELECT current_iteration FROM workflow_instances
                     WHERE tenant_id = @tenant AND workflow_instance_id = @instance))
            ON CONFLICT (workflow_instance_id, node_id, iteration_number)
            DO UPDATE SET status = 'Pending', due_at = EXCLUDED.due_at,
                available_at = now(), locked_by = NULL, locked_at = NULL,
                lease_expires_at = NULL, completed_at = NULL, last_error = NULL
            WHERE workflow_scheduled_actions.status <> 'Processing'
               OR workflow_scheduled_actions.lease_expires_at <= now()
            """, connection, transaction);
        command.Parameters.AddWithValue("id", Guid.NewGuid());
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("instance", instanceId);
        command.Parameters.AddWithValue("node", node.NodeId);
        command.Parameters.AddWithValue("name", node.Name);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async ValueTask ScheduleEvidenceValidationGateAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid instanceId,
        WorkflowNodeDefinition node,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            INSERT INTO workflow_scheduled_actions (
                scheduled_action_id, tenant_id, workflow_instance_id, node_id,
                node_name, action_type, due_at, iteration_number)
            VALUES (@id, @tenant, @instance, @node, @name, 'EvidenceValidationGate',
                    now() + interval '30 seconds',
                    (SELECT current_iteration FROM workflow_instances
                     WHERE tenant_id = @tenant AND workflow_instance_id = @instance))
            ON CONFLICT (workflow_instance_id, node_id, iteration_number)
            DO UPDATE SET status = 'Pending', due_at = EXCLUDED.due_at,
                available_at = now(), locked_by = NULL, locked_at = NULL,
                lease_expires_at = NULL, completed_at = NULL, last_error = NULL
            WHERE workflow_scheduled_actions.status <> 'Processing'
               OR workflow_scheduled_actions.lease_expires_at <= now()
            """, connection, transaction);
        command.Parameters.AddWithValue("id", Guid.NewGuid());
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("instance", instanceId);
        command.Parameters.AddWithValue("node", node.NodeId);
        command.Parameters.AddWithValue("name", node.Name);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async ValueTask ScheduleSignatureGateAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid instanceId,
        WorkflowNodeDefinition node,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            INSERT INTO workflow_scheduled_actions (
                scheduled_action_id, tenant_id, workflow_instance_id, node_id,
                node_name, action_type, due_at, iteration_number)
            VALUES (@id, @tenant, @instance, @node, @name, 'SignatureGate',
                    now() + interval '30 seconds',
                    (SELECT current_iteration FROM workflow_instances
                     WHERE tenant_id = @tenant AND workflow_instance_id = @instance))
            ON CONFLICT (workflow_instance_id, node_id, iteration_number)
            DO UPDATE SET status = 'Pending', due_at = EXCLUDED.due_at,
                available_at = now(), locked_by = NULL, locked_at = NULL,
                lease_expires_at = NULL, completed_at = NULL, last_error = NULL
            WHERE workflow_scheduled_actions.status <> 'Processing'
               OR workflow_scheduled_actions.lease_expires_at <= now()
            """, connection, transaction);
        command.Parameters.AddWithValue("id", Guid.NewGuid());
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("instance", instanceId);
        command.Parameters.AddWithValue("node", node.NodeId);
        command.Parameters.AddWithValue("name", node.Name);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async ValueTask ScheduleIntegrationGateAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid instanceId,
        WorkflowNodeDefinition node,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            INSERT INTO workflow_scheduled_actions (
                scheduled_action_id, tenant_id, workflow_instance_id, node_id,
                node_name, action_type, due_at, iteration_number)
            VALUES (@id, @tenant, @instance, @node, @name, 'IntegrationGate',
                    now() + interval '30 seconds',
                    (SELECT current_iteration FROM workflow_instances
                     WHERE tenant_id = @tenant AND workflow_instance_id = @instance))
            ON CONFLICT (workflow_instance_id, node_id, iteration_number)
            DO UPDATE SET status = 'Pending', due_at = EXCLUDED.due_at,
                available_at = now(), locked_by = NULL, locked_at = NULL,
                lease_expires_at = NULL, completed_at = NULL, last_error = NULL
            WHERE workflow_scheduled_actions.status <> 'Processing'
               OR workflow_scheduled_actions.lease_expires_at <= now()
            """, connection, transaction);
        command.Parameters.AddWithValue("id", Guid.NewGuid());
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("instance", instanceId);
        command.Parameters.AddWithValue("node", node.NodeId);
        command.Parameters.AddWithValue("name", node.Name);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async ValueTask ScheduleGenerationGateAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string tenantId,
        Guid instanceId, WorkflowNodeDefinition node, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            INSERT INTO workflow_scheduled_actions (
                scheduled_action_id, tenant_id, workflow_instance_id, node_id,
                node_name, action_type, due_at, iteration_number)
            VALUES (@id, @tenant, @instance, @node, @name, 'GenerationGate',
                    now() + interval '30 seconds',
                    (SELECT current_iteration FROM workflow_instances
                     WHERE tenant_id = @tenant AND workflow_instance_id = @instance))
            ON CONFLICT (workflow_instance_id, node_id, iteration_number)
            DO UPDATE SET status = 'Pending', due_at = EXCLUDED.due_at,
                available_at = now(), locked_by = NULL, locked_at = NULL,
                lease_expires_at = NULL, completed_at = NULL, last_error = NULL
            WHERE workflow_scheduled_actions.status <> 'Processing'
               OR workflow_scheduled_actions.lease_expires_at <= now()
            """, connection, transaction);
        command.Parameters.AddWithValue("id", Guid.NewGuid());
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("instance", instanceId);
        command.Parameters.AddWithValue("node", node.NodeId);
        command.Parameters.AddWithValue("name", node.Name);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async ValueTask CreateRuntimeGenerationJobAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string tenantId,
        Guid instanceId, WorkflowNodeDefinition node, string actorUserId,
        CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(node.Configuration.GetValueOrDefault("templateId"), out var templateId)
            || templateId == Guid.Empty)
            throw new WorkflowRuntimeException("WorkflowDocumentTemplateUnavailable",
                $"Node '{node.Name}' requires an immutable document template.");
        Guid documentId;
        string documentName;
        await using (var context = new NpgsqlCommand("""
            SELECT document_id, document_name FROM workflow_instances
            WHERE tenant_id = @tenant AND workflow_instance_id = @instance
              AND status = 'Running' FOR SHARE
            """, connection, transaction))
        {
            context.Parameters.AddWithValue("tenant", tenantId);
            context.Parameters.AddWithValue("instance", instanceId);
            await using var reader = await context.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
                throw new WorkflowRuntimeException("WorkflowInstanceUnavailable",
                    "The running workflow instance is unavailable.");
            documentId = reader.GetGuid(0);
            documentName = reader.GetString(1);
        }
        var configuredName = node.Configuration.GetValueOrDefault("outputName")?.Trim();
        var outputName = string.IsNullOrWhiteSpace(configuredName)
            ? $"{string.Concat(documentName.Select(character => Path.GetInvalidFileNameChars().Contains(character) ? '-' : character))}-generated.pdf"
            : configuredName;
        if (outputName.Length is < 1 or > 512 || outputName.Any(char.IsControl))
            throw new WorkflowRuntimeException("WorkflowGeneratedNameInvalid",
                "The generated content-item name is invalid.");
        var destination = node.Configuration.GetValueOrDefault("destination")?.Trim() ?? "{}";
        var destinationJson = destination.StartsWith('{') ? JsonObjectOrEmpty(destination)
            : JsonSerializer.Serialize(new { mode = destination }, JsonOptions);
        var jobId = Guid.NewGuid();
        await using var insert = new NpgsqlCommand("""
            INSERT INTO workflow_generation_jobs (
                workflow_generation_job_id, tenant_id, document_id,
                workflow_instance_id, node_id, template_id, output_name,
                destination_json, maximum_attempts)
            SELECT @id, @tenant, @document, @instance, @node,
                   template.template_id, @name, @destination, @maximum
            FROM form_templates template
            WHERE template.tenant_id = @tenant AND template.template_id = @template
            ON CONFLICT (tenant_id, workflow_instance_id, node_id) DO NOTHING
            """, connection, transaction);
        insert.Parameters.AddWithValue("id", jobId);
        insert.Parameters.AddWithValue("tenant", tenantId);
        insert.Parameters.AddWithValue("document", documentId);
        insert.Parameters.AddWithValue("instance", instanceId);
        insert.Parameters.AddWithValue("node", node.NodeId);
        insert.Parameters.AddWithValue("template", templateId);
        insert.Parameters.AddWithValue("name", outputName);
        insert.Parameters.AddWithValue("destination", NpgsqlDbType.Jsonb, destinationJson);
        insert.Parameters.AddWithValue("maximum", ConfiguredInt(node, "maximumAttempts", 5, 1, 20));
        var inserted = await insert.ExecuteNonQueryAsync(cancellationToken);
        if (inserted == 0)
        {
            await using var existing = new NpgsqlCommand("""
                SELECT EXISTS (SELECT 1 FROM workflow_generation_jobs
                    WHERE tenant_id = @tenant AND workflow_instance_id = @instance
                      AND node_id = @node)
                """, connection, transaction);
            existing.Parameters.AddWithValue("tenant", tenantId);
            existing.Parameters.AddWithValue("instance", instanceId);
            existing.Parameters.AddWithValue("node", node.NodeId);
            if (!(bool)(await existing.ExecuteScalarAsync(cancellationToken) ?? false))
                throw new WorkflowRuntimeException("WorkflowDocumentTemplateUnavailable",
                    "The configured immutable document template is unavailable.");
            return;
        }
        await InsertRuntimeAuditAsync(connection, transaction, tenantId, actorUserId,
            "workflow.generation_queued", "WorkflowGenerationJob", jobId,
            documentId, instanceId, node.NodeId,
            new Dictionary<string, string>
            {
                ["templateId"] = templateId.ToString(), ["outputName"] = outputName
            }, cancellationToken);
    }

    private static async ValueTask CreateRuntimeIntegrationJobAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid instanceId,
        WorkflowNodeDefinition node,
        string actorUserId,
        IReadOnlyDictionary<string, string?> metadata,
        CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(node.Configuration.GetValueOrDefault("connectionId"),
                out var connectionId) || connectionId == Guid.Empty)
            throw new WorkflowRuntimeException("WorkflowIntegrationConnectionUnavailable",
                $"Node '{node.Name}' requires an active integration connection.");
        var operationKey = node.Configuration.GetValueOrDefault(
            node.NodeType == WorkflowNodeType.IntegrationAction ? "actionKey" : "operationKey")?.Trim();
        if (string.IsNullOrWhiteSpace(operationKey) || operationKey.Length > 100)
            throw new WorkflowRuntimeException("WorkflowIntegrationOperationUnavailable",
                $"Node '{node.Name}' requires a bounded allowlisted operation.");
        Guid documentId;
        string documentName;
        int iterationNumber;
        await using (var context = new NpgsqlCommand("""
            SELECT document_id, document_name, current_iteration FROM workflow_instances
            WHERE tenant_id = @tenant AND workflow_instance_id = @instance
              AND status = 'Running' FOR SHARE
            """, connection, transaction))
        {
            context.Parameters.AddWithValue("tenant", tenantId);
            context.Parameters.AddWithValue("instance", instanceId);
            await using var reader = await context.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
                throw new WorkflowRuntimeException("WorkflowInstanceUnavailable",
                    "The running workflow instance is unavailable.");
            documentId = reader.GetGuid(0);
            documentName = reader.GetString(1);
            iterationNumber = reader.GetInt32(2);
        }
        var isCanonicalInsuranceOperation = InsuranceConnectorContract.OperationCodes.Contains(operationKey);
        var perIteration = WorkflowIntegrationRepeatPolicy.Enabled(node);
        if (perIteration && !await PostgreSqlWorkflowIntegrationRepeat.AllowedAsync(connection,transaction,tenantId,node,cancellationToken))
            throw new WorkflowRuntimeException("WorkflowIntegrationRepeatUnsafe", "This operation is no longer an approved synchronous read-only check. No new request was queued.");
        var jobIteration = perIteration ? iterationNumber : 0;
        if (operationKey.StartsWith("insurance.", StringComparison.Ordinal)
            && !isCanonicalInsuranceOperation)
            throw new WorkflowRuntimeException("WorkflowInsuranceOperationUnsupported",
                $"Node '{node.Name}' does not use a canonical insurance operation.");
        if (!WorkflowInsurancePartyReferenceDisclosure.TryParse(
                node.Configuration, operationKey, out var disclosedPartyRoles,
                out var disclosureError))
            throw new WorkflowRuntimeException("WorkflowInsuranceRequestInvalid",
                disclosureError!);
        IReadOnlyList<InsuranceExternalReference> partyReferences = [];
        if (disclosedPartyRoles.Count > 0)
            partyReferences = await ReadDisclosedInsurancePartyReferencesAsync(
                connection, transaction, tenantId, documentId, instanceId,
                disclosedPartyRoles, cancellationToken);
        string? structuredApprovalReference = null;
        if (string.Equals(operationKey, InsuranceConnectorContract.UpdateClaimStatus,
                StringComparison.Ordinal)
            && string.IsNullOrWhiteSpace(
                node.Configuration.GetValueOrDefault("approvalReferenceFieldKey")))
            structuredApprovalReference = await ReadInsuranceStatusApprovalReferenceAsync(
                connection, transaction, tenantId, instanceId, iterationNumber,
                cancellationToken);
        var request = isCanonicalInsuranceOperation
            ? CreateCanonicalInsuranceRequest(
                operationKey, node, metadata, partyReferences,
                documentId, instanceId, iterationNumber, structuredApprovalReference)
            : JsonSerializer.Serialize(new
            {
                documentId, documentName, workflowInstanceId = instanceId,
                workflowNodeId = node.NodeId, operationKey
            }, JsonOptions);
        var jobId = Guid.NewGuid();
        await using var insert = new NpgsqlCommand("""
            INSERT INTO workflow_integration_jobs (
                workflow_integration_job_id, tenant_id, document_id,
                workflow_instance_id, node_id, connection_id, job_kind,
                connection_version, operation_key, request_json, maximum_attempts, iteration_number)
            SELECT @id, @tenant, @document, @instance, @node,
                   connection.connection_id, @kind, connection.row_version,
                   @operation, @request, @maximum, @job_iteration
            FROM integration_connections connection
            WHERE connection.tenant_id = @tenant AND connection.connection_id = @connection
              AND connection.status = 'Active' AND connection.endpoint_uri IS NOT NULL
              AND connection.settings_json -> 'workflowOperations' ? @operation
              AND (NOT @repeat_readonly OR (upper(connection.settings_json->'workflowOperations'->@operation->>'method')='GET'
                AND connection.settings_json->'workflowOperations'->@operation->>'repeatSafety'='ReadOnly'
                AND COALESCE(connection.settings_json->'workflowOperations'->@operation->>'deliveryMode','Synchronous')='Synchronous'))
              AND (@operation NOT LIKE 'insurance.%' OR EXISTS (
                  SELECT 1 FROM insurance_connector_adapters adapter
                  WHERE adapter.tenant_id=connection.tenant_id
                    AND adapter.connection_id=connection.connection_id
                    AND adapter.status='Active'
                    AND adapter.connector_subject IS NOT NULL
                    AND adapter.contract_version=@insurance_contract
                    AND adapter.conformance_suite_version=@insurance_suite
                    AND adapter.certification_expires_at > now()
                    AND adapter.evidence_signature IS NOT NULL
                    AND adapter.evidence_signing_key_id IS NOT NULL
                    AND adapter.certified_connection_version=connection.row_version
                    AND adapter.certified_operations_json ? @operation
                    AND (@operation <> 'insurance.payment.approved.submit'
                        OR (adapter.financial_actions_enabled
                            AND length(btrim(adapter.business_approval_reference)) BETWEEN 1 AND 200))))
            ON CONFLICT (tenant_id, workflow_instance_id, node_id, iteration_number) DO NOTHING
            """, connection, transaction);
        insert.Parameters.AddWithValue("id", jobId);
        insert.Parameters.AddWithValue("tenant", tenantId);
        insert.Parameters.AddWithValue("document", documentId);
        insert.Parameters.AddWithValue("instance", instanceId);
        insert.Parameters.AddWithValue("node", node.NodeId);
        insert.Parameters.AddWithValue("connection", connectionId);
        insert.Parameters.AddWithValue("kind", node.NodeType.ToString());
        insert.Parameters.AddWithValue("operation", operationKey);
        insert.Parameters.AddWithValue("job_iteration", jobIteration);
        insert.Parameters.AddWithValue("repeat_readonly", perIteration);
        insert.Parameters.AddWithValue("insurance_contract", InsuranceConnectorContract.ContractVersion);
        insert.Parameters.AddWithValue("insurance_suite", InsuranceConnectorContract.ConformanceSuiteVersion);
        insert.Parameters.AddWithValue("request", NpgsqlDbType.Jsonb, request);
        insert.Parameters.AddWithValue("maximum", ConfiguredInt(node,
            "maximumAttempts", 5, 1, 20));
        var inserted = await insert.ExecuteNonQueryAsync(cancellationToken);
        if (inserted == 0)
        {
            await using var existing = new NpgsqlCommand("""
                SELECT EXISTS (SELECT 1 FROM workflow_integration_jobs
                    WHERE tenant_id = @tenant AND workflow_instance_id = @instance
                      AND node_id = @node AND iteration_number = @job_iteration)
                """, connection, transaction);
            existing.Parameters.AddWithValue("tenant", tenantId);
            existing.Parameters.AddWithValue("instance", instanceId);
            existing.Parameters.AddWithValue("node", node.NodeId);
            existing.Parameters.AddWithValue("job_iteration", jobIteration);
            if (!(bool)(await existing.ExecuteScalarAsync(cancellationToken) ?? false))
                throw new WorkflowRuntimeException("WorkflowIntegrationOperationUnavailable",
                    "The configured connection is inactive or does not allow this Workflow operation.");
            return;
        }
        await InsertRuntimeAuditAsync(connection, transaction, tenantId, actorUserId,
            "workflow.integration_queued", "WorkflowIntegrationJob", jobId,
            documentId, instanceId, node.NodeId,
            new Dictionary<string, string>
            {
                ["connectionId"] = connectionId.ToString(), ["operationKey"] = operationKey,
                ["jobKind"] = node.NodeType.ToString(),
                ["iterationNumber"] = jobIteration.ToString(CultureInfo.InvariantCulture),
                ["partyReferenceCount"] = partyReferences.Count.ToString(CultureInfo.InvariantCulture)
            }, cancellationToken);
    }

    private static async ValueTask<IReadOnlyList<InsuranceExternalReference>>
        ReadDisclosedInsurancePartyReferencesAsync(
            NpgsqlConnection connection,
            NpgsqlTransaction transaction,
            string tenantId,
            Guid documentId,
            Guid instanceId,
            IReadOnlyList<string> roleCodes,
            CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            SELECT lower(source_type), lower(role_code), btrim(source_reference)
            FROM workflow_document_participants
            WHERE tenant_id = @tenant AND document_id = @document AND is_active
              AND (workflow_instance_id = @instance OR workflow_instance_id IS NULL)
              AND lower(role_code) = ANY(@roles)
              AND verification_status = 'Verified'
              AND consent_status IN ('Granted', 'NotRequired')
              AND source_type IN ('Integration', 'Api', 'PortalIdentity')
              AND source_reference IS NOT NULL
              AND length(btrim(source_reference)) > 0
            ORDER BY role_code, participant_id
            LIMIT 101
            """, connection, transaction);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("document", documentId);
        command.Parameters.AddWithValue("instance", instanceId);
        command.Parameters.AddWithValue("roles", NpgsqlDbType.Array | NpgsqlDbType.Text,
            roleCodes.Select(value => value.ToLowerInvariant()).ToArray());
        var values = new List<InsuranceExternalReference>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var system = reader.GetString(0);
            var type = reader.GetString(1);
            var value = reader.GetString(2);
            if (system.Length > 80 || type.Length > 80 || value.Length > 240)
                throw new WorkflowRuntimeException("WorkflowInsuranceRequestInvalid",
                    "An authorized participant external reference exceeds the canonical insurance contract bounds.");
            if (values.Any(existing => string.Equals(existing.System, system, StringComparison.Ordinal)
                    && string.Equals(existing.Type, type, StringComparison.Ordinal)
                    && string.Equals(existing.Value, value, StringComparison.Ordinal)))
                continue;
            values.Add(new(system, type, value));
        }
        if (values.Count > 100)
            throw new WorkflowRuntimeException("WorkflowInsuranceRequestInvalid",
                "A canonical insurance request can disclose at most 100 party references.");
        return values;
    }

    private static string CreateCanonicalInsuranceRequest(
        string operationKey,
        WorkflowNodeDefinition node,
        IReadOnlyDictionary<string, string?> metadata,
        IReadOnlyList<InsuranceExternalReference> partyReferences,
        Guid documentId,
        Guid instanceId,
        int iterationNumber,
        string? structuredApprovalReference)
    {
        string? Optional(string configurationKey, string defaultFieldKey, int maximum)
        {
            var fieldKey = node.Configuration.GetValueOrDefault(configurationKey)?.Trim();
            if (string.IsNullOrWhiteSpace(fieldKey)) fieldKey = defaultFieldKey;
            if (!metadata.TryGetValue(fieldKey, out var value) || string.IsNullOrWhiteSpace(value))
                return null;
            value = value.Trim();
            if (value.Length > maximum)
                throw InvalidInsuranceRequest(node, fieldKey,
                    $"cannot exceed {maximum} characters");
            return value;
        }

        string Required(string configurationKey, string defaultFieldKey, int maximum) =>
            Optional(configurationKey, defaultFieldKey, maximum)
            ?? throw InvalidInsuranceRequest(node,
                node.Configuration.GetValueOrDefault(configurationKey)?.Trim() ?? defaultFieldKey,
                "is required");

        DateOnly RequiredDate(string configurationKey, string defaultFieldKey)
        {
            var raw = Required(configurationKey, defaultFieldKey, 40);
            if (!DateOnly.TryParseExact(raw, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var value))
                throw InvalidInsuranceRequest(node,
                    node.Configuration.GetValueOrDefault(configurationKey)?.Trim() ?? defaultFieldKey,
                    "must be an ISO date");
            return value;
        }

        string RequiredStatusApprovalReference()
        {
            var configuredField = node.Configuration
                .GetValueOrDefault("approvalReferenceFieldKey")?.Trim();
            if (!string.IsNullOrWhiteSpace(configuredField))
                return Required("approvalReferenceFieldKey",
                    "insurance.businessApprovalReference", 200);
            return structuredApprovalReference
                ?? throw new WorkflowRuntimeException(
                    "WorkflowInsuranceApprovalEvidenceUnavailable",
                    $"Node '{node.Name}' requires a Proceed claim decision or a later approved human review in the current Workflow iteration.");
        }

        var idempotencyKey = $"cv-{instanceId:N}-{node.NodeId:N}-{iterationNumber}";
        object request = operationKey switch
        {
            InsuranceConnectorContract.FindPolicy => CreatePolicyLookupRequest(
                node, Optional, RequiredDate),
            InsuranceConnectorContract.ValidatePolicyCoverage => new InsuranceCoverageValidationRequest(
                Required("policyIdFieldKey", "insurance.policyId", 200),
                RequiredDate("lossDateFieldKey", "insurance.lossDate"),
                Required("lossTypeFieldKey", "insurance.lossType", 120),
                Optional("jurisdictionFieldKey", "insurance.jurisdiction", 120), null),
            InsuranceConnectorContract.FindDuplicateClaims => new InsuranceDuplicateClaimRequest(
                Required("policyIdFieldKey", "insurance.policyId", 200),
                RequiredDate("lossDateFieldKey", "insurance.lossDate"),
                Required("lossTypeFieldKey", "insurance.lossType", 120), partyReferences, null),
            InsuranceConnectorContract.GetClaimFinancials => new InsuranceClaimFinancialsRequest(
                Required("claimIdFieldKey", "insurance.claimId", 200)),
            InsuranceConnectorContract.CreateClaim => new InsuranceClaimCreateRequest(
                idempotencyKey, instanceId, documentId,
                Required("policyIdFieldKey", "insurance.policyId", 200),
                RequiredDate("lossDateFieldKey", "insurance.lossDate"),
                Required("lossTypeFieldKey", "insurance.lossType", 120),
                Optional("jurisdictionFieldKey", "insurance.jurisdiction", 120),
                new Dictionary<string, string>(), partyReferences),
            InsuranceConnectorContract.UpdateClaimStatus => new InsuranceClaimStatusUpdateRequest(
                idempotencyKey, instanceId,
                Required("claimIdFieldKey", "insurance.claimId", 200),
                Required("currentStatusFieldKey", "insurance.claimStatus", 80),
                Required("targetStatusFieldKey", "insurance.targetClaimStatus", 80),
                RequiredStatusApprovalReference(),
                null),
            InsuranceConnectorContract.SubmitApprovedPaymentInstruction =>
                new InsuranceApprovedPaymentInstructionRequest(
                    idempotencyKey, instanceId,
                    Required("claimIdFieldKey", "insurance.claimId", 200),
                    Required("approvalReferenceFieldKey", "insurance.businessApprovalReference", 200),
                    RequiredInsuranceMoney(node, metadata),
                    Required("payeeExternalIdFieldKey", "insurance.payeeExternalId", 200),
                    Required("paymentMethodCodeFieldKey", "insurance.paymentMethodCode", 120),
                    null),
            InsuranceConnectorContract.GetPaymentStatus => new InsurancePaymentStatusRequest(
                Required("claimIdFieldKey", "insurance.claimId", 200),
                Required("paymentIdFieldKey", "insurance.paymentId", 200)),
            _ => throw new WorkflowRuntimeException("WorkflowInsuranceOperationUnsupported",
                $"Node '{node.Name}' does not use a canonical insurance operation.")
        };
        var json = JsonSerializer.Serialize(request, request.GetType(), JsonOptions);
        using var canonical = JsonDocument.Parse(json);
        if (!InsuranceConnectorConformanceRunner.ValidateRuntimeRequest(
                operationKey, canonical.RootElement, out _))
            throw new WorkflowRuntimeException("WorkflowInsuranceRequestInvalid",
                $"Node '{node.Name}' could not create a valid canonical insurance request.");
        return json;
    }

    private static async ValueTask<string?> ReadInsuranceStatusApprovalReferenceAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid instanceId,
        int iterationNumber,
        CancellationToken cancellationToken)
    {
        Guid decisionId;
        string outcome;
        DateTimeOffset evaluatedAt;
        await using (var decision = new NpgsqlCommand("""
            SELECT decision_id, outcome, evaluated_at
            FROM insurance_claim_decisions
            WHERE tenant_id=@tenant AND workflow_instance_id=@instance
              AND workflow_iteration_number=@iteration
            ORDER BY evaluated_at DESC, decision_id DESC
            LIMIT 1
            """, connection, transaction))
        {
            decision.Parameters.AddWithValue("tenant", tenantId);
            decision.Parameters.AddWithValue("instance", instanceId);
            decision.Parameters.AddWithValue("iteration", iterationNumber);
            await using var reader = await decision.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken)) return null;
            decisionId = reader.GetGuid(0);
            outcome = reader.GetString(1);
            evaluatedAt = reader.GetFieldValue<DateTimeOffset>(2);
        }
        if (string.Equals(outcome, InsuranceClaimDecisionOutcome.Proceed.ToString(),
                StringComparison.Ordinal))
            return $"contentverse:insurance-decision:{decisionId:N}";
        if (!string.Equals(outcome, InsuranceClaimDecisionOutcome.ManualReview.ToString(),
                StringComparison.Ordinal)) return null;

        await using var approval = new NpgsqlCommand("""
            SELECT work_item_id
            FROM workflow_work_items
            WHERE tenant_id=@tenant AND workflow_instance_id=@instance
              AND iteration_number=@iteration AND node_type='Approval'
              AND status='Completed' AND lower(outcome)='approved'
              AND completed_at >= @evaluated
            ORDER BY completed_at DESC, work_item_id DESC
            LIMIT 1
            """, connection, transaction);
        approval.Parameters.AddWithValue("tenant", tenantId);
        approval.Parameters.AddWithValue("instance", instanceId);
        approval.Parameters.AddWithValue("iteration", iterationNumber);
        approval.Parameters.AddWithValue("evaluated", evaluatedAt);
        return await approval.ExecuteScalarAsync(cancellationToken) is Guid workItemId
            ? $"contentverse:workflow-approval:{workItemId:N}"
            : null;
    }

    private static InsuranceMoney RequiredInsuranceMoney(
        WorkflowNodeDefinition node,
        IReadOnlyDictionary<string, string?> metadata)
    {
        var amountField = node.Configuration.GetValueOrDefault("amountFieldKey")?.Trim();
        if (string.IsNullOrWhiteSpace(amountField)) amountField = "insurance.requestedPayment";
        if (!metadata.TryGetValue(amountField, out var amountText)
            || !decimal.TryParse(amountText, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount)
            || amount is < 0 or > 1_000_000_000m)
            throw InvalidInsuranceRequest(node, amountField,
                "must be a number from 0 through 1,000,000,000");
        var currencyField = node.Configuration.GetValueOrDefault("currencyFieldKey")?.Trim();
        if (string.IsNullOrWhiteSpace(currencyField)) currencyField = "insurance.currency";
        if (!metadata.TryGetValue(currencyField, out var currency) || currency is null)
            throw InvalidInsuranceRequest(node, currencyField,
                "must be a three-letter uppercase currency code");
        currency = currency.Trim();
        if (currency.Length != 3
            || currency.Any(character => character is < 'A' or > 'Z'))
            throw InvalidInsuranceRequest(node, currencyField,
                "must be a three-letter uppercase currency code");
        return new(amount, currency);
    }

    private static InsurancePolicyLookupRequest CreatePolicyLookupRequest(
        WorkflowNodeDefinition node,
        Func<string, string, int, string?> optional,
        Func<string, string, DateOnly> requiredDate)
    {
        var policyNumber = optional("policyNumberFieldKey", "insurance.policyNumber", 200);
        var insuredExternalId = optional(
            "insuredExternalIdFieldKey", "insurance.insuredExternalId", 200);
        var claimantExternalId = optional(
            "claimantExternalIdFieldKey", "insurance.claimantExternalId", 200);
        if (policyNumber is null && insuredExternalId is null && claimantExternalId is null)
            throw InvalidInsuranceRequest(node, "insurance.policyNumber",
                "or another configured policy lookup identifier is required");
        return new(policyNumber, insuredExternalId, claimantExternalId,
            requiredDate("lossDateFieldKey", "insurance.lossDate"), null);
    }

    private static WorkflowRuntimeException InvalidInsuranceRequest(
        WorkflowNodeDefinition node, string fieldKey, string problem) =>
        new("WorkflowInsuranceRequestInvalid",
            $"Node '{node.Name}' cannot create its canonical insurance request because Document field '{fieldKey}' {problem}.");

    private sealed record WorkflowSignatureSource(
        Guid DocumentId,
        Guid DocumentVersionId,
        Guid ArtifactId,
        string DocumentName,
        string SourceKind,
        Guid? ContentItemId = null,
        Guid? ItemVersionId = null);

    private static async ValueTask<WorkflowSignatureSource> ReadSignatureSourceAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid instanceId,
        WorkflowGraphDefinition graph,
        WorkflowNodeDefinition node,
        CancellationToken cancellationToken)
    {
        var sourceKind = node.Configuration.GetValueOrDefault("source")?.Trim()
            ?? "PrimaryContent";
        if (sourceKind == "GeneratedDocument")
        {
            var sourceNodeKey = node.Configuration.GetValueOrDefault("sourceNodeKey")?.Trim();
            var sourceNode = graph.Nodes.SingleOrDefault(candidate =>
                candidate.NodeType == WorkflowNodeType.GenerateDocument
                && candidate.NodeKey.Equals(sourceNodeKey, StringComparison.OrdinalIgnoreCase))
                ?? throw new WorkflowRuntimeException("WorkflowSignatureGenerationNodeUnavailable",
                    "The configured Generate Document source is unavailable.");
            await using var generated = new NpgsqlCommand("""
                SELECT instance.document_id, version.document_version_id,
                       version.artifact_id, instance.document_name,
                       job.generated_content_item_id, job.generated_item_version_id
                FROM workflow_instances instance
                JOIN workflow_generation_jobs job
                  ON job.tenant_id = instance.tenant_id
                 AND job.workflow_instance_id = instance.workflow_instance_id
                 AND job.node_id = @source_node
                 AND job.status = 'Succeeded'
                 AND job.generated_content_item_id IS NOT NULL
                 AND job.generated_item_version_id IS NOT NULL
                JOIN document_content_item_versions version
                  ON version.tenant_id = job.tenant_id
                 AND version.document_id = job.document_id
                 AND version.content_item_id = job.generated_content_item_id
                 AND version.item_version_id = job.generated_item_version_id
                JOIN document_artifacts artifact
                  ON artifact.tenant_id = version.tenant_id
                 AND artifact.artifact_id = version.artifact_id
                 AND artifact.artifact_type = 'Original'
                WHERE instance.tenant_id = @tenant
                  AND instance.workflow_instance_id = @instance
                FOR SHARE OF instance, job, version, artifact
                """, connection, transaction);
            generated.Parameters.AddWithValue("tenant", tenantId);
            generated.Parameters.AddWithValue("instance", instanceId);
            generated.Parameters.AddWithValue("source_node", sourceNode.NodeId);
            await using var reader = await generated.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
                throw new WorkflowRuntimeException("WorkflowSignatureGeneratedSourceUnavailable",
                    "The configured generated Document has not completed with an immutable content-item version.");
            return new(reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2),
                reader.GetString(3), sourceKind, reader.GetGuid(4), reader.GetGuid(5));
        }

        var ordinal = sourceKind switch
        {
            "PrimaryContent" => 1,
            "ExistingContent" when int.TryParse(
                node.Configuration.GetValueOrDefault("contentItemOrdinal"), out var configured)
                && configured is >= 1 and <= 10_000 => configured,
            "ExistingContent" => throw new WorkflowRuntimeException(
                "WorkflowSignatureContentOrdinalInvalid",
                "Existing-content signature sources require a valid content-item ordinal."),
            _ => throw new WorkflowRuntimeException("WorkflowSignatureSourceInvalid",
                "Choose PrimaryContent, GeneratedDocument, or ExistingContent for signature.")
        };
        await using var content = new NpgsqlCommand("""
            SELECT instance.document_id, snapshot.document_version_id,
                   version.artifact_id, instance.document_name,
                   snapshot.content_item_id, snapshot.item_version_id
            FROM workflow_instances instance
            JOIN documents document
              ON document.tenant_id = instance.tenant_id
             AND document.document_id = instance.document_id
            JOIN document_revision_content_items snapshot
              ON snapshot.tenant_id = document.tenant_id
             AND snapshot.document_id = document.document_id
             AND snapshot.document_version_id = document.current_version_id
             AND snapshot.ordinal = @ordinal
            JOIN document_content_item_versions version
              ON version.tenant_id = snapshot.tenant_id
             AND version.content_item_id = snapshot.content_item_id
             AND version.item_version_id = snapshot.item_version_id
            JOIN document_artifacts artifact
              ON artifact.tenant_id = version.tenant_id
             AND artifact.artifact_id = version.artifact_id
             AND artifact.artifact_type = 'Original'
            WHERE instance.tenant_id = @tenant
              AND instance.workflow_instance_id = @instance
            FOR SHARE OF instance, document, snapshot, version, artifact
            """, connection, transaction);
        content.Parameters.AddWithValue("tenant", tenantId);
        content.Parameters.AddWithValue("instance", instanceId);
        content.Parameters.AddWithValue("ordinal", ordinal);
        await using (var reader = await content.ExecuteReaderAsync(cancellationToken))
        {
            if (!await reader.ReadAsync(cancellationToken))
                throw new WorkflowRuntimeException("WorkflowSignatureSourceUnavailable",
                    $"Content item {ordinal} is not available in the current immutable Document revision.");
            return new(reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2),
                reader.GetString(3), sourceKind, reader.GetGuid(4), reader.GetGuid(5));
        }
    }

    private static async ValueTask CreateRuntimeSignatureEnvelopeAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid instanceId,
        WorkflowGraphDefinition graph,
        WorkflowNodeDefinition node,
        string actorUserId,
        CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(node.Configuration.GetValueOrDefault("providerConnectionId"),
                out var connectionId) || connectionId == Guid.Empty)
            throw new WorkflowRuntimeException("WorkflowSignatureProviderUnavailable",
                $"Node '{node.Name}' requires an active signature-provider connection.");
        var participantRole = node.Configuration.GetValueOrDefault("participantRoleCode")?.Trim()
            ?? throw new WorkflowRuntimeException("WorkflowParticipantRoleMissing",
                $"Node '{node.Name}' requires a signer participant role.");
        var signatureSource = await ReadSignatureSourceAsync(connection, transaction,
            tenantId, instanceId, graph, node, cancellationToken);
        var documentId = signatureSource.DocumentId;
        var sourceVersionId = signatureSource.DocumentVersionId;
        var sourceArtifactId = signatureSource.ArtifactId;
        var documentName = signatureSource.DocumentName;
        string signerName;
        string signerEmail;
        await using (var signer = new NpgsqlCommand("""
            SELECT participant.display_name, contact.normalized_value
            FROM workflow_document_participants participant
            JOIN workflow_participant_contact_points contact
              ON contact.tenant_id = participant.tenant_id
             AND contact.participant_id = participant.participant_id
             AND contact.channel = 'Email' AND contact.is_active AND contact.is_primary
             AND contact.verification_status = 'Verified'
            WHERE participant.tenant_id = @tenant AND participant.document_id = @document
              AND participant.is_active AND participant.verification_status = 'Verified'
              AND participant.consent_status = 'Granted'
              AND lower(participant.role_code) = lower(@role)
            ORDER BY participant.updated_at DESC, participant.participant_id
            LIMIT 1 FOR SHARE OF participant, contact
            """, connection, transaction))
        {
            signer.Parameters.AddWithValue("tenant", tenantId);
            signer.Parameters.AddWithValue("document", documentId);
            signer.Parameters.AddWithValue("role", participantRole);
            await using var reader = await signer.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
                throw new WorkflowRuntimeException("WorkflowSignatureRecipientUnavailable",
                    "A verified, consenting signer email is required.");
            signerName = reader.GetString(0);
            signerEmail = reader.GetString(1);
        }
        var envelopeId = Guid.NewGuid();
        var recipients = JsonSerializer.Serialize(new[]
        {
            new { name = signerName, email = signerEmail, routingOrder = 1,
                anchorText = node.Configuration.GetValueOrDefault("anchorText") ?? string.Empty }
        }, JsonOptions);
        await using var insert = new NpgsqlCommand("""
            INSERT INTO external_signature_envelopes (
                envelope_request_id, tenant_id, connection_id, provider_code,
                document_id, source_version_id, source_artifact_id,
                workflow_instance_id, workflow_node_id, subject, message,
                recipients_json, maximum_attempts, created_by)
            SELECT @id, @tenant, connection.connection_id, connection.provider_code,
                   @document, @version, @artifact, @instance, @node,
                   @subject, @message, @recipients, @maximum, @actor
            FROM integration_connections connection
            WHERE connection.tenant_id = @tenant AND connection.connection_id = @connection
              AND connection.status = 'Active'
              AND connection.provider_code IN ('docusign', 'adobe-sign')
            ON CONFLICT (tenant_id, workflow_instance_id, workflow_node_id) DO NOTHING
            """, connection, transaction);
        insert.Parameters.AddWithValue("id", envelopeId);
        insert.Parameters.AddWithValue("tenant", tenantId);
        insert.Parameters.AddWithValue("connection", connectionId);
        insert.Parameters.AddWithValue("document", documentId);
        insert.Parameters.AddWithValue("version", sourceVersionId);
        insert.Parameters.AddWithValue("artifact", sourceArtifactId);
        insert.Parameters.AddWithValue("instance", instanceId);
        insert.Parameters.AddWithValue("node", node.NodeId);
        insert.Parameters.AddWithValue("subject", node.Configuration.GetValueOrDefault("subject")?.Trim()
            ?? $"Signature requested: {documentName}");
        insert.Parameters.Add("message", NpgsqlDbType.Text).Value =
            (object?)node.Configuration.GetValueOrDefault("message")?.Trim() ?? DBNull.Value;
        insert.Parameters.AddWithValue("recipients", NpgsqlDbType.Jsonb, recipients);
        insert.Parameters.AddWithValue("maximum", ConfiguredInt(node,
            "maximumAttempts", 5, 1, 20));
        insert.Parameters.AddWithValue("actor", actorUserId);
        if (await insert.ExecuteNonQueryAsync(cancellationToken) == 0)
        {
            await using var existing = new NpgsqlCommand("""
                SELECT EXISTS (SELECT 1 FROM external_signature_envelopes
                    WHERE tenant_id = @tenant AND workflow_instance_id = @instance
                      AND workflow_node_id = @node)
                """, connection, transaction);
            existing.Parameters.AddWithValue("tenant", tenantId);
            existing.Parameters.AddWithValue("instance", instanceId);
            existing.Parameters.AddWithValue("node", node.NodeId);
            if (!(bool)(await existing.ExecuteScalarAsync(cancellationToken) ?? false))
                throw new WorkflowRuntimeException("WorkflowSignatureProviderUnavailable",
                    "The configured signature-provider connection is not active.");
            return;
        }
        await InsertRuntimeAuditAsync(connection, transaction, tenantId, actorUserId,
            AuditAction.WorkflowSignatureRequested, "ExternalSignatureEnvelope", envelopeId,
            documentId, instanceId, node.NodeId,
            new Dictionary<string, string>
            {
                ["providerConnectionId"] = connectionId.ToString(),
                ["participantRoleCode"] = participantRole,
                ["sourceKind"] = signatureSource.SourceKind,
                ["sourceArtifactId"] = sourceArtifactId.ToString(),
                ["sourceDocumentVersionId"] = sourceVersionId.ToString(),
                ["sourceContentItemId"] = signatureSource.ContentItemId?.ToString() ?? "None",
                ["sourceItemVersionId"] = signatureSource.ItemVersionId?.ToString() ?? "None"
            }, cancellationToken);
    }

    private static async ValueTask InitializeEvidenceValidationAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid instanceId,
        WorkflowNodeDefinition node,
        string actorUserId,
        CancellationToken cancellationToken)
    {
        var requirementCode = node.Configuration.GetValueOrDefault("requirementCode")?.Trim()
            ?? throw new WorkflowRuntimeException("WorkflowEvidenceRequirementCodeMissing",
                $"Node '{node.Name}' requires an evidence requirement code.");
        Guid? evidenceId = null;
        Guid? documentId = null;
        long? nextVersion = null;
        await using (var command = new NpgsqlCommand("""
            UPDATE workflow_evidence_requirements
            SET state = 'AutomatedChecks', decision_reason = NULL, decided_by = NULL,
                decided_at = NULL, row_version = row_version + 1, updated_at = now()
            WHERE tenant_id = @tenant AND workflow_instance_id = @instance
              AND requirement_code = @code AND state = 'Received'
            RETURNING evidence_requirement_id, document_id, row_version
            """, connection, transaction))
        {
            command.Parameters.AddWithValue("tenant", tenantId);
            command.Parameters.AddWithValue("instance", instanceId);
            command.Parameters.AddWithValue("code", requirementCode);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (await reader.ReadAsync(cancellationToken))
            {
                evidenceId = reader.GetGuid(0);
                documentId = reader.GetGuid(1);
                nextVersion = reader.GetInt64(2);
            }
        }
        if (evidenceId is not null)
        {
            await QueueUnifiedProjectionEventAsync(connection, transaction, tenantId,
                documentId!.Value, evidenceId.Value, nextVersion!.Value, cancellationToken);
            await InsertRuntimeAuditAsync(connection, transaction, tenantId, actorUserId,
                AuditAction.WorkflowEvidenceStateChanged, "WorkflowEvidenceRequirement",
                evidenceId.Value, documentId.Value, instanceId, node.NodeId,
                new Dictionary<string, string>
                {
                    ["previousState"] = "Received", ["newState"] = "AutomatedChecks",
                    ["validationPolicyKey"] = node.Configuration.GetValueOrDefault("validationPolicyKey") ?? string.Empty
                }, cancellationToken);
        }
    }

    private async ValueTask<string?> CreateRuntimeExternalRequestAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid instanceId,
        WorkflowNodeDefinition node,
        string actorUserId,
        CancellationToken cancellationToken,
        WorkflowConfiguredExternalPayload? configuredPayload = null,
        Guid? configuredParticipantId = null)
    {
        if (WorkflowExternalRequestSetupPolicy.IsConfigured(node))
            return await CreateConfiguredExternalRequestAsync(connection, transaction, tenantId, instanceId, node, actorUserId, cancellationToken);
        Guid documentId;
        await using (var context = new NpgsqlCommand("""
            SELECT document_id FROM workflow_instances
            WHERE tenant_id = @tenant AND workflow_instance_id = @instance
              AND status = 'Running'
            FOR UPDATE
            """, connection, transaction))
        {
            context.Parameters.AddWithValue("tenant", tenantId);
            context.Parameters.AddWithValue("instance", instanceId);
            documentId = (Guid)(await context.ExecuteScalarAsync(cancellationToken)
                ?? throw new WorkflowRuntimeException("WorkflowInstanceUnavailable",
                    "The running workflow instance is unavailable."));
        }

        Guid? evidenceRequirementId = null;
        Guid? responsibleParticipantId = configuredParticipantId;
        string? participantRole = node.Configuration.GetValueOrDefault("participantRoleCode")?.Trim();
        var correctionRound = 0;
        var kind = node.NodeType == WorkflowNodeType.RequestCorrection ? "Correction"
            : node.NodeType == WorkflowNodeType.RequestSignature ? "Signature"
            : node.Configuration.GetValueOrDefault("requestKind")?.Trim() ?? "Information";
        if (kind is not ("Information" or "Evidence" or "Correction" or "Signature"))
            kind = "Information";
        if (node.NodeType == WorkflowNodeType.RequestCorrection || kind == "Evidence")
        {
            var requirementCode = node.Configuration.GetValueOrDefault("requirementCode")?.Trim()
                ?? throw new WorkflowRuntimeException("WorkflowEvidenceRequirementCodeMissing",
                    $"Node '{node.Name}' requires an evidence requirement code.");
            await using var evidence = new NpgsqlCommand("""
                SELECT evidence_requirement_id, responsible_participant_id,
                       responsible_role_code
                FROM workflow_evidence_requirements
                WHERE tenant_id = @tenant AND workflow_instance_id = @instance
                  AND requirement_code = @code
                FOR UPDATE
                """, connection, transaction);
            evidence.Parameters.AddWithValue("tenant", tenantId);
            evidence.Parameters.AddWithValue("instance", instanceId);
            evidence.Parameters.AddWithValue("code", requirementCode);
            await using var reader = await evidence.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
                throw new WorkflowRuntimeException("WorkflowEvidenceRequirementUnavailable",
                    $"Evidence requirement '{requirementCode}' is unavailable for correction.");
            evidenceRequirementId = reader.GetGuid(0);
            responsibleParticipantId = reader.IsDBNull(1) ? null : reader.GetGuid(1);
            participantRole ??= reader.IsDBNull(2) ? null : reader.GetString(2);
            await reader.DisposeAsync();

            if (node.NodeType == WorkflowNodeType.RequestCorrection)
            {
                await using var round = new NpgsqlCommand("""
                    SELECT COALESCE(max(correction_round), 0) + 1
                    FROM workflow_external_requests
                    WHERE tenant_id = @tenant AND workflow_instance_id = @instance
                      AND evidence_requirement_id = @evidence AND request_kind = 'Correction'
                    """, connection, transaction);
                round.Parameters.AddWithValue("tenant", tenantId);
                round.Parameters.AddWithValue("instance", instanceId);
                round.Parameters.AddWithValue("evidence", evidenceRequirementId.Value);
                correctionRound = Convert.ToInt32(await round.ExecuteScalarAsync(cancellationToken));
            }
        }

        var maximumCorrections = ConfiguredInt(node, "maximumCorrectionRounds",
            node.NodeType == WorkflowNodeType.RequestCorrection ? 1 : 0, 0, 10);
        if (correctionRound > maximumCorrections)
        {
            await InsertRuntimeAuditAsync(connection, transaction, tenantId, actorUserId,
                AuditAction.WorkflowEvidenceCorrectionLimitReached,
                "WorkflowEvidenceRequirement", evidenceRequirementId ?? node.NodeId,
                documentId, instanceId, node.NodeId,
                new Dictionary<string, string>
                {
                    ["attemptedCorrectionRound"] = correctionRound.ToString(),
                    ["maximumCorrectionRounds"] = maximumCorrections.ToString()
                }, cancellationToken);
            return "CorrectionLimitReached";
        }

        Guid participantId;
        string channel;
        await using (var participant = new NpgsqlCommand("""
            SELECT participant_id, preferred_channel
            FROM workflow_document_participants
            WHERE tenant_id = @tenant AND document_id = @document AND is_active
              AND (@participant IS NULL OR participant_id = @participant)
              AND (@participant IS NOT NULL OR lower(role_code) = lower(@role))
            ORDER BY CASE verification_status WHEN 'Verified' THEN 0 ELSE 1 END,
                     updated_at DESC, participant_id
            LIMIT 1
            FOR SHARE
            """, connection, transaction))
        {
            participant.Parameters.AddWithValue("tenant", tenantId);
            participant.Parameters.AddWithValue("document", documentId);
            participant.Parameters.Add("participant", NpgsqlDbType.Uuid).Value =
                (object?)responsibleParticipantId ?? DBNull.Value;
            participant.Parameters.Add("role", NpgsqlDbType.Text).Value =
                (object?)participantRole ?? DBNull.Value;
            await using var reader = await participant.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
                throw new WorkflowRuntimeException("WorkflowParticipantUnavailable",
                    $"No active participant could be resolved for node '{node.Name}'.");
            participantId = reader.GetGuid(0);
            channel = node.Configuration.GetValueOrDefault("channel")?.Trim()
                ?? reader.GetString(1);
        }
        if (channel is not ("Email" or "Sms"))
            throw new WorkflowRuntimeException("WorkflowExternalChannelUnavailable",
                $"Participant delivery for node '{node.Name}' must use verified email or SMS.");

        var maximumReminders = ConfiguredInt(node, "maximumReminders", 0, 0, 20);
        var now = DateTimeOffset.UtcNow;
        if (!TryConfiguredDuration(node.Configuration.GetValueOrDefault("capabilityLifetime"), out var lifetime))
            lifetime = TimeSpan.FromDays(7);
        if (lifetime < TimeSpan.FromMinutes(5) || lifetime > TimeSpan.FromDays(90))
            throw new WorkflowRuntimeException("WorkflowExternalLifetimeInvalid",
                "External request capability lifetime must be between five minutes and ninety days.");
        var expiresAt = now.Add(lifetime);
        DateTimeOffset? dueAt = null;
        if (!string.IsNullOrWhiteSpace(node.Configuration.GetValueOrDefault("dueDuration")))
        {
            if (!TryConfiguredDuration(node.Configuration.GetValueOrDefault("dueDuration"), out var dueDuration)
                || dueDuration <= TimeSpan.Zero || dueDuration > lifetime)
                throw new WorkflowRuntimeException("WorkflowExternalDueInvalid",
                    "External request due duration must be positive and no longer than its capability lifetime.");
            dueAt = now.Add(dueDuration);
        }
        int? reminderIntervalSeconds = null;
        DateTimeOffset? nextReminderAt = null;
        if (maximumReminders > 0)
        {
            if (!TryConfiguredDuration(node.Configuration.GetValueOrDefault("reminderInterval"), out var interval))
                interval = TimeSpan.FromDays(2);
            if (interval < TimeSpan.FromMinutes(1) || interval >= lifetime)
                throw new WorkflowRuntimeException("WorkflowExternalReminderInvalid",
                    "External request reminder interval must be at least one minute and shorter than its lifetime.");
            reminderIntervalSeconds = Math.Clamp((int)Math.Ceiling(interval.TotalSeconds), 60, 2_592_000);
            nextReminderAt = now.AddSeconds(reminderIntervalSeconds.Value);
        }

        var requestId = Guid.NewGuid();
        var capability = WorkflowExternalCapability.Create();
        var allowedAction = node.Configuration.GetValueOrDefault("allowedAction")?.Trim()
            ?? (kind == "Evidence" ? "UploadEvidence" : kind == "Signature"
                ? "ReviewSignature" : node.NodeType == WorkflowNodeType.RequestCorrection
                    ? "SubmitCorrection" : "ProvideInformation");
        var templateKey = node.Configuration.GetValueOrDefault("requestTemplateKey")?.Trim()
            ?? node.Configuration.GetValueOrDefault("correctionTemplateKey")?.Trim()
            ?? node.Configuration.GetValueOrDefault("signatureTemplateKey")?.Trim()
            ?? node.NodeKey;
        IReadOnlyList<WorkflowExternalInformationFieldDefinition> informationFields = [];
        if (kind == "Information" && configuredPayload is null && !WorkflowExternalInformationSchema.TryParse(
                node.Configuration.GetValueOrDefault("informationFieldsJson"),
                out informationFields, out _))
            throw new WorkflowRuntimeException("WorkflowExternalInformationSchemaInvalid",
                $"Node '{node.Name}' requires a valid bounded information-field schema.");
        var payload = configuredPayload is not null ? JsonSerializer.Serialize(configuredPayload, JsonOptions) : JsonSerializer.Serialize(new
        {
            templateKey,
            minimumData = true,
            informationFields
        }, JsonOptions);
        var idempotency = configuredPayload is null ? $"runtime:{instanceId:N}:{node.NodeId:N}:{correctionRound}"
            : $"runtime:{instanceId:N}:{node.NodeId:N}:iteration:{configuredPayload.Iteration}";
        int inserted;
        await using (var insert = new NpgsqlCommand("""
            INSERT INTO workflow_external_requests (
                external_request_id, tenant_id, document_id, workflow_instance_id, node_id,
                participant_id, evidence_requirement_id, request_kind, channel,
                capability_hash, protected_capability, state, allowed_action,
                request_payload_json, idempotency_key, maximum_reminders,
                reminder_interval_seconds, maximum_correction_rounds, correction_round,
                due_at, expires_at, next_reminder_at)
            VALUES (@id, @tenant, @document, @instance, @node, @participant, @evidence,
                @kind, @channel, @hash, @protected, 'Queued', @action, @payload,
                @idempotency, @maximum_reminders, @reminder_interval,
                @maximum_corrections, @correction_round, @due, @expires, @next_reminder)
            ON CONFLICT (tenant_id, idempotency_key) DO NOTHING
            """, connection, transaction))
        {
            insert.Parameters.AddWithValue("id", requestId);
            insert.Parameters.AddWithValue("tenant", tenantId);
            insert.Parameters.AddWithValue("document", documentId);
            insert.Parameters.AddWithValue("instance", instanceId);
            insert.Parameters.AddWithValue("node", node.NodeId);
            insert.Parameters.AddWithValue("participant", participantId);
            insert.Parameters.Add("evidence", NpgsqlDbType.Uuid).Value =
                (object?)evidenceRequirementId ?? DBNull.Value;
            insert.Parameters.AddWithValue("kind", kind);
            insert.Parameters.AddWithValue("channel", channel);
            insert.Parameters.AddWithValue("hash", capability.Hash);
            insert.Parameters.AddWithValue("protected",
                capabilityProtector.Protect(tenantId, requestId, capability.Token));
            insert.Parameters.AddWithValue("action", allowedAction);
            insert.Parameters.AddWithValue("payload", NpgsqlDbType.Jsonb, payload);
            insert.Parameters.AddWithValue("idempotency", idempotency);
            insert.Parameters.AddWithValue("maximum_reminders", maximumReminders);
            insert.Parameters.Add("reminder_interval", NpgsqlDbType.Integer).Value =
                (object?)reminderIntervalSeconds ?? DBNull.Value;
            insert.Parameters.AddWithValue("maximum_corrections", maximumCorrections);
            insert.Parameters.AddWithValue("correction_round", correctionRound);
            insert.Parameters.Add("due", NpgsqlDbType.TimestampTz).Value = (object?)dueAt ?? DBNull.Value;
            insert.Parameters.AddWithValue("expires", expiresAt);
            insert.Parameters.Add("next_reminder", NpgsqlDbType.TimestampTz).Value =
                (object?)nextReminderAt ?? DBNull.Value;
            inserted = await insert.ExecuteNonQueryAsync(cancellationToken);
        }
        if (inserted == 0) return null;

        if (node.NodeType == WorkflowNodeType.RequestCorrection
            && evidenceRequirementId is { } correctionEvidenceId)
        {
            await using var supersede = new NpgsqlCommand("""
                UPDATE workflow_evidence_files
                SET review_state = 'Superseded',
                    review_reason = COALESCE(review_reason, 'Superseded by correction request'),
                    reviewed_by = @actor, reviewed_at = now()
                WHERE tenant_id = @tenant AND evidence_requirement_id = @evidence
                  AND review_state <> 'Superseded'
                """, connection, transaction);
            supersede.Parameters.AddWithValue("actor", actorUserId);
            supersede.Parameters.AddWithValue("tenant", tenantId);
            supersede.Parameters.AddWithValue("evidence", correctionEvidenceId);
            await supersede.ExecuteNonQueryAsync(cancellationToken);
        }

        await using (var delivery = new NpgsqlCommand("""
            INSERT INTO workflow_communication_deliveries (
                communication_delivery_id, tenant_id, document_id, workflow_instance_id,
                external_request_id, participant_id, channel, provider_key, template_key,
                idempotency_key, state)
            VALUES (@id, @tenant, @document, @instance, @request, @participant, @channel,
                'participant-preference', @template, @idempotency, 'Queued')
            """, connection, transaction))
        {
            delivery.Parameters.AddWithValue("id", Guid.NewGuid());
            delivery.Parameters.AddWithValue("tenant", tenantId);
            delivery.Parameters.AddWithValue("document", documentId);
            delivery.Parameters.AddWithValue("instance", instanceId);
            delivery.Parameters.AddWithValue("request", requestId);
            delivery.Parameters.AddWithValue("participant", participantId);
            delivery.Parameters.AddWithValue("channel", channel);
            delivery.Parameters.AddWithValue("template", templateKey);
            delivery.Parameters.AddWithValue("idempotency", $"external:{requestId:N}:initial");
            await delivery.ExecuteNonQueryAsync(cancellationToken);
        }
        if (evidenceRequirementId is { } evidenceId)
        {
            await using var evidenceState = new NpgsqlCommand("""
                UPDATE workflow_evidence_requirements
                SET responsible_participant_id = COALESCE(responsible_participant_id, @participant),
                    state = @state, updated_at = now(), row_version = row_version + 1
                WHERE tenant_id = @tenant AND evidence_requirement_id = @evidence
                  AND state NOT IN ('Accepted', 'Waived', 'Superseded')
                """, connection, transaction);
            evidenceState.Parameters.AddWithValue("participant", participantId);
            evidenceState.Parameters.AddWithValue("state",
                node.NodeType == WorkflowNodeType.RequestCorrection ? "CorrectionRequested" : "Requested");
            evidenceState.Parameters.AddWithValue("tenant", tenantId);
            evidenceState.Parameters.AddWithValue("evidence", evidenceId);
            await evidenceState.ExecuteNonQueryAsync(cancellationToken);
        }
        await QueueWorkflowProjectionEventAsync(connection, transaction, tenantId, documentId,
            "ExternalRequestChanged", requestId, 1, cancellationToken);
        await InsertRuntimeAuditAsync(connection, transaction, tenantId, actorUserId,
            AuditAction.WorkflowExternalRequestCreated, "WorkflowExternalRequest", requestId,
            documentId, instanceId, node.NodeId,
            new Dictionary<string, string>
            {
                ["requestKind"] = kind,
                ["channel"] = channel,
                ["correctionRound"] = correctionRound.ToString()
            }, cancellationToken);
        return null;
    }

    private static async ValueTask ScheduleExternalRequestGateAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid instanceId,
        WorkflowNodeDefinition node,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            INSERT INTO workflow_scheduled_actions (
                scheduled_action_id, tenant_id, workflow_instance_id, node_id,
                node_name, action_type, due_at, iteration_number)
            VALUES (@id, @tenant, @instance, @node, @name, 'ExternalRequestGate',
                    now() + interval '30 seconds',
                    (SELECT current_iteration FROM workflow_instances
                     WHERE tenant_id = @tenant AND workflow_instance_id = @instance))
            ON CONFLICT (workflow_instance_id, node_id, iteration_number)
            DO UPDATE SET status = 'Pending', due_at = EXCLUDED.due_at,
                available_at = now(), locked_by = NULL, locked_at = NULL,
                lease_expires_at = NULL, completed_at = NULL, last_error = NULL
            WHERE workflow_scheduled_actions.status <> 'Processing'
               OR workflow_scheduled_actions.lease_expires_at <= now()
            """, connection, transaction);
        command.Parameters.AddWithValue("id", Guid.NewGuid());
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("instance", instanceId);
        command.Parameters.AddWithValue("node", node.NodeId);
        command.Parameters.AddWithValue("name", node.Name);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async ValueTask<string?> ReadEvidenceValidationOutcomeAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid instanceId,
        WorkflowNodeDefinition node,
        CancellationToken cancellationToken)
    {
        var requirementCode = node.Configuration.GetValueOrDefault("requirementCode")?.Trim()
            ?? throw new WorkflowRuntimeException("WorkflowEvidenceRequirementCodeMissing",
                $"Node '{node.Name}' requires an evidence requirement code.");
        await using var command = new NpgsqlCommand("""
            SELECT state FROM workflow_evidence_requirements
            WHERE tenant_id = @tenant AND workflow_instance_id = @instance
              AND requirement_code = @code
            FOR SHARE
            """, connection, transaction);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("instance", instanceId);
        command.Parameters.AddWithValue("code", requirementCode);
        var state = (string?)await command.ExecuteScalarAsync(cancellationToken)
            ?? throw new WorkflowRuntimeException("WorkflowEvidenceRequirementUnavailable",
                $"Node '{node.Name}' could not find evidence requirement '{requirementCode}'.");
        return state is "Accepted" or "Rejected" or "NeedsReview" or "Waived"
            or "Superseded" ? state : null;
    }

    private static async ValueTask<string?> ReadExternalRequestGateOutcomeAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid instanceId,
        WorkflowNodeDefinition node,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            SELECT state FROM workflow_external_requests
            WHERE tenant_id = @tenant AND workflow_instance_id = @instance AND node_id = @node
            ORDER BY correction_round DESC, created_at DESC LIMIT 1
            FOR SHARE
            """, connection, transaction);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("instance", instanceId);
        command.Parameters.AddWithValue("node", node.NodeId);
        var state = (string?)await command.ExecuteScalarAsync(cancellationToken);
        return state is "Completed" or "NoResponse" or "NeedsResolution" or "DeliveryFailed"
            or "Expired" or "Revoked" ? state : null;
    }

    private static async ValueTask<string?> ReadSignatureGateOutcomeAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid instanceId,
        WorkflowNodeDefinition node,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            SELECT status, signed_version_id
            FROM external_signature_envelopes
            WHERE tenant_id = @tenant AND workflow_instance_id = @instance
              AND workflow_node_id = @node
            FOR SHARE
            """, connection, transaction);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("instance", instanceId);
        command.Parameters.AddWithValue("node", node.NodeId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
            throw new WorkflowRuntimeException("WorkflowSignatureEnvelopeUnavailable",
                $"Node '{node.Name}' could not find its durable signature envelope.");
        var status = reader.GetString(0);
        var returned = !reader.IsDBNull(1);
        return status switch
        {
            "Completed" when returned => "Completed",
            "Declined" => "Declined",
            "Voided" => "Voided",
            "NeedsAttention" => "NeedsResolution",
            _ => null
        };
    }

    private static async ValueTask<string?> ReadIntegrationGateOutcomeAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid instanceId,
        WorkflowNodeDefinition node,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            SELECT status FROM workflow_integration_jobs
            WHERE tenant_id = @tenant AND workflow_instance_id = @instance
              AND node_id = @node AND iteration_number = CASE WHEN @per_iteration THEN
                (SELECT current_iteration FROM workflow_instances WHERE tenant_id=@tenant AND workflow_instance_id=@instance)
                ELSE 0 END FOR SHARE
            """, connection, transaction);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("instance", instanceId);
        command.Parameters.AddWithValue("node", node.NodeId);
        command.Parameters.AddWithValue("per_iteration", WorkflowIntegrationRepeatPolicy.Enabled(node));
        var status = (string?)await command.ExecuteScalarAsync(cancellationToken)
            ?? throw new WorkflowRuntimeException("WorkflowIntegrationJobUnavailable",
                $"Node '{node.Name}' could not find its durable integration job.");
        return status switch
        {
            "Succeeded" => "Succeeded",
            "NeedsResolution" or "DeadLettered" => "NeedsResolution",
            _ => null
        };
    }

    private static async ValueTask<string?> ReadGenerationGateOutcomeAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string tenantId,
        Guid instanceId, WorkflowNodeDefinition node, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            SELECT status FROM workflow_generation_jobs
            WHERE tenant_id = @tenant AND workflow_instance_id = @instance
              AND node_id = @node FOR SHARE
            """, connection, transaction);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("instance", instanceId);
        command.Parameters.AddWithValue("node", node.NodeId);
        var status = (string?)await command.ExecuteScalarAsync(cancellationToken)
            ?? throw new WorkflowRuntimeException("WorkflowGenerationJobUnavailable",
                $"Node '{node.Name}' could not find its durable generation job.");
        return status switch
        {
            "Succeeded" => "Succeeded",
            "NeedsResolution" => "NeedsResolution",
            _ => null
        };
    }

    private static async ValueTask RescheduleGateAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid actionId,
        string workerId,
        int expectedAttempt,
        CancellationToken cancellationToken)
    {
        await using var retry = new NpgsqlCommand("""
            UPDATE workflow_scheduled_actions
            SET status = 'Pending', due_at = now() + interval '30 seconds',
                available_at = now(), locked_by = NULL, locked_at = NULL,
                lease_expires_at = NULL, last_error = NULL
            WHERE tenant_id = @tenant AND scheduled_action_id = @id
              AND status = 'Processing'
              AND locked_by = @worker AND attempts = @attempt AND lease_expires_at >= now()
            """, connection, transaction);
        retry.Parameters.AddWithValue("tenant", tenantId);
        retry.Parameters.AddWithValue("id", actionId);
        retry.Parameters.AddWithValue("worker", workerId);
        retry.Parameters.AddWithValue("attempt", expectedAttempt);
        await retry.ExecuteNonQueryAsync(cancellationToken);
    }

    private static int ConfiguredInt(
        WorkflowNodeDefinition node, string key, int fallback, int minimum, int maximum)
    {
        var value = node.Configuration.GetValueOrDefault(key);
        if (string.IsNullOrWhiteSpace(value)) return fallback;
        if (!int.TryParse(value, out var parsed) || parsed < minimum || parsed > maximum)
            throw new WorkflowRuntimeException("WorkflowBoundedValueInvalid",
                $"Node '{node.Name}' has an invalid {key} value.");
        return parsed;
    }

    private static async ValueTask<bool> IsEvidenceGateSatisfiedAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid instanceId,
        WorkflowNodeDefinition node,
        CancellationToken cancellationToken)
    {
        var ruleJson = node.Configuration.GetValueOrDefault("gateRuleJson") ?? "{}";
        using var rule = JsonDocument.Parse(ruleJson);
        var root = rule.RootElement;
        var selectedCodes = root.TryGetProperty("requirementCodes", out var codeValues)
            ? codeValues.EnumerateArray().Select(item => item.GetString()!).ToHashSet(StringComparer.OrdinalIgnoreCase)
            : null;
        var minimumAccepted = root.TryGetProperty("minimumAccepted", out var minimumValue)
            ? minimumValue.GetInt32() : (int?)null;
        var requireAll = !root.TryGetProperty("allRequiredAccepted", out var allValue)
            || allValue.ValueKind != JsonValueKind.False;

        await using var command = new NpgsqlCommand("""
            SELECT requirement_code, state
            FROM workflow_evidence_requirements
            WHERE tenant_id = @tenant AND workflow_instance_id = @instance
            """, connection, transaction);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("instance", instanceId);
        var states = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
            while (await reader.ReadAsync(cancellationToken)) states[reader.GetString(0)] = reader.GetString(1);
        if (selectedCodes is { Count: > 0 })
        {
            if (selectedCodes.Any(code => !states.ContainsKey(code))) return false;
            states = states.Where(item => selectedCodes.Contains(item.Key))
                .ToDictionary(item => item.Key, item => item.Value, StringComparer.OrdinalIgnoreCase);
        }
        if (states.Count == 0) return false;
        static bool Accepted(string state) => state is "Accepted" or "Waived" or "NotRequired";
        var accepted = states.Values.Count(Accepted);
        if (minimumAccepted is { } minimum && accepted < minimum) return false;
        return !requireAll || accepted == states.Count;
    }

    private static async ValueTask QueueUnifiedProjectionEventAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid documentId,
        Guid sourceId,
        long sourceVersion,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            INSERT INTO workflow_search_projection_events (
                projection_event_id, tenant_id, document_id, event_type,
                source_id, source_version, payload_json)
            VALUES (@id, @tenant, @document, 'EvidenceChanged', @source, @version, '{}'::jsonb)
            ON CONFLICT (tenant_id, event_type, source_id, source_version) DO NOTHING
            """, connection, transaction);
        command.Parameters.AddWithValue("id", Guid.NewGuid());
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("document", documentId);
        command.Parameters.AddWithValue("source", sourceId);
        command.Parameters.AddWithValue("version", sourceVersion);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async ValueTask QueueWorkflowProjectionEventAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid documentId,
        string eventType,
        Guid sourceId,
        long sourceVersion,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            INSERT INTO workflow_search_projection_events (
                projection_event_id, tenant_id, document_id, event_type,
                source_id, source_version, payload_json)
            VALUES (@id, @tenant, @document, @event_type, @source, @version, '{}'::jsonb)
            ON CONFLICT (tenant_id, event_type, source_id, source_version) DO NOTHING
            """, connection, transaction);
        command.Parameters.AddWithValue("id", Guid.NewGuid());
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("document", documentId);
        command.Parameters.AddWithValue("event_type", eventType);
        command.Parameters.AddWithValue("source", sourceId);
        command.Parameters.AddWithValue("version", sourceVersion);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async ValueTask InsertRuntimeAuditAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        string actor,
        string action,
        string entityType,
        Guid entityId,
        Guid documentId,
        Guid workflowInstanceId,
        Guid nodeId,
        IReadOnlyDictionary<string, string> details,
        CancellationToken cancellationToken)
    {
        var metadata = new Dictionary<string, string>(details)
        {
            ["documentId"] = documentId.ToString(),
            ["workflowInstanceId"] = workflowInstanceId.ToString(),
            ["nodeId"] = nodeId.ToString()
        };
        await InsertAuditAsync(connection, transaction, tenantId, actor, action,
            entityType, entityId.ToString(), metadata, cancellationToken);
    }

    private static async ValueTask InsertAuditAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        string actor,
        string action,
        string entityType,
        string? entityId,
        IReadOnlyDictionary<string, string> metadata,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            INSERT INTO audit_events (audit_event_id, tenant_id, user_id, action,
                entity_type, entity_id, succeeded, metadata_json, occurred_at)
            VALUES (@id, @tenant, @actor, @action, @entity_type, @entity_id,
                true, @metadata, now())
            """, connection, transaction);
        command.Parameters.AddWithValue("id", Guid.NewGuid());
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("actor", actor);
        command.Parameters.AddWithValue("action", action);
        command.Parameters.AddWithValue("entity_type", entityType);
        command.Parameters.AddWithValue("entity_id", NpgsqlDbType.Text, (object?)entityId ?? DBNull.Value);
        command.Parameters.AddWithValue("metadata", NpgsqlDbType.Jsonb,
            JsonSerializer.Serialize(metadata, JsonOptions));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static string JsonObjectOrEmpty(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "{}";
        using var document = JsonDocument.Parse(value);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            throw new WorkflowRuntimeException("WorkflowConfigurationJsonInvalid",
                "Advanced Workflow policy configuration must be a JSON object.");
        return document.RootElement.GetRawText();
    }

    private static IReadOnlyDictionary<string, string> ParseParticipantMappings(
        string? value, string nodeName)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new WorkflowRuntimeException("WorkflowParticipantMappingMissing",
                $"Node '{nodeName}' requires a governed participant mapping.");
        try
        {
            using var document = JsonDocument.Parse(value);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                throw new JsonException();
            var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "displayName", "organizationName", "preferredChannel", "languageCode",
                "timeZoneId", "verificationStatus", "consentStatus"
            };
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (!allowed.Contains(property.Name) || property.Value.ValueKind != JsonValueKind.String
                    || string.IsNullOrWhiteSpace(property.Value.GetString()) || result.Count >= 20)
                    throw new JsonException();
                var expression = property.Value.GetString()!.Trim();
                if (!(expression.StartsWith("metadata.", StringComparison.OrdinalIgnoreCase)
                      || expression.StartsWith("document.", StringComparison.OrdinalIgnoreCase)
                      || expression.StartsWith("workflow.", StringComparison.OrdinalIgnoreCase)
                      || expression.StartsWith("literal:", StringComparison.OrdinalIgnoreCase)))
                    throw new JsonException();
                result[property.Name] = expression;
            }
            if (result.Count == 0) throw new JsonException();
            return result;
        }
        catch (JsonException)
        {
            throw new WorkflowRuntimeException("WorkflowParticipantMappingInvalid",
                $"Node '{nodeName}' contains an invalid participant mapping.");
        }
    }

    private static string? ResolveParticipantMappingValue(
        string expression, IReadOnlyDictionary<string, string?> context)
    {
        if (expression.StartsWith("literal:", StringComparison.OrdinalIgnoreCase))
            return expression[8..].Trim();
        return context.GetValueOrDefault(expression);
    }

    private static string? NullIfBlank(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static bool TryDuration(string? value, out TimeSpan duration)
    {
        try
        {
            duration = XmlConvert.ToTimeSpan(string.IsNullOrWhiteSpace(value) ? "PT24H" : value);
            return duration >= TimeSpan.Zero;
        }
        catch (FormatException)
        {
            duration = default;
            return false;
        }
    }

    private static async ValueTask EnqueueNotificationAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid instanceId,
        WorkflowNodeDefinition node,
        CancellationToken cancellationToken)
    {
        var template = node.Configuration.GetValueOrDefault("template")?.Trim();
        if (string.IsNullOrWhiteSpace(template)) template = "workflow-notification";
        await using var command = new NpgsqlCommand("""
            INSERT INTO workflow_notification_outbox (
                notification_id, tenant_id, workflow_instance_id, node_id, template_key, payload_json, iteration_number)
            SELECT @id, @tenant, @instance, @node, @template,
                   jsonb_build_object(
                       'workflowInstanceId', i.workflow_instance_id,
                       'documentId', i.document_id,
                       'documentName', i.document_name,
                       'workflowName', i.workflow_name,
                       'nodeName', @node_name,
                       'recipient', @recipient), i.current_iteration
            FROM workflow_instances i
            WHERE i.tenant_id = @tenant AND i.workflow_instance_id = @instance
            ON CONFLICT (workflow_instance_id, node_id, template_key, iteration_number) DO NOTHING
            """, connection, transaction);
        command.Parameters.AddWithValue("id", Guid.NewGuid());
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("instance", instanceId);
        command.Parameters.AddWithValue("node", node.NodeId);
        command.Parameters.AddWithValue("template", template);
        command.Parameters.AddWithValue("node_name", node.Name);
        command.Parameters.AddWithValue("recipient", node.Configuration.GetValueOrDefault("recipient")?.Trim() ?? "initiator");
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async ValueTask EnqueuePriorParticipantNotificationAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid instanceId,
        WorkflowNodeDefinition node,
        int iterationNumber,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            INSERT INTO workflow_notification_outbox (
                notification_id, tenant_id, workflow_instance_id, node_id, template_key,
                payload_json, iteration_number)
            SELECT @id, i.tenant_id, i.workflow_instance_id, @node,
                   'workflow-changes-resubmitted',
                   jsonb_build_object(
                       'workflowInstanceId', i.workflow_instance_id,
                       'documentId', i.document_id,
                       'documentName', i.document_name,
                       'workflowName', i.workflow_name,
                       'nodeName', @node_name,
                       'recipient', 'prior-participants'),
                   @iteration
            FROM workflow_instances i
            WHERE i.tenant_id = @tenant AND i.workflow_instance_id = @instance
            ON CONFLICT (workflow_instance_id, node_id, template_key, iteration_number) DO NOTHING
            """, connection, transaction);
        command.Parameters.AddWithValue("id", Guid.NewGuid());
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("instance", instanceId);
        command.Parameters.AddWithValue("node", node.NodeId);
        command.Parameters.AddWithValue("node_name", node.Name);
        command.Parameters.AddWithValue("iteration", iterationNumber);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async ValueTask EnqueuePreviousParticipantNotificationAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid instanceId,
        Guid nodeId,
        string nodeName,
        int iterationNumber,
        string actorUserId,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            INSERT INTO workflow_notification_outbox (
                notification_id, tenant_id, workflow_instance_id, node_id, template_key,
                payload_json, iteration_number)
            SELECT @id, i.tenant_id, i.workflow_instance_id, @node,
                   'workflow-previous-participant-update',
                   jsonb_build_object(
                       'workflowInstanceId', i.workflow_instance_id,
                       'documentId', i.document_id,
                       'documentName', i.document_name,
                       'workflowName', i.workflow_name,
                       'nodeName', @node_name,
                       'recipient', 'previous-participants',
                       'excludedUser', @actor),
                   @iteration
            FROM workflow_instances i
            WHERE i.tenant_id = @tenant AND i.workflow_instance_id = @instance
            ON CONFLICT (workflow_instance_id, node_id, template_key, iteration_number) DO NOTHING
            """, connection, transaction);
        command.Parameters.AddWithValue("id", Guid.NewGuid());
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("instance", instanceId);
        command.Parameters.AddWithValue("node", nodeId);
        command.Parameters.AddWithValue("node_name", nodeName);
        command.Parameters.AddWithValue("actor", actorUserId);
        command.Parameters.AddWithValue("iteration", iterationNumber);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private async ValueTask<bool> SetCurrentNodeAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid instanceId,
        WorkflowNodeDefinition node,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            UPDATE workflow_instances
            SET current_node_id = @node, current_node_name = @name,
                current_stage_key = @stage_key, current_stage_name = @name,
                updated_at = now(), row_version = row_version + 1
            WHERE tenant_id = @tenant AND workflow_instance_id = @instance
              AND status = 'Running'
            """, connection, transaction);
        command.Parameters.AddWithValue("node", node.NodeId);
        command.Parameters.AddWithValue("name", node.Name);
        command.Parameters.AddWithValue("stage_key", StageKey(node));
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("instance", instanceId);
        await command.ExecuteNonQueryAsync(cancellationToken);

        var defaults = WorkflowStageFieldPolicyParser.Parse(
                node.Configuration.GetValueOrDefault("fieldPoliciesJson"))
            .Where(policy => !string.IsNullOrWhiteSpace(policy.DefaultValue))
            .ToDictionary(policy => policy.FieldKey, policy => policy.DefaultValue!,
                StringComparer.OrdinalIgnoreCase);
        if (defaults.Count == 0) return false;
        var mutation = await ApplyMetadataValuesAsync(connection, transaction, tenantId,
            instanceId, defaults, cancellationToken, onlyWhenMissing: true);
        if (mutation.After.Count == 0) return false;
        var metadata = new Dictionary<string, string>
        {
            ["fieldKeys"] = string.Join(',', mutation.After.Keys),
            ["fieldCount"] = mutation.After.Count.ToString(),
            ["stage"] = node.Name
        };
        await InsertRuntimeAuditAsync(connection, transaction, tenantId, "WorkflowRuntime",
            AuditAction.DocumentMetadataChanged, "Document", mutation.DocumentId,
            mutation.DocumentId, instanceId, node.NodeId, metadata, cancellationToken);
        return true;
    }

    private static string StageKey(WorkflowNodeDefinition node)
        => node.Configuration.GetValueOrDefault("stageKey")?.Trim() is { Length: > 0 } configured
            ? configured
            : node.NodeKey;

    private static async ValueTask InsertTransitionAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid instanceId,
        Guid? sourceNodeId,
        string? sourceNodeName,
        WorkflowNodeDefinition target,
        string kind,
        string? outcome,
        string? condition,
        string? actor,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            INSERT INTO workflow_transition_history (
                transition_id, tenant_id, workflow_instance_id, sequence_number,
                source_node_id, source_node_name, target_node_id, target_node_name,
                transition_kind, outcome, condition_expression, actor_user_id, iteration_number)
            SELECT @id, @tenant, @instance,
                   COALESCE(MAX(sequence_number), 0) + 1,
                   @source, @source_name, @target, @target_name,
                   @kind, @outcome, @condition, @actor,
                   (SELECT current_iteration FROM workflow_instances WHERE tenant_id = @tenant AND workflow_instance_id = @instance)
            FROM workflow_transition_history
            WHERE tenant_id = @tenant AND workflow_instance_id = @instance
            """, connection, transaction);
        command.Parameters.AddWithValue("id", Guid.NewGuid());
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("instance", instanceId);
        command.Parameters.AddWithValue("source", NpgsqlDbType.Uuid, (object?)sourceNodeId ?? DBNull.Value);
        command.Parameters.AddWithValue("source_name", NpgsqlDbType.Text, (object?)sourceNodeName ?? DBNull.Value);
        command.Parameters.AddWithValue("target", target.NodeId);
        command.Parameters.AddWithValue("target_name", target.Name);
        command.Parameters.AddWithValue("kind", kind);
        command.Parameters.AddWithValue("outcome", NpgsqlDbType.Text, (object?)outcome ?? DBNull.Value);
        command.Parameters.AddWithValue("condition", NpgsqlDbType.Text, (object?)condition ?? DBNull.Value);
        command.Parameters.AddWithValue("actor", NpgsqlDbType.Text, (object?)actor ?? DBNull.Value);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static bool CanAct(WorkflowWorkItem task, CompleteWorkflowWorkItemCommand actor)
        => CanAct(task, actor.ActorUserId, actor.ActorCanonicalUserId, actor.ActorRoles);

    private static async ValueTask ReleaseWorkflowEditLeasesAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid workflowInstanceId,
        string reason,
        CancellationToken cancellationToken,
        Guid? workflowWorkItemId = null)
    {
        await using var command = new NpgsqlCommand("""
            UPDATE document_edit_leases
            SET released_at = now(), release_reason = @reason
            WHERE tenant_id = @tenant
              AND workflow_instance_id = @instance
              AND released_at IS NULL
              AND (@work_item IS NULL OR workflow_work_item_id = @work_item)
            """, connection, transaction);
        command.Parameters.AddWithValue("reason", reason);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("instance", workflowInstanceId);
        command.Parameters.AddWithValue("work_item", NpgsqlDbType.Uuid,
            (object?)workflowWorkItemId ?? DBNull.Value);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static bool CanAct(
        WorkflowWorkItem task,
        string actorUserId,
        Guid? actorCanonicalUserId,
        IReadOnlySet<string> actorRoles)
        => task.AssignedUserId is not null
            ? string.Equals(task.AssignedUserId, actorUserId, StringComparison.OrdinalIgnoreCase)
              || (actorCanonicalUserId is Guid canonical
                  && string.Equals(task.AssignedUserId, canonical.ToString(), StringComparison.OrdinalIgnoreCase))
            : task.AssignedRole is not null
              && actorRoles.Contains(task.AssignedRole, StringComparer.OrdinalIgnoreCase);

    private static async ValueTask<WorkflowWorkItem?> LockWorkItemAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid workItemId,
        CancellationToken cancellationToken)
    {
        // Use the same instance-before-task lock order as timeout/cancellation routing.
        await using (var instanceLock = new NpgsqlCommand("""
            SELECT i.workflow_instance_id FROM workflow_instances i
            JOIN workflow_work_items w ON w.tenant_id=i.tenant_id AND w.workflow_instance_id=i.workflow_instance_id
            WHERE w.tenant_id=@tenant AND w.work_item_id=@task FOR UPDATE OF i
            """, connection, transaction))
        {
            instanceLock.Parameters.AddWithValue("tenant",tenantId);instanceLock.Parameters.AddWithValue("task",workItemId);
            await instanceLock.ExecuteScalarAsync(cancellationToken);
        }
        await using var command = new NpgsqlCommand("""
            SELECT wi.work_item_id, wi.workflow_instance_id, wi.document_id, i.document_name,
                   wi.room_id, i.workflow_name, wi.node_id, wi.node_name, wi.node_type,
                   wi.assigned_user_id, wi.assigned_role, wi.status, wi.created_at, wi.due_at,
                   wi.completed_at, wi.outcome, wi.comment, wi.row_version,
                   i.workflow_id, i.workflow_version_number, wi.queue_state,
                   wi.opened_at, wi.review_marked_at, wi.signature_requirement,
                   wi.required_signature_fields, wi.signature_required_outcomes,
                   wi.rejection_reason_requirement,
                   EXISTS (SELECT 1 FROM workflow_task_signature_evidence e WHERE e.tenant_id = wi.tenant_id AND e.work_item_id = wi.work_item_id),
                   (SELECT e.signed_at FROM workflow_task_signature_evidence e WHERE e.tenant_id = wi.tenant_id AND e.work_item_id = wi.work_item_id),
                   (SELECT e.signed_outcome FROM workflow_task_signature_evidence e WHERE e.tenant_id = wi.tenant_id AND e.work_item_id = wi.work_item_id),
                   wi.iteration_number, wi.work_item_purpose, wi.resume_node_id,
                   wi.request_changes_enabled, wi.request_changes_target, wi.request_changes_target_node_id,
                   wi.allowed_actions, wi.action_labels, wi.comment_visibility, wi.previous_participant_notifications,
                   wi.input_document_version_id, wi.completed_document_version_id,
                   (SELECT step->'configuration'->>'taskInstructions'
                    FROM workflow_versions definition
                    CROSS JOIN LATERAL jsonb_array_elements(definition.graph_json->'nodes') step
                    WHERE definition.workflow_id = i.workflow_id
                      AND definition.version_number = i.workflow_version_number
                      AND step->>'nodeId' = wi.node_id::text LIMIT 1) AS task_instructions
            FROM workflow_work_items wi
            JOIN workflow_instances i
              ON i.tenant_id = wi.tenant_id
             AND i.workflow_instance_id = wi.workflow_instance_id
            WHERE wi.tenant_id = @tenant AND wi.work_item_id = @id
            FOR UPDATE OF wi
            """, connection, transaction);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("id", workItemId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadWorkItem(reader) : null;
    }

    private async ValueTask<WorkflowWorkItem?> FindWorkItemAsync(
        string tenantId,
        Guid workItemId,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT wi.work_item_id, wi.workflow_instance_id, wi.document_id, i.document_name,
                   wi.room_id, i.workflow_name, wi.node_id, wi.node_name, wi.node_type,
                   wi.assigned_user_id, wi.assigned_role, wi.status, wi.created_at, wi.due_at,
                   wi.completed_at, wi.outcome, wi.comment, wi.row_version,
                   i.workflow_id, i.workflow_version_number, wi.queue_state,
                   wi.opened_at, wi.review_marked_at, wi.signature_requirement,
                   wi.required_signature_fields, wi.signature_required_outcomes,
                   wi.rejection_reason_requirement,
                   EXISTS (SELECT 1 FROM workflow_task_signature_evidence e WHERE e.tenant_id = wi.tenant_id AND e.work_item_id = wi.work_item_id),
                   (SELECT e.signed_at FROM workflow_task_signature_evidence e WHERE e.tenant_id = wi.tenant_id AND e.work_item_id = wi.work_item_id),
                   (SELECT e.signed_outcome FROM workflow_task_signature_evidence e WHERE e.tenant_id = wi.tenant_id AND e.work_item_id = wi.work_item_id),
                   wi.iteration_number, wi.work_item_purpose, wi.resume_node_id,
                   wi.request_changes_enabled, wi.request_changes_target, wi.request_changes_target_node_id,
                   wi.allowed_actions, wi.action_labels, wi.comment_visibility, wi.previous_participant_notifications,
                   wi.input_document_version_id, wi.completed_document_version_id,
                   (SELECT step->'configuration'->>'taskInstructions'
                    FROM workflow_versions definition
                    CROSS JOIN LATERAL jsonb_array_elements(definition.graph_json->'nodes') step
                    WHERE definition.workflow_id = i.workflow_id
                      AND definition.version_number = i.workflow_version_number
                      AND step->>'nodeId' = wi.node_id::text LIMIT 1) AS task_instructions
            FROM workflow_work_items wi
            JOIN workflow_instances i
              ON i.tenant_id = wi.tenant_id
             AND i.workflow_instance_id = wi.workflow_instance_id
            WHERE wi.tenant_id = @tenant AND wi.work_item_id = @id
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("id", workItemId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadWorkItem(reader) : null;
    }

    private static WorkflowWorkItem ReadWorkItem(NpgsqlDataReader reader)
        => new(
            reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetString(3),
            reader.GetGuid(4), reader.GetString(5), reader.GetGuid(6), reader.GetString(7),
            Enum.Parse<WorkflowNodeType>(reader.GetString(8)),
            reader.IsDBNull(9) ? null : reader.GetString(9),
            reader.IsDBNull(10) ? null : reader.GetString(10),
            Enum.Parse<WorkflowWorkItemStatus>(reader.GetString(11)),
            reader.GetFieldValue<DateTimeOffset>(12),
            reader.IsDBNull(13) ? null : reader.GetFieldValue<DateTimeOffset>(13),
            reader.IsDBNull(14) ? null : reader.GetFieldValue<DateTimeOffset>(14),
            reader.IsDBNull(15) ? null : reader.GetString(15),
            reader.IsDBNull(16) ? null : reader.GetString(16),
            reader.GetInt64(17), reader.GetGuid(18), reader.GetInt32(19),
            Enum.Parse<WorkflowTaskQueueState>(reader.GetString(20)),
            reader.IsDBNull(21) ? null : reader.GetFieldValue<DateTimeOffset>(21),
            reader.IsDBNull(22) ? null : reader.GetFieldValue<DateTimeOffset>(22),
            string.Equals(reader.GetString(23), "Required", StringComparison.Ordinal),
            reader.GetFieldValue<string[]>(24), reader.GetBoolean(27),
            reader.IsDBNull(28) ? null : reader.GetFieldValue<DateTimeOffset>(28),
            reader.GetFieldValue<string[]>(25),
            string.Equals(reader.GetString(26), "Required", StringComparison.Ordinal),
            reader.IsDBNull(29) ? null : reader.GetString(29),
            reader.GetInt32(30), reader.GetString(31),
            reader.IsDBNull(32) ? null : reader.GetGuid(32), reader.GetBoolean(33),
            reader.IsDBNull(34) ? null : reader.GetString(34),
            reader.IsDBNull(35) ? null : reader.GetGuid(35),
            reader.GetFieldValue<string[]>(36),
            JsonSerializer.Deserialize<Dictionary<string, string>>(reader.GetString(37), JsonOptions)
                ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
            reader.GetString(38), reader.GetString(39),
            reader.IsDBNull(40) ? null : reader.GetGuid(40),
            reader.IsDBNull(41) ? null : reader.GetGuid(41))
        { Instructions = reader.IsDBNull(42) ? null : reader.GetString(42) };

    private static WorkflowNotificationTemplate ReadNotificationTemplate(NpgsqlDataReader reader)
        => new(
            reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
            reader.GetString(4), reader.GetInt64(5), reader.GetFieldValue<DateTimeOffset>(6));

    private static async ValueTask<(WorkflowGraphDefinition Graph, WorkflowInstance Instance)> LoadRuntimeAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid instanceId,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            SELECT i.workflow_instance_id, i.tenant_id, i.room_id, i.document_id, i.document_name,
                   i.document_type_id, i.workflow_id, i.workflow_version_number, i.workflow_name,
                   i.status, i.current_node_id, i.current_node_name, i.row_version, i.started_by,
                   i.started_at, i.updated_at, i.completed_at, i.final_outcome,
                   i.current_iteration, v.graph_json
            FROM workflow_instances i
            JOIN workflows w
              ON w.tenant_id = i.tenant_id AND w.workflow_id = i.workflow_id
            JOIN workflow_versions v
              ON v.workflow_id = w.workflow_id
             AND v.version_number = i.workflow_version_number
            WHERE i.tenant_id = @tenant AND i.workflow_instance_id = @instance
            FOR UPDATE OF i
            """, connection, transaction);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("instance", instanceId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
            throw new WorkflowNotFoundException("The workflow instance was not found.");
        var instance = ReadInstance(reader);
        var graph = JsonSerializer.Deserialize<WorkflowGraphDefinition>(reader.GetString(19), JsonOptions)
            ?? throw new WorkflowRuntimeException("WorkflowGraphInvalid", "The workflow graph could not be read.");
        return (graph, instance);
    }

    private static async ValueTask<WorkflowInstance?> ReadInstanceAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        string tenantId,
        Guid documentId,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            SELECT workflow_instance_id, tenant_id, room_id, document_id, document_name,
                   document_type_id, workflow_id, workflow_version_number, workflow_name,
                   status, current_node_id, current_node_name, row_version, started_by,
                   started_at, updated_at, completed_at, final_outcome, current_iteration
            FROM workflow_instances
            WHERE tenant_id = @tenant AND document_id = @document
            """, connection, transaction);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("document", documentId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadInstance(reader) : null;
    }

    private async ValueTask<WorkflowInstance?> FindInstanceByIdAsync(
        string tenantId,
        Guid instanceId,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT workflow_instance_id, tenant_id, room_id, document_id, document_name,
                   document_type_id, workflow_id, workflow_version_number, workflow_name,
                   status, current_node_id, current_node_name, row_version, started_by,
                   started_at, updated_at, completed_at, final_outcome, current_iteration
            FROM workflow_instances
            WHERE tenant_id = @tenant AND workflow_instance_id = @instance
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("instance", instanceId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadInstance(reader) : null;
    }

    private static WorkflowInstance ReadInstance(NpgsqlDataReader reader)
        => new(
            reader.GetGuid(0), reader.GetString(1), reader.GetGuid(2), reader.GetGuid(3),
            reader.GetString(4), reader.GetGuid(5), reader.GetGuid(6), reader.GetInt32(7),
            reader.GetString(8), Enum.Parse<WorkflowInstanceStatus>(reader.GetString(9)),
            reader.IsDBNull(10) ? null : reader.GetGuid(10),
            reader.IsDBNull(11) ? null : reader.GetString(11),
            reader.GetInt64(12), reader.GetString(13),
            reader.GetFieldValue<DateTimeOffset>(14), reader.GetFieldValue<DateTimeOffset>(15),
            reader.IsDBNull(16) ? null : reader.GetFieldValue<DateTimeOffset>(16),
            reader.IsDBNull(17) ? null : reader.GetString(17), reader.GetInt32(18));

    private async ValueTask MarkScheduledActionFailedAsync(
        string tenantId,
        Guid actionId,
        string workerId,
        int expectedAttempt,
        string error,
        CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand("""
            UPDATE workflow_scheduled_actions
            SET status = 'Failed',
                available_at = now() + (LEAST(attempts, 6) * interval '1 minute'),
                last_error = left(@error, 2000), locked_by = NULL, locked_at = NULL,
                lease_expires_at = NULL
            WHERE tenant_id = @tenant AND scheduled_action_id = @id
              AND status = 'Processing' AND locked_by = @worker
              AND attempts = @attempt AND lease_expires_at >= now()
            """);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("id", actionId);
        command.Parameters.AddWithValue("worker", workerId);
        command.Parameters.AddWithValue("attempt", expectedAttempt);
        command.Parameters.AddWithValue("error", error);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private async ValueTask MarkNotificationFailedAsync(
        string tenantId, Guid notificationId, string workerId, int expectedAttempt, string error,
        CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand("""
            UPDATE workflow_notification_outbox
            SET status = 'Failed',
                available_at = now() + (LEAST(attempts, 6) * interval '1 minute'),
                last_error = left(@error, 2000), locked_by = NULL, locked_at = NULL,
                lease_expires_at = NULL
            WHERE tenant_id = @tenant AND notification_id = @id
              AND status = 'Processing' AND locked_by = @worker
              AND attempts = @attempt AND lease_expires_at >= now()
            """);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("id", notificationId);
        command.Parameters.AddWithValue("worker", workerId);
        command.Parameters.AddWithValue("attempt", expectedAttempt);
        command.Parameters.AddWithValue("error", error);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async ValueTask ExecuteAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string sql,
        string tenantId, Guid instanceId, long expectedRowVersion, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("instance", instanceId);
        command.Parameters.AddWithValue("expected", expectedRowVersion);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async ValueTask ExecuteInstanceAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string sql,
        string tenantId, Guid instanceId, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("instance", instanceId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async ValueTask InsertOperationAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string tenantId,
        Guid instanceId, Guid? workItemId, string operationType, object previousValue,
        object newValue, string? reason, string changedBy, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            INSERT INTO workflow_runtime_operation_history (
                operation_id, tenant_id, workflow_instance_id, work_item_id, operation_type,
                previous_value_json, new_value_json, reason, changed_by)
            VALUES (@id, @tenant, @instance, @work_item, @type, @previous, @new, @reason, @changed_by)
            """, connection, transaction);
        command.Parameters.AddWithValue("id", Guid.NewGuid());
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("instance", instanceId);
        command.Parameters.AddWithValue("work_item", NpgsqlDbType.Uuid, (object?)workItemId ?? DBNull.Value);
        command.Parameters.AddWithValue("type", operationType);
        command.Parameters.AddWithValue("previous", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(previousValue, JsonOptions));
        command.Parameters.AddWithValue("new", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(newValue, JsonOptions));
        command.Parameters.AddWithValue("reason", NpgsqlDbType.Text, (object?)reason?.Trim() ?? DBNull.Value);
        command.Parameters.AddWithValue("changed_by", changedBy);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async ValueTask CreateTaskNotificationAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid instanceId,
        Guid workItemId,
        string nodeName,
        WorkflowNodeType nodeType,
        string? recipientUserId,
        string eventType,
        string severity,
        DateTimeOffset? dueAt,
        bool isResubmission,
        CancellationToken cancellationToken)
    {
        await using var contextCommand = new NpgsqlCommand("""
            SELECT document_id, document_name, workflow_name, room_id, started_by
            FROM workflow_instances
            WHERE tenant_id = @tenant AND workflow_instance_id = @instance
            """, connection, transaction);
        contextCommand.Parameters.AddWithValue("tenant", tenantId);
        contextCommand.Parameters.AddWithValue("instance", instanceId);
        Guid documentId, roomId;
        string documentName, workflowName, startedBy;
        await using (var reader = await contextCommand.ExecuteReaderAsync(cancellationToken))
        {
            if (!await reader.ReadAsync(cancellationToken)) return;
            documentId = reader.GetGuid(0);
            documentName = reader.GetString(1);
            workflowName = reader.GetString(2);
            roomId = reader.GetGuid(3);
            startedBy = reader.GetString(4);
        }
        var recipient = recipientUserId ?? (isResubmission ? startedBy : null);
        if (string.IsNullOrWhiteSpace(recipient)) return;
        var title = isResubmission
            ? $"Changes requested for {documentName}"
            : nodeType == WorkflowNodeType.Approval
                ? $"{documentName} needs your approval"
                : $"{documentName} needs your attention";
        var due = dueAt is null ? string.Empty : $" · Due {dueAt.Value:MMM d, h:mm tt} UTC";
        await InsertUserNotificationAsync(
            connection, transaction, tenantId, recipient, roomId, eventType,
            "WorkflowWorkItem", workItemId.ToString(), severity, title,
            $"{nodeName} · {workflowName}{due}", $"/viewer/{documentId}?task={workItemId}",
            requiresAction: true, actorUserId: null,
            deduplicationKey: $"{eventType}:{workItemId}:{recipient}", cancellationToken);
    }

    private static async ValueTask CreateExistingTaskNotificationAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid workItemId,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            SELECT workflow_instance_id, node_name, node_type,
                   assigned_user_id, due_at, work_item_purpose
            FROM workflow_work_items WHERE tenant_id = @tenant AND work_item_id = @id
            """, connection, transaction);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("id", workItemId);
        string nodeName, nodeType, purpose;
        Guid instanceId;
        string? recipient;
        DateTimeOffset? dueAt;
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            if (!await reader.ReadAsync(cancellationToken)) return;
            instanceId = reader.GetGuid(0);
            nodeName = reader.GetString(1);
            nodeType = reader.GetString(2);
            recipient = reader.IsDBNull(3) ? null : reader.GetString(3);
            dueAt = reader.IsDBNull(4) ? null : reader.GetFieldValue<DateTimeOffset>(4);
            purpose = reader.GetString(5);
        }
        await CreateTaskNotificationAsync(
            connection, transaction, tenantId, instanceId, workItemId, nodeName,
            Enum.Parse<WorkflowNodeType>(nodeType), recipient,
            purpose == "Resubmission" ? "WorkflowChangesRequested" : "WorkflowTaskAssigned",
            "Attention", dueAt, purpose == "Resubmission", cancellationToken);
    }

    private static async ValueTask CreateWorkflowCompletedNotificationAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid instanceId,
        string finalOutcome,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            SELECT room_id, document_id, document_name, workflow_name, started_by
            FROM workflow_instances
            WHERE tenant_id = @tenant AND workflow_instance_id = @instance
            """, connection, transaction);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("instance", instanceId);
        Guid roomId, documentId;
        string documentName, workflowName, recipient;
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            if (!await reader.ReadAsync(cancellationToken)) return;
            roomId = reader.GetGuid(0);
            documentId = reader.GetGuid(1);
            documentName = reader.GetString(2);
            workflowName = reader.GetString(3);
            recipient = reader.GetString(4);
        }
        var cancelled = finalOutcome is "Cancelled" or "Terminated";
        var title = cancelled
            ? $"{documentName} workflow was {finalOutcome.ToLowerInvariant()}"
            : finalOutcome.Equals("Approved", StringComparison.OrdinalIgnoreCase)
                ? $"{documentName} was approved"
                : $"{documentName} workflow completed";
        var eventType = cancelled ? "WorkflowCancelled" : "WorkflowCompleted";
        await InsertUserNotificationAsync(
            connection, transaction, tenantId, recipient, roomId, eventType,
            "WorkflowInstance", instanceId.ToString(), cancelled ? "Attention" : "Info", title,
            $"{workflowName} · {finalOutcome}", $"/viewer/{documentId}",
            requiresAction: false, actorUserId: null,
            deduplicationKey: $"{eventType}:{instanceId}:{recipient}", cancellationToken);
    }

    private static async ValueTask CreateSlaNotificationsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid instanceId,
        Guid groupId,
        string nodeName,
        string actionType,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            SELECT wi.work_item_id, wi.assigned_user_id, wi.due_at,
                   i.room_id, i.document_id, i.document_name, i.workflow_name
            FROM workflow_work_items wi
            JOIN workflow_instances i ON i.tenant_id = wi.tenant_id
             AND i.workflow_instance_id = wi.workflow_instance_id
            WHERE wi.tenant_id = @tenant AND wi.workflow_instance_id = @instance
              AND wi.task_group_id = @group AND wi.status = 'Open'
              AND wi.assigned_user_id IS NOT NULL
            """, connection, transaction);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("instance", instanceId);
        command.Parameters.AddWithValue("group", groupId);
        var items = new List<(Guid WorkItemId, string Recipient, DateTimeOffset? DueAt, Guid RoomId, Guid DocumentId, string DocumentName, string WorkflowName)>();
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
                items.Add((reader.GetGuid(0), reader.GetString(1),
                    reader.IsDBNull(2) ? null : reader.GetFieldValue<DateTimeOffset>(2),
                    reader.GetGuid(3), reader.GetGuid(4), reader.GetString(5), reader.GetString(6)));
        }
        foreach (var item in items)
        {
            var overdue = actionType == "Escalation" || item.DueAt < DateTimeOffset.UtcNow;
            await InsertUserNotificationAsync(
                connection, transaction, tenantId, item.Recipient, item.RoomId,
                overdue ? "WorkflowTaskOverdue" : "WorkflowTaskDueSoon",
                "WorkflowWorkItem", item.WorkItemId.ToString(), overdue ? "Urgent" : "Attention",
                overdue ? $"{item.DocumentName} is overdue" : $"{item.DocumentName} is due soon",
                $"{nodeName} · {item.WorkflowName}", $"/viewer/{item.DocumentId}?task={item.WorkItemId}",
                requiresAction: true, actorUserId: null,
                deduplicationKey: $"WorkflowSla:{actionType}:{groupId}:{item.Recipient}", cancellationToken);
        }
    }

    private static async ValueTask InsertUserNotificationAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        string recipientUserId,
        Guid roomId,
        string eventType,
        string entityType,
        string entityId,
        string severity,
        string title,
        string message,
        string actionUrl,
        bool requiresAction,
        string? actorUserId,
        string deduplicationKey,
        CancellationToken cancellationToken)
    {
        await PostgreSqlUserNotificationPublisher.PublishAsync(
            connection, transaction, new(
                tenantId, recipientUserId, roomId, eventType, entityType, entityId,
                Enum.Parse<UserNotificationSeverity>(severity, true), title, message,
                actionUrl, requiresAction, deduplicationKey, actorUserId,
                new Dictionary<string, string> { ["actionUrl"] = actionUrl }),
            cancellationToken);
    }

    private static async ValueTask ResolveTaskNotificationAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid workItemId,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            UPDATE user_notifications n
            SET resolved_at = COALESCE(resolved_at, now()), read_at = COALESCE(read_at, now())
            FROM notification_events e
            WHERE n.event_id = e.event_id AND n.tenant_id = @tenant
              AND e.tenant_id = @tenant AND e.entity_type = 'WorkflowWorkItem'
              AND e.entity_id = @work_item
            """, connection, transaction);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("work_item", workItemId.ToString());
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async ValueTask ResolveTaskGroupNotificationsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid taskGroupId,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            UPDATE user_notifications n
            SET resolved_at = COALESCE(resolved_at, now()), read_at = COALESCE(read_at, now())
            FROM notification_events e
            WHERE n.event_id = e.event_id
              AND n.tenant_id = @tenant AND e.tenant_id = @tenant
              AND e.entity_type = 'WorkflowWorkItem'
              AND e.entity_id IN (
                  SELECT work_item_id::text FROM workflow_work_items
                  WHERE tenant_id = @tenant AND task_group_id = @group)
            """, connection, transaction);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("group", taskGroupId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async ValueTask ResolveWorkflowInstanceNotificationsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid instanceId,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            UPDATE user_notifications n
            SET resolved_at = COALESCE(resolved_at, now()), read_at = COALESCE(read_at, now())
            FROM notification_events e
            WHERE n.event_id = e.event_id AND n.tenant_id = @tenant
              AND e.tenant_id = @tenant AND e.entity_type = 'WorkflowWorkItem'
              AND e.entity_id IN (
                  SELECT work_item_id::text FROM workflow_work_items
                  WHERE tenant_id = @tenant AND workflow_instance_id = @instance)
            """, connection, transaction);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("instance", instanceId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private sealed record TaskGroupState(
        Guid TaskGroupId,
        string CompletionRule,
        int MinimumCompletions,
        string RejectionRule,
        int MinimumRejections,
        string Status);

    private sealed record TaskGroupCompletion(bool ShouldAdvance, string Outcome);
    private sealed record TaskParticipant(string? UserId, string? Role);
    private sealed record RuntimeQueueLease(Guid Id, string TenantId, int Attempt);
}
