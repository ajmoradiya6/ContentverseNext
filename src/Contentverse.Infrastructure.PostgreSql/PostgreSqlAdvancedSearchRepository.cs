using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Contentverse.Modules.Repository;
using Npgsql;
using NpgsqlTypes;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlAdvancedSearchRepository(NpgsqlDataSource dataSource) : IAdvancedSearchRepository
{
    private static readonly IReadOnlyList<AdvancedSearchField> SystemFields =
    [
        SystemField("system.workflowStatus", "Workflow Status", "Select", ["Running", "Completed", "Failed", "Cancelled"], "Workflow"),
        SystemField("system.workflowId", "Workflow ID", "Text", [], "Workflow"),
        SystemField("system.workflowVersion", "Workflow Version", "Number", [], "Workflow"),
        SystemField("system.workflowStage", "Current Workflow Stage", "Text", [], "Workflow"),
        SystemField("system.owner", "Owner", "Text", [], "Workflow"),
        SystemField("system.currentAssignee", "Current Assignee", "Text", [], "Workflow"),
        SystemField("workflow.task", "Open Workflow Task", "Text", [], "Workflow"),
        SystemField("workflow.decision", "Workflow Decision", "Text", [], "Workflow"),
        SystemField("system.workflowStartedAt", "Workflow Started At", "DateTime", [], "Workflow"),
        SystemField("system.workflowCompletedAt", "Workflow Completed At", "DateTime", [], "Workflow"),
        SystemField("system.dueDate", "Due Date", "DateTime", [], "Workflow"),
        SystemField("system.slaState", "SLA State", "Select", ["OnTrack", "DueSoon", "Overdue", "Breached", "Paused"], "Workflow"),
        SystemField("system.evidenceTotal", "Evidence Requirement Count", "Number", [], "Evidence"),
        SystemField("system.evidenceCompletion", "Evidence Completion (%)", "Number", [], "Evidence"),
        SystemField("system.missingEvidenceCount", "Missing Evidence Count", "Number", [], "Evidence"),
        SystemField("evidence.rejectedCount", "Rejected Evidence Count", "Number", [], "Evidence"),
        SystemField("system.externalResponseStatus", "External Response Status", "Text", [], "Communication"),
        SystemField("system.lastExternalContactAt", "Last External Contact", "DateTime", [], "Communication"),
        SystemField("participant.role", "Participant Role", "Text", [], "Participants"),
        SystemField("participant.name", "Participant Name", "Text", [], "Participants"),
        SystemField("participant.organization", "Participant Organization", "Text", [], "Participants"),
        SystemField("participant.verificationStatus", "Participant Verification", "Select", ["Unverified", "Pending", "Verified", "Failed", "Expired"], "Participants"),
        SystemField("participant.verifiedContact", "Verified Participant Contact", "Text", [], "Participants"),
        SystemField("participant.responseState", "Participant Response State", "Select", ["Pending", "Queued", "Delivered", "Viewed", "PartiallyCompleted", "Completed", "Expired", "Revoked", "DeliveryFailed", "NoResponse", "NeedsResolution"], "Participants"),
        SystemField("evidence.requirement", "Evidence Requirement", "Text", [], "Evidence"),
        SystemField("evidence.state", "Evidence State", "Select", ["NotRequired", "Required", "Requested", "Waiting", "Received", "AutomatedChecks", "NeedsReview", "Accepted", "Rejected", "CorrectionRequested", "Waived", "Superseded"], "Evidence"),
        SystemField("evidence.supplier", "Evidence Supplier", "Text", [], "Evidence"),
        SystemField("evidence.receivedAt", "Evidence Received At", "DateTime", [], "Evidence"),
        SystemField("evidence.reviewResult", "Evidence Review Result", "Select", ["Pending", "Accepted", "Rejected", "Superseded"], "Evidence"),
        SystemField("evidence.dueDate", "Evidence Due Date", "DateTime", [], "Evidence"),
        SystemField("communication.channel", "Communication Channel", "Select", ["Email", "Sms"], "Communication"),
        SystemField("communication.state", "Delivery State", "Select", ["Queued", "Sending", "Delivered", "Failed", "DeadLettered", "Suppressed"], "Communication"),
        SystemField("communication.lastContactAt", "Communication Delivered At", "DateTime", [], "Communication"),
        SystemField("communication.responseState", "External Response State", "Select", ["Pending", "Queued", "Delivered", "Viewed", "PartiallyCompleted", "Completed", "Expired", "Revoked", "DeliveryFailed", "NoResponse", "NeedsResolution"], "Communication"),
        SystemField("communication.escalationState", "Communication Escalation State", "Select", ["DeliveryFailed", "NoResponse", "NeedsResolution"], "Communication")
    ];

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    public PostgreSqlAdvancedSearchRepository(string connectionString)
        : this(NpgsqlDataSource.Create(connectionString))
    {
    }

    private static AdvancedSearchField SystemField(
        string key, string label, string type, IReadOnlyList<string> options, string category)
        => new(Guid.Empty, category, key, label, type, options, category, true);

    public async ValueTask<IReadOnlyList<AdvancedSearchField>> ListFieldsAsync(
        string tenantId,
        Guid roomId,
        Guid? documentTypeId,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT t.document_type_id, t.name, f.field_key, f.label, f.field_type,
                   f.options_json::text
            FROM document_types t
            JOIN document_type_fields f ON f.document_type_id = t.document_type_id
            WHERE t.tenant_id = @tenant
              AND t.lifecycle_status = 'Active'
              AND (@document_type IS NULL OR t.document_type_id = @document_type)
              AND f.is_retired = false
              AND f.is_searchable = true
              AND f.is_sensitive = false
              AND (
                    t.room_scope = 'AllRooms'
                    OR (
                        t.room_scope = 'SelectedRooms'
                        AND EXISTS (
                            SELECT 1 FROM document_type_rooms tr
                            WHERE tr.document_type_id = t.document_type_id
                              AND tr.room_id = @room
                        )
                    )
                  )
            ORDER BY lower(t.name), f.ordinal, lower(f.label)
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("room", roomId);
        command.Parameters.AddWithValue(
            "document_type", NpgsqlDbType.Uuid, (object?)documentTypeId ?? DBNull.Value);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var values = new List<AdvancedSearchField>();
        while (await reader.ReadAsync(cancellationToken))
            values.Add(new(
                reader.GetGuid(0), reader.GetString(1), reader.GetString(2),
                reader.GetString(3), reader.GetString(4),
                JsonSerializer.Deserialize<string[]>(reader.GetString(5), JsonOptions) ?? []));
        return SystemFields.Concat(values).ToArray();
    }

    public async ValueTask<DocumentListPage> SearchAsync(
        string tenantId,
        AdvancedSearchRequest request,
        CancellationToken cancellationToken = default,
        DocumentAccessPrincipal? accessPrincipal = null)
    {
        var sql = new StringBuilder("""
            SELECT d.document_id, d.room_id, d.name, d.content_type, d.size_bytes, d.status,
                   d.row_version, d.current_version_id, v.version_number, v.revision_number,
                   v.created_by, d.created_at, COALESCE(v.created_at, d.updated_at) AS modified_at,
                   d.folder_id, d.document_type_id, d.document_type_code, d.document_type_name,
                   count(*) OVER() AS total_count
            FROM documents d
            LEFT JOIN document_versions v
              ON v.tenant_id = d.tenant_id AND v.version_id = d.current_version_id
            LEFT JOIN document_workflow_projections wp
              ON wp.tenant_id = d.tenant_id AND wp.document_id = d.document_id
            WHERE d.tenant_id = @tenant
              AND d.room_id = @room
              AND d.status <> 'Deleted'
              AND (@document_type IS NULL OR d.document_type_id = @document_type)
              AND (@name IS NULL OR d.name ILIKE '%' || @name || '%')
              AND (@status IS NULL OR d.status = @status)
              AND (@created_from IS NULL OR d.created_at >= @created_from)
              AND (@created_to IS NULL OR d.created_at <= @created_to)
              AND (@apply_repository_access = false OR __DOCUMENT_READ_PREDICATE__)
              AND (@keyword IS NULL OR
                    (@scope IN ('PropertiesAndIndexFields', 'All') AND (
                        d.name ILIKE '%' || @keyword || '%'
                        OR EXISTS (
                            SELECT 1 FROM document_metadata_values keyword_metadata
                            WHERE keyword_metadata.tenant_id = d.tenant_id
                              AND keyword_metadata.document_id = d.document_id
                              AND keyword_metadata.is_searchable = true
                              AND keyword_metadata.is_sensitive = false
                              AND (keyword_metadata.value_json #>> '{}') ILIKE '%' || @keyword || '%'
                        )))
                    OR (@scope IN ('DocumentContent', 'All') AND EXISTS (
                        SELECT 1 FROM document_full_text_pages content_page
                        WHERE content_page.tenant_id = d.tenant_id
                          AND content_page.document_id = d.document_id
                          AND content_page.version_id = d.current_version_id
                          AND content_page.search_vector @@ websearch_to_tsquery('simple', @keyword)
                    )))
            """.Replace("__DOCUMENT_READ_PREDICATE__", RepositoryAccessQuery.DocumentReadPredicate,
                StringComparison.Ordinal));
        await using var command = dataSource.CreateCommand();
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("room", request.Criteria.RoomId);
        command.Parameters.AddWithValue(
            "document_type", NpgsqlDbType.Uuid,
            (object?)request.Criteria.DocumentTypeId ?? DBNull.Value);
        command.Parameters.AddWithValue(
            "name", NpgsqlDbType.Text,
            string.IsNullOrWhiteSpace(request.Criteria.Name)
                ? DBNull.Value : request.Criteria.Name.Trim());
        command.Parameters.AddWithValue(
            "status", NpgsqlDbType.Text,
            string.IsNullOrWhiteSpace(request.Criteria.Status)
                ? DBNull.Value : request.Criteria.Status.Trim());
        command.Parameters.AddWithValue(
            "created_from", NpgsqlDbType.TimestampTz,
            (object?)request.Criteria.CreatedFrom ?? DBNull.Value);
        command.Parameters.AddWithValue(
            "created_to", NpgsqlDbType.TimestampTz,
            (object?)request.Criteria.CreatedTo ?? DBNull.Value);
        command.Parameters.AddWithValue(
            "keyword", NpgsqlDbType.Text,
            string.IsNullOrWhiteSpace(request.Criteria.Keyword)
                ? DBNull.Value : request.Criteria.Keyword.Trim());
        command.Parameters.AddWithValue("scope", request.Criteria.Scope.ToString());
        RepositoryAccessQuery.AddParameters(command, accessPrincipal);

        for (var index = 0; index < request.Criteria.Fields.Count; index++)
            AddFieldPredicate(sql, command, request.Criteria.Fields[index], index);

        sql.Append("""
            
            ORDER BY COALESCE(v.created_at, d.updated_at) DESC, d.document_id
            LIMIT @take OFFSET @skip
            """);
        command.CommandText = sql.ToString();
        command.Parameters.AddWithValue("take", request.Take);
        command.Parameters.AddWithValue("skip", request.Skip);

        var items = new List<DocumentListItem>();
        var total = 0L;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            total = reader.GetInt64(17);
            items.Add(ReadDocument(reader));
        }
        return new(items, total, request.Skip, request.Take);
    }

    public async ValueTask<IReadOnlyList<SavedAdvancedSearch>> ListSavedAsync(
        string tenantId,
        string userId,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT saved_search_id, name, criteria_json::text, row_version, created_at, updated_at
            FROM saved_advanced_searches
            WHERE tenant_id = @tenant AND user_id = @user
            ORDER BY lower(name), updated_at DESC
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("user", userId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var values = new List<SavedAdvancedSearch>();
        while (await reader.ReadAsync(cancellationToken))
            values.Add(ReadSaved(reader));
        return values;
    }

    public async ValueTask<SavedAdvancedSearch> SaveAsync(
        SaveAdvancedSearchCommand value,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(value.Name) || value.Name.Trim().Length > 120)
            throw new AdvancedSearchValidationException("Saved search name is required and cannot exceed 120 characters.");
        var id = value.SavedSearchId ?? Guid.NewGuid();
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        try
        {
            if (value.SavedSearchId is null)
            {
                await using var insert = new NpgsqlCommand("""
                    INSERT INTO saved_advanced_searches (
                        saved_search_id, tenant_id, user_id, name, criteria_json)
                    VALUES (@id, @tenant, @user, @name, @criteria)
                    """, connection, transaction);
                AddSavedParameters(insert, value, id);
                await insert.ExecuteNonQueryAsync(cancellationToken);
            }
            else
            {
                if (value.ExpectedRowVersion is null)
                    throw new SavedSearchConcurrencyException("Saved search row version is required.");
                await using var update = new NpgsqlCommand("""
                    UPDATE saved_advanced_searches
                    SET name = @name, criteria_json = @criteria,
                        row_version = row_version + 1, updated_at = now()
                    WHERE tenant_id = @tenant AND user_id = @user
                      AND saved_search_id = @id AND row_version = @expected
                    """, connection, transaction);
                AddSavedParameters(update, value, id);
                update.Parameters.AddWithValue("expected", value.ExpectedRowVersion.Value);
                if (await update.ExecuteNonQueryAsync(cancellationToken) != 1)
                    throw new SavedSearchConcurrencyException(
                        "The saved search changed after it was loaded. Refresh before saving.");
            }
            await transaction.CommitAsync(cancellationToken);
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            throw new AdvancedSearchValidationException(
                "You already have a saved search with this name.");
        }
        return await FindSavedAsync(value.TenantId, value.UserId, id, cancellationToken)
            ?? throw new InvalidOperationException("Saved search was not found after saving.");
    }

    public async ValueTask DeleteSavedAsync(
        string tenantId,
        string userId,
        Guid savedSearchId,
        long expectedRowVersion,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            DELETE FROM saved_advanced_searches
            WHERE tenant_id = @tenant AND user_id = @user
              AND saved_search_id = @id AND row_version = @expected
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("user", userId);
        command.Parameters.AddWithValue("id", savedSearchId);
        command.Parameters.AddWithValue("expected", expectedRowVersion);
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new SavedSearchConcurrencyException(
                "The saved search changed or is no longer available.");
    }

    private static void AddFieldPredicate(
        StringBuilder sql,
        NpgsqlCommand command,
        AdvancedSearchFieldCriterion criterion,
        int index)
    {
        if (AddUnifiedWorkflowPredicate(sql, command, criterion, index)) return;
        var key = $"field_key_{index}";
        var value = $"field_value_{index}";
        command.Parameters.AddWithValue(key, criterion.FieldKey.Trim());
        var existsPrefix = $"""
            
              AND EXISTS (
                  SELECT 1
                  FROM document_metadata_values m{index}
                  WHERE m{index}.tenant_id = d.tenant_id
                    AND m{index}.document_id = d.document_id
                    AND m{index}.document_type_id = d.document_type_id
                    AND m{index}.field_key = @{key}
                    AND m{index}.is_searchable = true
                    AND m{index}.is_sensitive = false
            """;
        var scalar = $"(m{index}.value_json #>> '{{}}')";
        switch (criterion.Operator)
        {
            case AdvancedSearchOperator.IsEmpty:
                sql.Append($"""
                    
                      AND NOT EXISTS (
                          SELECT 1 FROM document_metadata_values m{index}
                          WHERE m{index}.tenant_id = d.tenant_id
                            AND m{index}.document_id = d.document_id
                            AND m{index}.field_key = @{key}
                            AND m{index}.is_searchable = true
                            AND m{index}.is_sensitive = false
                            AND m{index}.value_json <> 'null'::jsonb
                            AND m{index}.value_json <> '""'::jsonb
                            AND m{index}.value_json <> '[]'::jsonb
                      )
                    """);
                return;
            case AdvancedSearchOperator.IsNotEmpty:
                sql.Append(existsPrefix).Append($"""
                    
                    AND m{index}.value_json <> 'null'::jsonb
                    AND m{index}.value_json <> '""'::jsonb
                    AND m{index}.value_json <> '[]'::jsonb)
                    """);
                return;
            case AdvancedSearchOperator.IsTrue:
            case AdvancedSearchOperator.IsFalse:
                sql.Append(existsPrefix).Append($"""
                    
                    AND m{index}.value_json = '{(criterion.Operator == AdvancedSearchOperator.IsTrue ? "true" : "false")}'::jsonb)
                    """);
                return;
            case AdvancedSearchOperator.ContainsAny:
                var options = (criterion.Value ?? "")
                    .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                command.Parameters.AddWithValue(value, options);
                sql.Append(existsPrefix).Append($"""
                    
                    AND m{index}.value_json ?| @{value})
                    """);
                return;
        }

        command.Parameters.AddWithValue(value, criterion.Value!.Trim());
        var comparison = criterion.Operator switch
        {
            AdvancedSearchOperator.Equals => $"lower({scalar}) = lower(@{value})",
            AdvancedSearchOperator.NotEquals => $"lower({scalar}) <> lower(@{value})",
            AdvancedSearchOperator.Contains => $"{scalar} ILIKE '%' || @{value} || '%'",
            AdvancedSearchOperator.StartsWith => $"{scalar} ILIKE @{value} || '%'",
            AdvancedSearchOperator.GreaterThan => Comparable(">", $"m{index}", scalar, value),
            AdvancedSearchOperator.GreaterThanOrEqual => Comparable(">=", $"m{index}", scalar, value),
            AdvancedSearchOperator.LessThan => Comparable("<", $"m{index}", scalar, value),
            AdvancedSearchOperator.LessThanOrEqual => Comparable("<=", $"m{index}", scalar, value),
            _ => throw new AdvancedSearchValidationException("Unsupported metadata search operator.")
        };
        sql.Append(existsPrefix).Append("\n                    AND ").Append(comparison).Append(')');
    }

    private static bool AddUnifiedWorkflowPredicate(
        StringBuilder sql, NpgsqlCommand command,
        AdvancedSearchFieldCriterion criterion, int index)
    {
        var direct = criterion.FieldKey switch
        {
            "system.workflowStatus" => "wp.workflow_status",
            "system.workflowId" => "wp.workflow_id",
            "system.workflowVersion" => "wp.workflow_version_number",
            "system.workflowStage" => "wp.workflow_stage_name",
            "system.owner" => "wp.owner_user_id",
            "system.currentAssignee" => "wp.current_assignee",
            "system.dueDate" => "wp.due_at",
            "system.slaState" => "wp.sla_state",
            "system.evidenceTotal" => "wp.evidence_total",
            "system.evidenceCompletion" => "(CASE WHEN wp.evidence_total = 0 THEN 100::numeric ELSE round((100.0 * wp.evidence_accepted / wp.evidence_total)::numeric, 2) END)",
            "system.missingEvidenceCount" => "wp.missing_evidence_count",
            "evidence.rejectedCount" => "(SELECT count(*) FROM workflow_evidence_files rejected_file WHERE rejected_file.tenant_id = d.tenant_id AND rejected_file.document_id = d.document_id AND rejected_file.review_state = 'Rejected')",
            "system.externalResponseStatus" => "wp.external_response_status",
            "system.lastExternalContactAt" => "wp.last_external_contact_at",
            "system.workflowStartedAt" => "wp.workflow_started_at",
            "system.workflowCompletedAt" => "wp.workflow_completed_at",
            _ => null
        };
        if (direct is not null)
        {
            AppendUnifiedComparison(sql, command, criterion, index, direct,
                criterion.FieldKey is "system.workflowVersion" or "system.evidenceTotal"
                    or "system.evidenceCompletion" or "system.missingEvidenceCount"
                    or "evidence.rejectedCount",
                criterion.FieldKey is "system.dueDate" or "system.lastExternalContactAt"
                    or "system.workflowStartedAt" or "system.workflowCompletedAt");
            return true;
        }

        if (criterion.FieldKey == "participant.verifiedContact")
        {
            if (criterion.Operator == AdvancedSearchOperator.IsEmpty)
            {
                sql.Append("\n              AND NOT EXISTS (SELECT 1 FROM workflow_document_participants participant JOIN workflow_participant_contact_points contact ON contact.tenant_id = participant.tenant_id AND contact.participant_id = participant.participant_id WHERE participant.tenant_id = d.tenant_id AND participant.document_id = d.document_id AND participant.is_active AND contact.is_active AND contact.verification_status = 'Verified')");
                return true;
            }
            var contactPredicate = UnifiedComparison(command, criterion, index,
                "contact.normalized_value", false);
            sql.Append($"\n              AND EXISTS (SELECT 1 FROM workflow_document_participants participant JOIN workflow_participant_contact_points contact ON contact.tenant_id = participant.tenant_id AND contact.participant_id = participant.participant_id WHERE participant.tenant_id = d.tenant_id AND participant.document_id = d.document_id AND participant.is_active AND contact.is_active AND contact.verification_status = 'Verified' AND {contactPredicate})");
            return true;
        }

        if (criterion.FieldKey == "evidence.supplier")
        {
            if (criterion.Operator == AdvancedSearchOperator.IsEmpty)
            {
                sql.Append("\n              AND NOT EXISTS (SELECT 1 FROM workflow_evidence_files evidence_file JOIN workflow_document_participants supplier ON supplier.tenant_id = evidence_file.tenant_id AND supplier.participant_id = evidence_file.supplied_by_participant_id WHERE evidence_file.tenant_id = d.tenant_id AND evidence_file.document_id = d.document_id AND evidence_file.review_state <> 'Superseded')");
                return true;
            }
            var supplierPredicate = UnifiedComparison(command, criterion, index,
                "supplier.display_name", false);
            sql.Append($"\n              AND EXISTS (SELECT 1 FROM workflow_evidence_files evidence_file JOIN workflow_document_participants supplier ON supplier.tenant_id = evidence_file.tenant_id AND supplier.participant_id = evidence_file.supplied_by_participant_id WHERE evidence_file.tenant_id = d.tenant_id AND evidence_file.document_id = d.document_id AND evidence_file.review_state <> 'Superseded' AND {supplierPredicate})");
            return true;
        }

        var related = criterion.FieldKey switch
        {
            "workflow.task" => ("workflow_work_items", "workflow_task", "node_name", "workflow_task.status = 'Open'"),
            "workflow.decision" => ("workflow_instances", "workflow_instance", "final_outcome", "workflow_instance.final_outcome IS NOT NULL"),
            "participant.role" => ("workflow_document_participants", "participant", "role_code", "participant.is_active = true"),
            "participant.name" => ("workflow_document_participants", "participant", "display_name", "participant.is_active = true"),
            "participant.organization" => ("workflow_document_participants", "participant", "organization_name", "participant.is_active = true"),
            "participant.verificationStatus" => ("workflow_document_participants", "participant", "verification_status", "participant.is_active = true"),
            "participant.responseState" => ("workflow_external_requests", "participant_request", "state", "true"),
            "evidence.requirement" => ("workflow_evidence_requirements", "evidence", "label", "true"),
            "evidence.state" => ("workflow_evidence_requirements", "evidence", "state", "true"),
            "evidence.receivedAt" => ("workflow_evidence_files", "evidence_file", "created_at", "evidence_file.review_state <> 'Superseded'"),
            "evidence.reviewResult" => ("workflow_evidence_files", "evidence_file", "review_state", "true"),
            "evidence.dueDate" => ("workflow_evidence_requirements", "evidence", "due_at", "true"),
            "communication.channel" => ("workflow_communication_deliveries", "communication", "channel", "true"),
            "communication.state" => ("workflow_communication_deliveries", "communication", "state", "true"),
            "communication.lastContactAt" => ("workflow_communication_deliveries", "communication", "delivered_at", "true"),
            "communication.responseState" => ("workflow_external_requests", "external_request", "state", "true"),
            "communication.escalationState" => ("workflow_external_requests", "external_request", "state", "external_request.state IN ('DeliveryFailed','NoResponse','NeedsResolution')"),
            _ => default
        };
        if (related == default) return false;
        var expression = $"{related.Item2}.{related.Item3}";
        if (criterion.Operator == AdvancedSearchOperator.IsEmpty)
        {
            sql.Append($"\n              AND NOT EXISTS (SELECT 1 FROM {related.Item1} {related.Item2} WHERE {related.Item2}.tenant_id = d.tenant_id AND {related.Item2}.document_id = d.document_id AND {related.Item4} AND {expression} IS NOT NULL)");
            return true;
        }
        var predicate = UnifiedComparison(command, criterion, index, expression,
            criterion.FieldKey is "evidence.dueDate" or "evidence.receivedAt"
                or "communication.lastContactAt");
        sql.Append($"\n              AND EXISTS (SELECT 1 FROM {related.Item1} {related.Item2} WHERE {related.Item2}.tenant_id = d.tenant_id AND {related.Item2}.document_id = d.document_id AND {related.Item4} AND {predicate})");
        return true;
    }

    private static void AppendUnifiedComparison(
        StringBuilder sql, NpgsqlCommand command, AdvancedSearchFieldCriterion criterion,
        int index, string expression, bool numeric, bool dateTime)
    {
        if (criterion.Operator == AdvancedSearchOperator.IsEmpty)
        {
            sql.Append($"\n              AND {expression} IS NULL");
            return;
        }
        if (criterion.Operator == AdvancedSearchOperator.IsNotEmpty)
        {
            sql.Append($"\n              AND {expression} IS NOT NULL");
            return;
        }
        var parameter = $"unified_value_{index}";
        command.Parameters.AddWithValue(parameter, criterion.Value!.Trim());
        var operation = criterion.Operator switch
        {
            AdvancedSearchOperator.Equals => numeric
                ? $"{expression} = (@{parameter})::numeric"
                : dateTime ? $"{expression} = (@{parameter})::timestamptz"
                : $"lower({expression}::text) = lower(@{parameter})",
            AdvancedSearchOperator.NotEquals => numeric
                ? $"{expression} <> (@{parameter})::numeric"
                : dateTime ? $"{expression} <> (@{parameter})::timestamptz"
                : $"lower({expression}::text) <> lower(@{parameter})",
            AdvancedSearchOperator.Contains => $"{expression}::text ILIKE '%' || @{parameter} || '%'",
            AdvancedSearchOperator.StartsWith => $"{expression}::text ILIKE @{parameter} || '%'",
            AdvancedSearchOperator.GreaterThan => $"{expression} > (@{parameter})::{(numeric ? "numeric" : "timestamptz")}",
            AdvancedSearchOperator.GreaterThanOrEqual => $"{expression} >= (@{parameter})::{(numeric ? "numeric" : "timestamptz")}",
            AdvancedSearchOperator.LessThan => $"{expression} < (@{parameter})::{(numeric ? "numeric" : "timestamptz")}",
            AdvancedSearchOperator.LessThanOrEqual => $"{expression} <= (@{parameter})::{(numeric ? "numeric" : "timestamptz")}",
            _ => throw new AdvancedSearchValidationException("Unsupported unified Workflow search operator.")
        };
        sql.Append("\n              AND ").Append(operation);
    }

    private static string UnifiedComparison(
        NpgsqlCommand command, AdvancedSearchFieldCriterion criterion, int index,
        string expression, bool dateTime)
    {
        if (criterion.Operator == AdvancedSearchOperator.IsNotEmpty) return $"{expression} IS NOT NULL";
        var parameter = $"unified_value_{index}";
        command.Parameters.AddWithValue(parameter, criterion.Value!.Trim());
        return criterion.Operator switch
        {
            AdvancedSearchOperator.Equals => dateTime
                ? $"{expression} = (@{parameter})::timestamptz"
                : $"lower({expression}::text) = lower(@{parameter})",
            AdvancedSearchOperator.NotEquals => dateTime
                ? $"{expression} <> (@{parameter})::timestamptz"
                : $"lower({expression}::text) <> lower(@{parameter})",
            AdvancedSearchOperator.Contains => $"{expression}::text ILIKE '%' || @{parameter} || '%'",
            AdvancedSearchOperator.StartsWith => $"{expression}::text ILIKE @{parameter} || '%'",
            AdvancedSearchOperator.GreaterThan => $"{expression} > (@{parameter})::timestamptz",
            AdvancedSearchOperator.GreaterThanOrEqual => $"{expression} >= (@{parameter})::timestamptz",
            AdvancedSearchOperator.LessThan => $"{expression} < (@{parameter})::timestamptz",
            AdvancedSearchOperator.LessThanOrEqual => $"{expression} <= (@{parameter})::timestamptz",
            _ => throw new AdvancedSearchValidationException("Unsupported related Workflow search operator.")
        };
    }

    private static string Comparable(
        string operation,
        string alias,
        string scalar,
        string parameter)
        => $"""
            CASE
              WHEN {alias}.field_type IN ('Number', 'Currency', 'AutoSequence')
                THEN ({scalar})::numeric {operation} (@{parameter})::numeric
              ELSE {scalar} {operation} @{parameter}
            END
            """;

    private static DocumentListItem ReadDocument(NpgsqlDataReader reader)
        => new(
            reader.GetGuid(0), reader.IsDBNull(1) ? null : reader.GetGuid(1),
            reader.GetString(2), reader.GetString(3), reader.GetInt64(4),
            reader.GetString(5), reader.GetInt64(6),
            reader.IsDBNull(7) ? null : reader.GetGuid(7),
            reader.IsDBNull(8) ? null : reader.GetInt32(8),
            reader.IsDBNull(9) ? null : reader.GetInt32(9),
            reader.IsDBNull(10) ? null : reader.GetString(10),
            reader.GetFieldValue<DateTimeOffset>(11),
            reader.GetFieldValue<DateTimeOffset>(12),
            reader.IsDBNull(13) ? null : reader.GetGuid(13),
            reader.IsDBNull(14) ? null : reader.GetGuid(14),
            reader.IsDBNull(15) ? null : reader.GetString(15),
            reader.IsDBNull(16) ? null : reader.GetString(16));

    private static void AddSavedParameters(
        NpgsqlCommand command,
        SaveAdvancedSearchCommand value,
        Guid id)
    {
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("tenant", value.TenantId);
        command.Parameters.AddWithValue("user", value.UserId);
        command.Parameters.AddWithValue("name", value.Name.Trim());
        command.Parameters.AddWithValue(
            "criteria", NpgsqlDbType.Jsonb,
            JsonSerializer.Serialize(value.Criteria, JsonOptions));
    }

    private async ValueTask<SavedAdvancedSearch?> FindSavedAsync(
        string tenantId,
        string userId,
        Guid id,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT saved_search_id, name, criteria_json::text, row_version, created_at, updated_at
            FROM saved_advanced_searches
            WHERE tenant_id = @tenant AND user_id = @user AND saved_search_id = @id
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("user", userId);
        command.Parameters.AddWithValue("id", id);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadSaved(reader) : null;
    }

    private static SavedAdvancedSearch ReadSaved(NpgsqlDataReader reader)
        => new(
            reader.GetGuid(0), reader.GetString(1),
            JsonSerializer.Deserialize<AdvancedSearchCriteria>(reader.GetString(2), JsonOptions)
                ?? throw new InvalidOperationException("Saved search criteria could not be read."),
            reader.GetInt64(3), reader.GetFieldValue<DateTimeOffset>(4),
            reader.GetFieldValue<DateTimeOffset>(5));
}
