using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Contentverse.Modules.Audit;
using Contentverse.Modules.Workflows;
using Npgsql;
using NpgsqlTypes;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed partial class PostgreSqlWorkflowRuntimeRepository
{
    private async ValueTask<Dictionary<Guid, WorkflowRequirementStatus>> SynchronizeRequirementsAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string tenantId, Guid instanceId,
        WorkflowGraphDefinition graph, Guid nodeId, string actor, CancellationToken ct)
    {
        if (graph.Requirements is null || graph.Requirements.Lists.Count == 0) return [];
        var runtime = await LoadRuntimeAsync(connection, transaction, tenantId, instanceId, ct);
        var stored = await ReadRequirementStatesAsync(connection, transaction, tenantId, instanceId, ct);
        var sources = await ReadRequirementSourcesAsync(connection, transaction, tenantId, runtime.Instance.DocumentId, ct);
        var result = new Dictionary<Guid, WorkflowRequirementStatus>();
        foreach (var item in graph.Requirements.Lists.SelectMany(list => list.Items))
        {
            var previous = stored.GetValueOrDefault(item.RequirementId) ?? new(item.RequirementId, WorkflowRequirementStatus.Missing, null, null, null, null, 0);
            var next = RefreshSource(item, previous, sources, runtime.Instance.DocumentTypeId);
            if (previous.Version == 0 || next != previous)
                await WriteRequirementStateAsync(connection, transaction, tenantId, runtime.Instance, nodeId, next, previous.Version == 0 ? "Initialized" : "SourceChanged", actor, ct);
            result[item.RequirementId] = next.Status;
        }
        return result;
    }

    private async ValueTask ValidateRequirementTaskCompletionAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        string tenantId, WorkflowWorkItem task, string outcome, string actor, CancellationToken ct)
    {
        var runtime = await LoadRuntimeAsync(connection, transaction, tenantId, task.WorkflowInstanceId, ct);
        if (runtime.Graph.Requirements is null || outcome is "Rejected" or "ChangesRequested") return;
        var states = await SynchronizeRequirementsAsync(connection, transaction, tenantId, task.WorkflowInstanceId, runtime.Graph, task.NodeId, actor, ct);
        foreach (var item in runtime.Graph.Requirements.Lists.SelectMany(list => list.Items).Where(item => item.Required))
        {
            var status = states.GetValueOrDefault(item.RequirementId);
            if (WorkflowRequirementPolicy.HasBinding(runtime.Graph, task.NodeId, item.RequirementId, WorkflowRequirementBindingPurpose.Fulfil)
                && item.Kind is not (WorkflowRequirementKind.InternalTask or WorkflowRequirementKind.Approval)
                && status is WorkflowRequirementStatus.Missing or WorkflowRequirementStatus.ChangesRequested)
                throw new WorkflowRuntimeException("RequirementSubmissionRequired", $"Supply '{item.Name}' before completing this task.");
            if (WorkflowRequirementPolicy.HasBinding(runtime.Graph, task.NodeId, item.RequirementId, WorkflowRequirementBindingPurpose.Review)
                && status == WorkflowRequirementStatus.AwaitingReview)
                throw new WorkflowRuntimeException("RequirementReviewRequired", $"Accept '{item.Name}' or request a correction before completing this review.");
        }
    }

    private async ValueTask RecordRequirementTaskOutcomeAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        string tenantId, WorkflowInstance instance, WorkflowGraphDefinition graph, WorkflowWorkItem task, string outcome, string actor, CancellationToken ct)
    {
        var items = graph.Requirements?.Lists.SelectMany(list => list.Items).Where(item =>
            item.Kind is WorkflowRequirementKind.InternalTask or WorkflowRequirementKind.Approval
            && WorkflowRequirementPolicy.HasBinding(graph, task.NodeId, item.RequirementId, WorkflowRequirementBindingPurpose.Fulfil)).ToArray() ?? [];
        if (items.Length == 0) return;
        var states = await ReadRequirementStatesAsync(connection, transaction, tenantId, instance.WorkflowInstanceId, ct);
        foreach (var item in items)
        {
            var old = states.GetValueOrDefault(item.RequirementId) ?? new(item.RequirementId, WorkflowRequirementStatus.Missing, null, null, null, null, 0);
            var next = old with { Status = outcome is "Approved" or "Completed" ? WorkflowRequirementStatus.Completed : WorkflowRequirementStatus.ChangesRequested };
            if (next != old) await WriteRequirementStateAsync(connection, transaction, tenantId, instance, task.NodeId, next, "TaskGroupOutcome", actor, ct);
        }
    }

    private sealed record RequirementState(Guid Id, WorkflowRequirementStatus Status, string? Fingerprint,
        string? Response, Guid? ContentId, string? Reason, long Version);
    private sealed record RequirementSources(long DocumentVersion, IReadOnlyDictionary<Guid, string> Fields,
        IReadOnlyDictionary<Guid, string> Files, Guid? PrimaryFile);

    public async ValueTask<IReadOnlyList<WorkflowRequirementProgress>> ListRequirementProgressAsync(
        string tenantId, Guid instanceId, Guid? activeTaskNodeId, CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var runtime = await LoadRuntimeAsync(connection, transaction, tenantId, instanceId, cancellationToken);
        if (runtime.Graph.Requirements is null) return [];
        var states = await ReadRequirementStatesAsync(connection, transaction, tenantId, instanceId, cancellationToken);
        var sources = await ReadRequirementSourcesAsync(connection, transaction, tenantId, runtime.Instance.DocumentId, cancellationToken);
        return runtime.Graph.Requirements.Lists.SelectMany(list => list.Items.Select(item =>
        {
            var stored = states.GetValueOrDefault(item.RequirementId) ?? new(item.RequirementId, WorkflowRequirementStatus.Missing, null, null, null, null, 0);
            var state = runtime.Instance.Status == WorkflowInstanceStatus.Running ? RefreshSource(item, stored, sources, runtime.Instance.DocumentTypeId) : stored;
            var submit = runtime.Instance.Status == WorkflowInstanceStatus.Running && activeTaskNodeId is Guid node
                && WorkflowRequirementPolicy.HasBinding(runtime.Graph, node, item.RequirementId, WorkflowRequirementBindingPurpose.Fulfil);
            var review = runtime.Instance.Status == WorkflowInstanceStatus.Running && activeTaskNodeId is Guid reviewer
                && WorkflowRequirementPolicy.HasBinding(runtime.Graph, reviewer, item.RequirementId, WorkflowRequirementBindingPurpose.Review);
            return new WorkflowRequirementProgress(item.RequirementId, list.ListId, list.Name, item.Name, item.Kind,
                item.Completion, item.Required, state.Status, stored.Version, item.Instructions,
                submit || review ? state.Reason : null, submit || review ? state.Response : null,
                submit && item.Kind is not (WorkflowRequirementKind.InternalTask or WorkflowRequirementKind.Approval), review, sources.DocumentVersion,
                submit || review ? state.ContentId : null);
        })).ToArray();
    }

    public async ValueTask UpdateRequirementAsync(UpdateWorkflowRequirementCommand value, CancellationToken cancellationToken = default)
    {
        if (value.ResponseText?.Length > 4000 || value.Reason?.Length > 2000)
            throw new WorkflowRuntimeException("RequirementTextTooLong", "Keep responses within 4,000 characters and correction instructions within 2,000 characters.");
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await LockTaskGroupForWorkItemAsync(connection, transaction, value.TenantId, value.WorkItemId, cancellationToken);
        var task = await LockWorkItemAsync(connection, transaction, value.TenantId, value.WorkItemId, cancellationToken)
            ?? throw new WorkflowNotFoundException("The workflow task was not found.");
        if (task.Status != WorkflowWorkItemStatus.Open || task.RowVersion != value.ExpectedTaskRowVersion)
            throw new WorkflowConcurrencyException("The task changed. Refresh before updating its requirements.");
        if (!CanAct(task, new(value.TenantId, value.WorkItemId, value.ActorUserId, value.ActorCanonicalUserId, value.ActorRoles, "Completed", null, value.ExpectedTaskRowVersion)))
            throw new WorkflowTaskAccessException("This task is assigned to another user or group.");
        var runtime = await LoadRuntimeAsync(connection, transaction, value.TenantId, task.WorkflowInstanceId, cancellationToken);
        if (runtime.Instance.Status != WorkflowInstanceStatus.Running)
            throw new WorkflowConcurrencyException("This workflow is no longer running.");
        var item = runtime.Graph.Requirements?.Lists.SelectMany(list => list.Items).SingleOrDefault(item => item.RequirementId == value.RequirementId)
            ?? throw new WorkflowNotFoundException("This requirement is not part of the task's Workflow version.");
        var canSubmit = WorkflowRequirementPolicy.HasBinding(runtime.Graph, task.NodeId, item.RequirementId, WorkflowRequirementBindingPurpose.Fulfil);
        var canReview = WorkflowRequirementPolicy.HasBinding(runtime.Graph, task.NodeId, item.RequirementId, WorkflowRequirementBindingPurpose.Review);
        var states = await ReadRequirementStatesAsync(connection, transaction, value.TenantId, task.WorkflowInstanceId, cancellationToken);
        var stored = states.GetValueOrDefault(item.RequirementId) ?? new(item.RequirementId, WorkflowRequirementStatus.Missing, null, null, null, null, 0);
        if (stored.Version != value.ExpectedRowVersion) throw new WorkflowConcurrencyException("This requirement changed. Refresh before continuing.");
        var sources = await ReadRequirementSourcesAsync(connection, transaction, value.TenantId, task.DocumentId, cancellationToken);
        if (sources.DocumentVersion != value.ExpectedDocumentRowVersion)
            throw new WorkflowConcurrencyException("The document changed. Refresh and review the current information or file version.");
        var current = RefreshSource(item, stored, sources, runtime.Instance.DocumentTypeId);
        var next = current;
        if (value.Action == WorkflowRequirementAction.Submit)
        {
            if (item.Kind is WorkflowRequirementKind.Answer or WorkflowRequirementKind.Confirmation)
                next = next with { Response = value.ResponseText?.Trim(), Fingerprint = FingerprintResponse(value.ResponseText) };
            if (item.Kind == WorkflowRequirementKind.Document && value.ContentItemId is Guid contentId)
            {
                if (!sources.Files.TryGetValue(contentId, out var fingerprint))
                    throw new WorkflowTaskAccessException("Choose an available file from this document's current revision.");
                next = next with { ContentId = contentId, Fingerprint = fingerprint };
            }
            if (stored.Status == WorkflowRequirementStatus.ChangesRequested && next.Fingerprint == stored.Fingerprint && item.Kind != WorkflowRequirementKind.Confirmation)
                throw new WorkflowRuntimeException("RequirementCorrectionUnchanged", "Provide a corrected answer, field value or file version before resubmitting.");
        }
        var status = WorkflowRequirementPolicy.Apply(item, current.Status, value.Action, canSubmit, canReview, next.Fingerprint is not null, value.Reason);
        next = next with { Status = status, Reason = value.Action == WorkflowRequirementAction.RequestChanges ? value.Reason!.Trim() : null };
        await WriteRequirementStateAsync(connection, transaction, value.TenantId, runtime.Instance, task.NodeId, next,
            value.Action.ToString(), value.ActorUserId, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private static string? FingerprintResponse(string? value) => string.IsNullOrWhiteSpace(value) ? null : Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value.Trim())));

    private static RequirementState RefreshSource(WorkflowRequirementDefinition item, RequirementState stored, RequirementSources sources, Guid documentTypeId)
    {
        if (item.Kind is not (WorkflowRequirementKind.InformationUpdate or WorkflowRequirementKind.Document)) return stored;
        var contentId = stored.ContentId ?? (item.UsePrimaryFile ? sources.PrimaryFile : null);
        var fingerprint = item.Kind == WorkflowRequirementKind.InformationUpdate
            ? item.Field?.DocumentTypeId == documentTypeId ? sources.Fields.GetValueOrDefault(item.Field.FieldId) : null
            : contentId is Guid file ? sources.Files.GetValueOrDefault(file) : null;
        if (fingerprint == stored.Fingerprint) return stored;
        return stored with { Fingerprint = fingerprint, ContentId = contentId, Reason = null,
            Status = fingerprint is null ? WorkflowRequirementStatus.Missing : WorkflowRequirementPolicy.Submitted(item) };
    }

    private static async ValueTask<RequirementSources> ReadRequirementSourcesAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        string tenantId, Guid documentId, CancellationToken ct)
    {
        // Lock the document revision during submission/review, never a cross-document file reference.
        await using var document = new NpgsqlCommand("SELECT row_version FROM documents WHERE tenant_id=@tenant AND document_id=@document FOR SHARE", connection, transaction);
        document.Parameters.AddWithValue("tenant", tenantId); document.Parameters.AddWithValue("document", documentId);
        var version = (long?)await document.ExecuteScalarAsync(ct) ?? throw new WorkflowNotFoundException("The document was not found.");
        var fields = new Dictionary<Guid, string>();
        await using (var query = new NpgsqlCommand("""
            SELECT f.field_id, m.value_json::text
            FROM documents d JOIN document_type_fields f ON f.document_type_id=d.document_type_id AND NOT f.is_retired
            JOIN document_metadata_values m ON m.tenant_id=d.tenant_id AND m.document_id=d.document_id AND m.field_key=f.field_key
            WHERE d.tenant_id=@tenant AND d.document_id=@document
            """, connection, transaction))
        {
            query.Parameters.AddWithValue("tenant", tenantId); query.Parameters.AddWithValue("document", documentId);
            await using var reader = await query.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                if (reader.IsDBNull(1)) continue;
                using var json = JsonDocument.Parse(reader.GetString(1));
                var value = json.RootElement;
                if (value.ValueKind == JsonValueKind.Null || value.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(value.GetString())
                    || value.ValueKind == JsonValueKind.Array && value.GetArrayLength() == 0) continue;
                fields[reader.GetGuid(0)] = FingerprintResponse(value.GetRawText())!;
            }
        }
        var files = new Dictionary<Guid, string>(); Guid? primary = null;
        await using (var query = new NpgsqlCommand("""
            SELECT r.content_item_id, r.item_version_id, r.ordinal
            FROM documents d JOIN document_revision_content_items r ON r.tenant_id=d.tenant_id AND r.document_id=d.document_id AND r.document_version_id=d.current_version_id
            JOIN document_content_items c ON c.tenant_id=r.tenant_id AND c.document_id=r.document_id AND c.content_item_id=r.content_item_id AND c.status='Active'
            WHERE d.tenant_id=@tenant AND d.document_id=@document ORDER BY r.ordinal
            """, connection, transaction))
        {
            query.Parameters.AddWithValue("tenant", tenantId); query.Parameters.AddWithValue("document", documentId);
            await using var reader = await query.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct)) { var id = reader.GetGuid(0); files[id] = reader.GetGuid(1).ToString(); if (reader.GetInt32(2) == 0) primary = id; }
        }
        return new(version, fields, files, primary);
    }

    private static async ValueTask<Dictionary<Guid, RequirementState>> ReadRequirementStatesAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        string tenantId, Guid instanceId, CancellationToken ct)
    {
        await using var query = new NpgsqlCommand("SELECT requirement_id,status,source_fingerprint,response_text,content_item_id,reason,row_version FROM workflow_requirement_progress WHERE tenant_id=@tenant AND workflow_instance_id=@instance", connection, transaction);
        query.Parameters.AddWithValue("tenant", tenantId); query.Parameters.AddWithValue("instance", instanceId);
        var states = new Dictionary<Guid, RequirementState>();
        await using var reader = await query.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) states[reader.GetGuid(0)] = new(reader.GetGuid(0), Enum.Parse<WorkflowRequirementStatus>(reader.GetString(1)),
            reader.IsDBNull(2) ? null : reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetGuid(4), reader.IsDBNull(5) ? null : reader.GetString(5), reader.GetInt64(6));
        return states;
    }

    private static async ValueTask WriteRequirementStateAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        string tenantId, WorkflowInstance instance, Guid nodeId, RequirementState state, string action, string actor, CancellationToken ct)
    {
        await using var update = new NpgsqlCommand("""
            INSERT INTO workflow_requirement_progress (tenant_id,workflow_instance_id,requirement_id,status,source_fingerprint,response_text,content_item_id,reason,row_version)
            VALUES (@tenant,@instance,@id,@status,@fingerprint,@response,@content,@reason,1)
            ON CONFLICT (tenant_id,workflow_instance_id,requirement_id) DO UPDATE SET status=EXCLUDED.status,
                source_fingerprint=EXCLUDED.source_fingerprint,response_text=EXCLUDED.response_text,content_item_id=EXCLUDED.content_item_id,
                reason=EXCLUDED.reason,row_version=workflow_requirement_progress.row_version+1,updated_at=now()
            RETURNING row_version
            """, connection, transaction);
        update.Parameters.AddWithValue("tenant", tenantId); update.Parameters.AddWithValue("instance", instance.WorkflowInstanceId); update.Parameters.AddWithValue("id", state.Id);
        update.Parameters.AddWithValue("status", state.Status.ToString());
        update.Parameters.AddWithValue("fingerprint", NpgsqlDbType.Text, (object?)state.Fingerprint ?? DBNull.Value);
        update.Parameters.AddWithValue("response", NpgsqlDbType.Text, (object?)state.Response ?? DBNull.Value);
        update.Parameters.AddWithValue("content", NpgsqlDbType.Uuid, (object?)state.ContentId ?? DBNull.Value);
        update.Parameters.AddWithValue("reason", NpgsqlDbType.Text, (object?)state.Reason ?? DBNull.Value);
        var version = (long)(await update.ExecuteScalarAsync(ct))!;
        await using var history = new NpgsqlCommand("""
            INSERT INTO workflow_requirement_history(tenant_id,workflow_instance_id,requirement_id,row_version,status,action,actor_user_id,source_fingerprint)
            VALUES (@tenant,@instance,@id,@version,@status,@action,@actor,@fingerprint)
            """, connection, transaction);
        history.Parameters.AddWithValue("tenant", tenantId); history.Parameters.AddWithValue("instance", instance.WorkflowInstanceId); history.Parameters.AddWithValue("id", state.Id);
        history.Parameters.AddWithValue("version", version); history.Parameters.AddWithValue("status", state.Status.ToString()); history.Parameters.AddWithValue("action", action); history.Parameters.AddWithValue("actor", actor);
        history.Parameters.AddWithValue("fingerprint", NpgsqlDbType.Text, (object?)state.Fingerprint ?? DBNull.Value);
        await history.ExecuteNonQueryAsync(ct);
        if (state.ContentId is not null && Guid.TryParse(state.Fingerprint, out var itemVersion))
        {
            // Reflect common checklist review in this request's evidence envelope only.
            // Never change legacy evidence, another item, or a different immutable version.
            await using var evidence = new NpgsqlCommand("""
                WITH changed AS (
                    UPDATE workflow_evidence_files f SET review_state=@review,review_reason=@reason,reviewed_by=@actor,reviewed_at=now()
                    FROM workflow_evidence_requirements e,workflow_external_requests r
                    WHERE f.tenant_id=@tenant AND f.document_id=@document AND f.content_item_id=@content AND f.item_version_id=@version
                      AND e.tenant_id=f.tenant_id AND e.evidence_requirement_id=f.evidence_requirement_id AND e.workflow_instance_id=@instance AND e.state<>'Superseded'
                      AND r.tenant_id=e.tenant_id AND r.workflow_instance_id=e.workflow_instance_id AND r.request_payload_json->>'setupVersion'='1'
                      AND r.request_payload_json->'evidenceRequirements'->>@item=e.evidence_requirement_id::text
                    RETURNING e.evidence_requirement_id
                ) UPDATE workflow_evidence_requirements e SET state=@state,decision_reason=@reason,row_version=e.row_version+1,updated_at=now()
                  WHERE e.tenant_id=@tenant AND e.evidence_requirement_id IN (SELECT evidence_requirement_id FROM changed)
                """,connection,transaction);
            evidence.Parameters.AddWithValue("tenant",tenantId);evidence.Parameters.AddWithValue("document",instance.DocumentId);evidence.Parameters.AddWithValue("instance",instance.WorkflowInstanceId);
            evidence.Parameters.AddWithValue("content",state.ContentId.Value);evidence.Parameters.AddWithValue("version",itemVersion);evidence.Parameters.AddWithValue("item",state.Id.ToString());
            evidence.Parameters.AddWithValue("actor",actor);evidence.Parameters.AddWithValue("reason",NpgsqlDbType.Text,(object?)state.Reason??DBNull.Value);
            evidence.Parameters.AddWithValue("review",state.Status is WorkflowRequirementStatus.Accepted or WorkflowRequirementStatus.Completed?"Accepted":state.Status==WorkflowRequirementStatus.ChangesRequested?"Rejected":"Pending");
            evidence.Parameters.AddWithValue("state",state.Status is WorkflowRequirementStatus.Accepted or WorkflowRequirementStatus.Completed?"Accepted":state.Status==WorkflowRequirementStatus.ChangesRequested?"CorrectionRequested":"NeedsReview");
            await evidence.ExecuteNonQueryAsync(ct);
        }
        await InsertRuntimeAuditAsync(connection, transaction, tenantId, actor, AuditAction.WorkflowRequirementChanged, "WorkflowRequirement", state.Id,
            instance.DocumentId, instance.WorkflowInstanceId, nodeId,
            new Dictionary<string, string> { ["status"] = state.Status.ToString(), ["action"] = action, ["rowVersion"] = version.ToString() }, ct);
    }
}
