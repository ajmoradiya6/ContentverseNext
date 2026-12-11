using System.Text.Json;
using System.Text.Json.Serialization;
using Contentverse.Modules.Audit;
using Contentverse.Modules.Configuration;
using Contentverse.Modules.DocumentTypes;
using Contentverse.Modules.Workflows;
using Npgsql;
using NpgsqlTypes;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed partial class PostgreSqlWorkflowRepository(NpgsqlDataSource dataSource) : IWorkflowRepository
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    public async ValueTask<IReadOnlyList<WorkflowSummary>> ListAsync(
        string tenantId,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT w.workflow_id, w.workflow_code, v.name, v.description, w.lifecycle_status,
                   v.room_scope, w.active_version, w.draft_version, w.row_version, w.updated_at
            FROM workflows w
            JOIN workflow_versions v ON v.workflow_id = w.workflow_id
             AND v.version_number = COALESCE(w.draft_version, w.active_version)
            WHERE w.tenant_id = @tenant
            ORDER BY CASE w.lifecycle_status WHEN 'Active' THEN 0 WHEN 'DraftOnly' THEN 1 ELSE 2 END,
                     lower(v.name)
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var results = new List<WorkflowSummary>();
        while (await reader.ReadAsync(cancellationToken))
        {
            results.Add(new(
                reader.GetGuid(0), reader.GetString(1), reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                Enum.Parse<WorkflowLifecycleStatus>(reader.GetString(4)),
                Enum.Parse<WorkflowRoomScope>(reader.GetString(5)),
                reader.IsDBNull(6) ? null : reader.GetInt32(6),
                reader.IsDBNull(7) ? null : reader.GetInt32(7),
                reader.GetInt64(8), reader.GetFieldValue<DateTimeOffset>(9)));
        }
        return results;
    }

    public async ValueTask<WorkflowDefinition?> FindAsync(
        string tenantId,
        Guid workflowId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        return await ReadAsync(connection, null, tenantId, workflowId, null, cancellationToken);
    }

    public async ValueTask<IReadOnlyList<WorkflowVersionSummary>> ListVersionsAsync(
        string tenantId,
        Guid workflowId,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT v.version_number, v.version_status, v.created_at, v.updated_at
            FROM workflows w
            JOIN workflow_versions v ON v.workflow_id = w.workflow_id
            WHERE w.tenant_id = @tenant AND w.workflow_id = @id
            ORDER BY v.version_number DESC
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("id", workflowId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var results = new List<WorkflowVersionSummary>();
        while (await reader.ReadAsync(cancellationToken))
            results.Add(new(reader.GetInt32(0), Enum.Parse<WorkflowVersionStatus>(reader.GetString(1)),
                reader.GetFieldValue<DateTimeOffset>(2), reader.GetFieldValue<DateTimeOffset>(3)));
        return results;
    }

    public async ValueTask<WorkflowDefinition> SaveDraftAsync(
        SaveWorkflowCommand value,
        CancellationToken cancellationToken = default)
    {
        WorkflowDefinitionValidator.EnsureValid(value);
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var workflowId = value.WorkflowId ?? Guid.NewGuid();
        await ValidateRequirementFieldsAsync(connection, transaction, value, cancellationToken);
        await ValidateExternalSetupBindingsAsync(connection, transaction, value, cancellationToken);
        await ValidateRepeatConditionFieldsAsync(connection, transaction, value, cancellationToken);
        int draftVersion;

        if (value.WorkflowId is null)
        {
            await using var insert = new NpgsqlCommand("""
                INSERT INTO workflows (
                    workflow_id, tenant_id, workflow_code, lifecycle_status,
                    active_version, draft_version, row_version, created_by, updated_by)
                VALUES (@id, @tenant, @code, 'DraftOnly', NULL, 1, 1, @user, @user)
                """, connection, transaction);
            insert.Parameters.AddWithValue("id", workflowId);
            insert.Parameters.AddWithValue("tenant", value.TenantId);
            insert.Parameters.AddWithValue("code", WorkflowDefinitionValidator.NormalizeCode(value.WorkflowCode));
            insert.Parameters.AddWithValue("user", value.ChangedBy);
            await insert.ExecuteNonQueryAsync(cancellationToken);
            draftVersion = 1;
        }
        else
        {
            var current = await LockAsync(connection, transaction, value.TenantId, workflowId, cancellationToken);
            if (current.Lifecycle == WorkflowLifecycleStatus.Archived)
                throw new InvalidOperationException("Archived workflows cannot be edited.");
            if (current.RowVersion != value.ExpectedRowVersion)
                throw new WorkflowConcurrencyException("The workflow changed after it was loaded. Refresh before saving.");
            if (!string.Equals(current.Code, WorkflowDefinitionValidator.NormalizeCode(value.WorkflowCode), StringComparison.OrdinalIgnoreCase))
                throw new WorkflowValidationException([new("CodeImmutable", "workflow.code", "Workflow code cannot change after creation.")]);
            draftVersion = current.Draft ?? (current.Active ?? 0) + 1;
        }

        await using (var upsert = new NpgsqlCommand("""
            INSERT INTO workflow_versions (
                workflow_id, version_number, version_status, name, description, room_scope, graph_json,
                created_by, updated_by)
            SELECT w.workflow_id, @version, 'Draft', @name, @description,
                @room_scope, @graph, @user, @user
            FROM workflows w
            WHERE w.tenant_id = @tenant AND w.workflow_id = @id
            ON CONFLICT (workflow_id, version_number) DO UPDATE SET
                name = EXCLUDED.name, description = EXCLUDED.description,
                room_scope = EXCLUDED.room_scope,
                graph_json = EXCLUDED.graph_json, updated_by = EXCLUDED.updated_by,
                updated_at = now()
            """, connection, transaction))
        {
            upsert.Parameters.AddWithValue("id", workflowId);
            upsert.Parameters.AddWithValue("tenant", value.TenantId);
            upsert.Parameters.AddWithValue("version", draftVersion);
            upsert.Parameters.AddWithValue("name", value.Name.Trim());
            upsert.Parameters.AddWithValue("description", NpgsqlDbType.Text, (object?)value.Description?.Trim() ?? DBNull.Value);
            upsert.Parameters.AddWithValue("room_scope", value.RoomScope.ToString());
            upsert.Parameters.AddWithValue("graph", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(value.Graph, JsonOptions));
            upsert.Parameters.AddWithValue("user", value.ChangedBy);
            if (await upsert.ExecuteNonQueryAsync(cancellationToken) != 1)
                throw new WorkflowNotFoundException(
                    "The tenant-scoped Workflow draft could not be saved.");
        }

        await ReplaceRoomScopeAsync(
            connection, transaction, value.TenantId, workflowId, draftVersion,
            value.RoomScope, value.RoomIds, cancellationToken);

        await using (var update = new NpgsqlCommand("""
            UPDATE workflows
            SET draft_version = @version, updated_by = @user,
                updated_at = now(), row_version = row_version + 1
            WHERE tenant_id = @tenant AND workflow_id = @id
              AND (@expected IS NULL OR row_version = @expected)
            """, connection, transaction))
        {
            update.Parameters.AddWithValue("version", draftVersion);
            update.Parameters.AddWithValue("user", value.ChangedBy);
            update.Parameters.AddWithValue("tenant", value.TenantId);
            update.Parameters.AddWithValue("id", workflowId);
            update.Parameters.AddWithValue("expected", NpgsqlDbType.Bigint, (object?)value.ExpectedRowVersion ?? DBNull.Value);
            if (await update.ExecuteNonQueryAsync(cancellationToken) != 1)
                throw new WorkflowConcurrencyException("The workflow changed after it was loaded. Refresh before saving.");
        }
        var saved = await ReadAsync(
            connection, transaction, value.TenantId, workflowId, null, cancellationToken)
            ?? throw new WorkflowNotFoundException("The saved Workflow draft could not be reloaded.");
        await InsertAuditAsync(connection, transaction, value.TenantId, value.ChangedBy,
            AuditAction.WorkflowDraftSaved, "Workflow", workflowId.ToString(),
            WorkflowAuditMetadata(saved), cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return saved;
    }

    private static async ValueTask ValidateRequirementFieldsAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, SaveWorkflowCommand value,
        CancellationToken cancellationToken)
    {
        var fields = (value.Graph.Requirements?.Lists ?? []).SelectMany(list => list.Items)
            .Where(item => item.Field is not null).Select(item => item.Field!).Distinct().ToArray();
        if (fields.Length == 0) return;
        await using var query = new NpgsqlCommand("""
            SELECT d.document_type_id, f.field_id
            FROM document_types d
            JOIN document_type_fields f ON f.document_type_id = d.document_type_id
            WHERE d.tenant_id = @tenant AND d.lifecycle_status <> 'Archived'
              AND d.document_type_id = ANY(@types)
              AND NOT f.is_retired AND f.field_type <> 'AutoSequence'
            """, connection, transaction);
        query.Parameters.AddWithValue("tenant", value.TenantId);
        query.Parameters.AddWithValue("types", fields.Select(field => field.DocumentTypeId).Distinct().ToArray());
        var available = new HashSet<WorkflowRequirementField>();
        await using (var reader = await query.ExecuteReaderAsync(cancellationToken))
            while (await reader.ReadAsync(cancellationToken))
                available.Add(new(reader.GetGuid(0), reader.GetGuid(1)));
        var errors = WorkflowRequirementValidator.ValidateFields(value.Graph, available);
        if (errors.Count > 0) throw new WorkflowValidationException(errors);
    }

    public async ValueTask<WorkflowDefinition> ActivateAsync(
        string tenantId,
        Guid workflowId,
        long expectedRowVersion,
        string changedBy,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var current = await LockAsync(connection, transaction, tenantId, workflowId, cancellationToken);
        if (current.RowVersion != expectedRowVersion)
            throw new WorkflowConcurrencyException("The workflow changed after it was loaded. Refresh before activating.");
        if (current.Lifecycle == WorkflowLifecycleStatus.Archived)
            throw new InvalidOperationException("Archived workflows cannot be activated.");
        if (current.Draft is null)
            throw new InvalidOperationException("This workflow does not have a draft to activate.");

        var draft = await ReadAsync(connection, transaction, tenantId, workflowId, current.Draft, cancellationToken)
            ?? throw new WorkflowNotFoundException("Workflow draft was not found.");
        WorkflowDefinitionValidator.EnsureValid(ToCommand(draft, changedBy));
        await ValidateExternalSetupBindingsAsync(connection, transaction, ToCommand(draft, changedBy), cancellationToken);
        await ValidateRepeatConditionFieldsAsync(connection, transaction, ToCommand(draft, changedBy), cancellationToken);
        var requirementExecutionErrors = WorkflowRequirementValidator.ExecutionErrors(draft.Graph);
        if (requirementExecutionErrors.Count > 0)
            throw new WorkflowValidationException(requirementExecutionErrors);

        if (current.Active is not null)
        {
            await ExecuteVersionStatusAsync(
                connection, transaction, tenantId, workflowId, current.Active.Value, "Superseded", changedBy, cancellationToken);
        }
        await ExecuteVersionStatusAsync(
            connection, transaction, tenantId, workflowId, current.Draft.Value, "Active", changedBy, cancellationToken);

        await using var update = new NpgsqlCommand("""
            UPDATE workflows
            SET lifecycle_status = 'Active', active_version = @version, draft_version = NULL,
                updated_by = @user, updated_at = now(), row_version = row_version + 1
            WHERE tenant_id = @tenant AND workflow_id = @id AND row_version = @expected
            """, connection, transaction);
        update.Parameters.AddWithValue("version", current.Draft.Value);
        update.Parameters.AddWithValue("user", changedBy);
        update.Parameters.AddWithValue("tenant", tenantId);
        update.Parameters.AddWithValue("id", workflowId);
        update.Parameters.AddWithValue("expected", expectedRowVersion);
        if (await update.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new WorkflowConcurrencyException("The workflow changed after it was loaded. Refresh before activating.");
        var saved = await ReadAsync(connection, transaction, tenantId, workflowId, null, cancellationToken)
            ?? throw new WorkflowNotFoundException("The activated Workflow could not be reloaded.");
        await InsertAuditAsync(connection, transaction, tenantId, changedBy,
            AuditAction.WorkflowActivated, "Workflow", workflowId.ToString(),
            WorkflowAuditMetadata(saved), cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return saved;
    }

    public async ValueTask<WorkflowDefinition> ArchiveAsync(
        string tenantId,
        Guid workflowId,
        long expectedRowVersion,
        string changedBy,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var current = await LockAsync(connection, transaction, tenantId, workflowId, cancellationToken);
        if (current.RowVersion != expectedRowVersion)
            throw new WorkflowConcurrencyException("The workflow changed after it was loaded. Refresh before archiving.");
        if (current.Lifecycle == WorkflowLifecycleStatus.Archived)
            throw new InvalidOperationException("This workflow is already archived.");
        await using var update = new NpgsqlCommand("""
            UPDATE workflows SET lifecycle_status = 'Archived', updated_by = @user,
                updated_at = now(), row_version = row_version + 1
            WHERE tenant_id = @tenant AND workflow_id = @id AND row_version = @expected
            """, connection, transaction);
        update.Parameters.AddWithValue("user", changedBy);
        update.Parameters.AddWithValue("tenant", tenantId);
        update.Parameters.AddWithValue("id", workflowId);
        update.Parameters.AddWithValue("expected", expectedRowVersion);
        if (await update.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new WorkflowConcurrencyException("The workflow changed after it was loaded. Refresh before archiving.");
        var saved = await ReadAsync(connection, transaction, tenantId, workflowId, null, cancellationToken)
            ?? throw new WorkflowNotFoundException("The archived Workflow could not be reloaded.");
        await InsertAuditAsync(connection, transaction, tenantId, changedBy,
            AuditAction.WorkflowArchived, "Workflow", workflowId.ToString(),
            WorkflowAuditMetadata(saved), cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return saved;
    }

    public async ValueTask<DocumentTypeWorkflowAssignment> AssignToDocumentTypeAsync(
        string tenantId,
        Guid documentTypeId,
        Guid workflowId,
        int workflowVersionNumber,
        string changedBy,
        CancellationToken cancellationToken = default)
    {
        var documentType = await new PostgreSqlDocumentTypeRepository(dataSource).FindAsync(
            tenantId, documentTypeId, cancellationToken)
            ?? throw new WorkflowValidationException([
                new("AssignmentDocumentTypeMissing", "assignment.documentTypeId",
                    "Choose an available Document Type.")
            ]);
        await using (var graphCommand = dataSource.CreateCommand("""
            SELECT v.graph_json
            FROM workflows w
            JOIN workflow_versions v ON v.workflow_id = w.workflow_id
              AND v.version_number = @version AND v.version_status = 'Active'
            WHERE w.tenant_id = @tenant AND w.workflow_id = @workflow
              AND w.lifecycle_status = 'Active'
            """))
        {
            graphCommand.Parameters.AddWithValue("tenant", tenantId);
            graphCommand.Parameters.AddWithValue("workflow", workflowId);
            graphCommand.Parameters.AddWithValue("version", workflowVersionNumber);
            var json = await graphCommand.ExecuteScalarAsync(cancellationToken) as string;
            if (json is null)
                throw new WorkflowValidationException([
                    new("AssignmentWorkflowVersionMissing", "assignment.workflowVersionNumber",
                        "Choose an active Workflow version.")
                ]);
            var graph = JsonSerializer.Deserialize<WorkflowGraphDefinition>(json, JsonOptions)
                ?? throw new WorkflowRuntimeException("WorkflowGraphInvalid",
                    "The activated Workflow graph could not be read.");
            ValidateDocumentTypeCompatibility(documentType, graph);
        }

        const string sql = """
            INSERT INTO document_type_workflow_assignments (
                document_type_id, workflow_id, workflow_version_number, assigned_by)
            SELECT d.document_type_id, v.workflow_id, v.version_number, @user
            FROM document_types d
            JOIN workflows w ON w.tenant_id = d.tenant_id AND w.workflow_id = @workflow_id
            JOIN workflow_versions v ON v.workflow_id = w.workflow_id
             AND v.version_number = @version AND v.version_status = 'Active'
            WHERE d.tenant_id = @tenant AND d.document_type_id = @document_type_id
              AND d.lifecycle_status <> 'Archived' AND w.lifecycle_status = 'Active'
              AND v.room_scope <> 'OrganizationTemplate'
              AND (
                    v.room_scope = 'AllRooms'
                    OR (
                        d.room_scope = 'SelectedRooms'
                        AND v.room_scope = 'SelectedRooms'
                        AND NOT EXISTS (
                            SELECT 1
                            FROM document_type_rooms dr
                            WHERE dr.document_type_id = d.document_type_id
                              AND NOT EXISTS (
                                  SELECT 1
                                  FROM workflow_version_rooms wr
                                  WHERE wr.workflow_id = v.workflow_id
                                    AND wr.version_number = v.version_number
                                    AND wr.room_id = dr.room_id
                              )
                        )
                    )
              )
            ON CONFLICT (document_type_id, workflow_id) DO UPDATE SET
                workflow_version_number = EXCLUDED.workflow_version_number,
                assigned_by = EXCLUDED.assigned_by,
                assigned_at = now()
            """;
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("document_type_id", documentTypeId);
        command.Parameters.AddWithValue("workflow_id", workflowId);
        command.Parameters.AddWithValue("version", workflowVersionNumber);
        command.Parameters.AddWithValue("user", changedBy);
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new WorkflowValidationException([
                new("AssignmentInvalid", "assignment", "Use an active workflow version with room availability compatible with this non-archived document type.")
            ]);
        await InsertAuditAsync(connection, transaction, tenantId, changedBy,
            AuditAction.DocumentTypeWorkflowAssigned, "DocumentType", documentTypeId.ToString(),
            new Dictionary<string, string>
            {
                ["workflowId"] = workflowId.ToString(),
                ["workflowVersion"] = workflowVersionNumber.ToString()
            }, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return (await ListDocumentTypeAssignmentsAsync(tenantId, documentTypeId, cancellationToken))
            .Single(item => item.WorkflowId == workflowId);
    }

    private static void ValidateDocumentTypeCompatibility(
        DocumentTypeDefinition documentType,
        WorkflowGraphDefinition graph)
    {
        var fields = documentType.Fields.Where(field => !field.IsRetired)
            .ToDictionary(field => field.FieldKey, StringComparer.OrdinalIgnoreCase);
        var errors = new List<WorkflowValidationError>();
        foreach (var node in graph.Nodes)
        {
            var references = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (node.NodeType == WorkflowNodeType.SetMetadata &&
                node.Configuration.GetValueOrDefault("fieldKey")?.Trim() is { Length: > 0 } fieldKey)
                references.Add(fieldKey);
            if (node.NodeType == WorkflowNodeType.SetMetadata
                && node.Configuration.GetValueOrDefault("fieldExpressionJson")?.Trim() is { Length: > 0 } expression)
            {
                try
                {
                    var numericTypes = new[] { DocumentMetadataFieldType.Number, DocumentMetadataFieldType.Currency };
                    foreach (var sourceFieldKey in WorkflowMetadataExpression.ReferencedFields(expression))
                    {
                        references.Add(sourceFieldKey);
                        if (fields.TryGetValue(sourceFieldKey, out var sourceField)
                            && !numericTypes.Contains(sourceField.FieldType))
                            errors.Add(new("WorkflowMetadataExpressionFieldTypeInvalid",
                                $"graph.nodes.{node.NodeKey}.configuration.fieldExpressionJson",
                                $"Calculated metadata source field '{sourceFieldKey}' must use Number or Currency."));
                    }
                    var targetFieldKey = node.Configuration.GetValueOrDefault("fieldKey")?.Trim();
                    if (targetFieldKey is not null && fields.TryGetValue(targetFieldKey, out var expressionTarget)
                        && !numericTypes.Contains(expressionTarget.FieldType))
                        errors.Add(new("WorkflowMetadataExpressionTargetTypeInvalid",
                            $"graph.nodes.{node.NodeKey}.configuration.fieldKey",
                            $"Calculated metadata target field '{targetFieldKey}' must use Number or Currency."));
                }
                catch (WorkflowMetadataExpressionException exception)
                {
                    errors.Add(new("WorkflowMetadataExpressionInvalid",
                        $"graph.nodes.{node.NodeKey}.configuration.fieldExpressionJson", exception.Message));
                }
            }
            IReadOnlyList<WorkflowStageFieldPolicy> policies = [];
            try
            {
                policies = WorkflowStageFieldPolicyParser.Parse(
                    node.Configuration.GetValueOrDefault("fieldPoliciesJson"));
                foreach (var policy in policies) references.Add(policy.FieldKey);
            }
            catch (WorkflowStagePolicyException exception)
            {
                errors.Add(new("WorkflowStageFieldPolicyInvalid", $"graph.nodes.{node.NodeKey}", exception.Message));
            }
            if (node.NodeType == WorkflowNodeType.ExternalRequest &&
                string.Equals(node.Configuration.GetValueOrDefault("requestKind"), "Information", StringComparison.Ordinal) &&
                WorkflowExternalInformationSchema.TryParse(
                    node.Configuration.GetValueOrDefault("informationFieldsJson"), out var informationFields, out _))
                foreach (var mapping in informationFields) references.Add(mapping.TargetFieldKey);

            if (node.NodeType == WorkflowNodeType.InsuranceClaimDecision)
            {
                var mappings = new (string ConfigurationKey, string DefaultFieldKey,
                    string Purpose, DocumentMetadataFieldType[] AllowedTypes)[]
                {
                    ("claimIdFieldKey", "insurance.claimId", "claim identifier",
                        [DocumentMetadataFieldType.Text, DocumentMetadataFieldType.Select,
                         DocumentMetadataFieldType.AutoSequence]),
                    ("policyInForceFieldKey", "insurance.policyInForce", "policy-in-force flag",
                        [DocumentMetadataFieldType.Checkbox]),
                    ("coverageConfirmedFieldKey", "insurance.coverageConfirmed", "coverage-confirmed flag",
                        [DocumentMetadataFieldType.Checkbox]),
                    ("duplicateScoreFieldKey", "insurance.duplicateScore", "duplicate score",
                        [DocumentMetadataFieldType.Number]),
                    ("fraudScoreFieldKey", "insurance.fraudRiskScore", "fraud-risk score",
                        [DocumentMetadataFieldType.Number]),
                    ("requestedReserveAmountFieldKey", "insurance.requestedReserve", "requested reserve",
                        [DocumentMetadataFieldType.Number, DocumentMetadataFieldType.Currency]),
                    ("reserveAuthorityAmountFieldKey", "insurance.reserveAuthority", "reserve authority",
                        [DocumentMetadataFieldType.Number, DocumentMetadataFieldType.Currency]),
                    ("requestedPaymentAmountFieldKey", "insurance.requestedPayment", "requested payment",
                        [DocumentMetadataFieldType.Number, DocumentMetadataFieldType.Currency]),
                    ("paymentAuthorityAmountFieldKey", "insurance.paymentAuthority", "payment authority",
                        [DocumentMetadataFieldType.Number, DocumentMetadataFieldType.Currency]),
                    ("currencyFieldKey", "insurance.currency", "currency code",
                        [DocumentMetadataFieldType.Text, DocumentMetadataFieldType.Select]),
                    ("claimStatusFieldKey", "insurance.claimStatus", "claim status",
                        [DocumentMetadataFieldType.Text, DocumentMetadataFieldType.Select]),
                    ("businessApprovalReferenceFieldKey", "insurance.businessApprovalReference",
                        "business approval reference",
                        [DocumentMetadataFieldType.Text, DocumentMetadataFieldType.MultilineText,
                         DocumentMetadataFieldType.AutoSequence])
                };
                foreach (var mapping in mappings)
                {
                    var configuredFieldKey = node.Configuration
                        .GetValueOrDefault(mapping.ConfigurationKey)?.Trim();
                    var mappedFieldKey = string.IsNullOrWhiteSpace(configuredFieldKey)
                        ? mapping.DefaultFieldKey : configuredFieldKey;
                    if (!string.IsNullOrWhiteSpace(configuredFieldKey)) references.Add(mappedFieldKey);
                    if (fields.TryGetValue(mappedFieldKey, out var mappedField)
                        && !mapping.AllowedTypes.Contains(mappedField.FieldType))
                        errors.Add(new("WorkflowInsuranceDecisionFieldTypeInvalid",
                            $"graph.nodes.{node.NodeKey}.configuration.{mapping.ConfigurationKey}",
                            $"The {mapping.Purpose} field '{mappedFieldKey}' must use one of: {string.Join(", ", mapping.AllowedTypes)}."));
                }
            }

            if (node.NodeType is WorkflowNodeType.IntegrationAction or WorkflowNodeType.WebhookApiCall)
            {
                var operation = node.Configuration.GetValueOrDefault(
                    node.NodeType == WorkflowNodeType.IntegrationAction
                        ? "actionKey" : "operationKey")?.Trim();
                if (operation is not null && InsuranceConnectorContract.OperationCodes.Contains(operation))
                    ValidateInsuranceIntegrationMappings(node, operation, fields, references, errors);
            }

            foreach (var reference in references.Where(reference => !fields.ContainsKey(reference)))
                errors.Add(new("WorkflowDocumentFieldMissing", $"graph.nodes.{node.NodeKey}",
                    $"Document field '{reference}' is not active on Document Type '{documentType.Name}'."));
            if (node.NodeType == WorkflowNodeType.SetMetadata
                && string.IsNullOrWhiteSpace(node.Configuration.GetValueOrDefault("fieldExpressionJson"))
                && fields.TryGetValue(
                    node.Configuration.GetValueOrDefault("fieldKey")?.Trim() ?? string.Empty, out var target))
                ValidateConfiguredValue(node, target,
                    node.Configuration.GetValueOrDefault("fieldValue") ?? string.Empty, errors);
            foreach (var policy in policies.Where(policy => !string.IsNullOrWhiteSpace(policy.DefaultValue)))
                if (fields.TryGetValue(policy.FieldKey, out var policyTarget))
                    ValidateConfiguredValue(node, policyTarget, policy.DefaultValue!, errors);
        }
        if (errors.Count > 0) throw new WorkflowValidationException(errors);
    }

    private static void ValidateInsuranceIntegrationMappings(
        WorkflowNodeDefinition node,
        string operation,
        IReadOnlyDictionary<string, DocumentMetadataFieldDefinition> fields,
        ISet<string> references,
        ICollection<WorkflowValidationError> errors)
    {
        var textTypes = new[] { DocumentMetadataFieldType.Text, DocumentMetadataFieldType.Select,
            DocumentMetadataFieldType.AutoSequence };
        var dateTypes = new[] { DocumentMetadataFieldType.Date };
        var amountTypes = new[] { DocumentMetadataFieldType.Number, DocumentMetadataFieldType.Currency };
        var mappings = new List<(string Key, string Default, string Purpose,
            DocumentMetadataFieldType[] Types, bool Required)>();
        void Add(string key, string defaultField, string purpose,
            DocumentMetadataFieldType[] types, bool required = true) =>
            mappings.Add((key, defaultField, purpose, types, required));

        switch (operation)
        {
            case InsuranceConnectorContract.FindPolicy:
                var hasConfiguredLookupIdentifier = new[] { "policyNumberFieldKey",
                        "insuredExternalIdFieldKey", "claimantExternalIdFieldKey" }
                    .Any(key => !string.IsNullOrWhiteSpace(
                        node.Configuration.GetValueOrDefault(key)));
                Add("policyNumberFieldKey", "insurance.policyNumber", "policy number", textTypes,
                    !hasConfiguredLookupIdentifier);
                Add("lossDateFieldKey", "insurance.lossDate", "loss date", dateTypes);
                Add("insuredExternalIdFieldKey", "insurance.insuredExternalId", "insured external identifier", textTypes, false);
                Add("claimantExternalIdFieldKey", "insurance.claimantExternalId", "claimant external identifier", textTypes, false);
                break;
            case InsuranceConnectorContract.ValidatePolicyCoverage:
            case InsuranceConnectorContract.FindDuplicateClaims:
                Add("policyIdFieldKey", "insurance.policyId", "policy identifier", textTypes);
                Add("lossDateFieldKey", "insurance.lossDate", "loss date", dateTypes);
                Add("lossTypeFieldKey", "insurance.lossType", "loss type", textTypes);
                Add("jurisdictionFieldKey", "insurance.jurisdiction", "jurisdiction", textTypes, false);
                break;
            case InsuranceConnectorContract.GetClaimFinancials:
                Add("claimIdFieldKey", "insurance.claimId", "claim identifier", textTypes);
                break;
            case InsuranceConnectorContract.CreateClaim:
                Add("policyIdFieldKey", "insurance.policyId", "policy identifier", textTypes);
                Add("lossDateFieldKey", "insurance.lossDate", "loss date", dateTypes);
                Add("lossTypeFieldKey", "insurance.lossType", "loss type", textTypes);
                Add("jurisdictionFieldKey", "insurance.jurisdiction", "jurisdiction", textTypes, false);
                break;
            case InsuranceConnectorContract.UpdateClaimStatus:
                Add("claimIdFieldKey", "insurance.claimId", "claim identifier", textTypes);
                Add("currentStatusFieldKey", "insurance.claimStatus", "current claim status", textTypes);
                Add("targetStatusFieldKey", "insurance.targetClaimStatus", "target claim status", textTypes);
                Add("approvalReferenceFieldKey", "insurance.businessApprovalReference",
                    "business approval reference override", textTypes, false);
                break;
            case InsuranceConnectorContract.SubmitApprovedPaymentInstruction:
                Add("claimIdFieldKey", "insurance.claimId", "claim identifier", textTypes);
                Add("approvalReferenceFieldKey", "insurance.businessApprovalReference", "business approval reference", textTypes);
                Add("amountFieldKey", "insurance.requestedPayment", "payment amount", amountTypes);
                Add("currencyFieldKey", "insurance.currency", "currency code", textTypes);
                Add("payeeExternalIdFieldKey", "insurance.payeeExternalId", "payee external identifier", textTypes);
                Add("paymentMethodCodeFieldKey", "insurance.paymentMethodCode", "payment method code", textTypes);
                break;
            case InsuranceConnectorContract.GetPaymentStatus:
                Add("claimIdFieldKey", "insurance.claimId", "claim identifier", textTypes);
                Add("paymentIdFieldKey", "insurance.paymentId", "payment identifier", textTypes);
                break;
        }

        foreach (var mapping in mappings)
        {
            var configured = node.Configuration.GetValueOrDefault(mapping.Key)?.Trim();
            if (!mapping.Required && string.IsNullOrWhiteSpace(configured)) continue;
            var fieldKey = string.IsNullOrWhiteSpace(configured) ? mapping.Default : configured;
            references.Add(fieldKey);
            if (fields.TryGetValue(fieldKey, out var field) && !mapping.Types.Contains(field.FieldType))
                errors.Add(new("WorkflowInsuranceIntegrationFieldTypeInvalid",
                    $"graph.nodes.{node.NodeKey}.configuration.{mapping.Key}",
                    $"The {mapping.Purpose} field '{fieldKey}' must use one of: {string.Join(", ", mapping.Types)}."));
        }
    }

    private static void ValidateConfiguredValue(
        WorkflowNodeDefinition node,
        DocumentMetadataFieldDefinition field,
        string value,
        List<WorkflowValidationError> errors)
    {
        if (field.FieldType == DocumentMetadataFieldType.AutoSequence)
        {
            errors.Add(new("WorkflowDocumentFieldReadOnly", $"graph.nodes.{node.NodeKey}",
                $"Document field '{field.FieldKey}' is an AutoSequence field and cannot be updated by Workflow."));
            return;
        }
        var json = field.FieldType switch
        {
            DocumentMetadataFieldType.Number or DocumentMetadataFieldType.Currency => value.Trim(),
            DocumentMetadataFieldType.Checkbox => value.Trim().ToLowerInvariant(),
            DocumentMetadataFieldType.MultiSelect => JsonSerializer.Serialize(
                value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)),
            _ => JsonSerializer.Serialize(value.Trim())
        };
        try
        {
            _ = DocumentMetadataValueValidator.Validate(
                documentTypeForField(field), [new(field.FieldKey, json)], requireRequiredFields: false);
        }
        catch (DocumentMetadataValidationException exception)
        {
            errors.Add(new("WorkflowDocumentFieldValueInvalid", $"graph.nodes.{node.NodeKey}", exception.Message));
        }

        static DocumentTypeDefinition documentTypeForField(DocumentMetadataFieldDefinition field) =>
            new(Guid.Empty, string.Empty, "validation", DocumentTypeLifecycleStatus.Active, 0,
                "Validation", null, null, DocumentTypeRoomScope.AllRooms, null, true, null, null,
                [], [field], DateTimeOffset.MinValue, DateTimeOffset.MinValue);
    }

    public async ValueTask<IReadOnlyList<DocumentTypeWorkflowAssignment>> ListDocumentTypeAssignmentsAsync(
        string tenantId,
        Guid documentTypeId,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT a.document_type_id, a.workflow_id, a.workflow_version_number, v.name,
                   v.graph_json, a.assigned_at
            FROM document_type_workflow_assignments a
            JOIN document_types d ON d.document_type_id = a.document_type_id
            JOIN workflows w ON w.workflow_id = a.workflow_id
            JOIN workflow_versions v ON v.workflow_id = a.workflow_id
             AND v.version_number = a.workflow_version_number
            WHERE d.tenant_id = @tenant AND d.document_type_id = @document_type_id
              AND w.tenant_id = @tenant
              AND w.lifecycle_status = 'Active' AND v.version_status = 'Active'
            ORDER BY lower(v.name), a.workflow_id
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("document_type_id", documentTypeId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var result = new List<DocumentTypeWorkflowAssignment>();
        while (await reader.ReadAsync(cancellationToken))
        {
            var graph = JsonSerializer.Deserialize<WorkflowGraphDefinition>(reader.GetString(4), JsonOptions)
                ?? throw new WorkflowRuntimeException("WorkflowGraphInvalid", "The activated workflow graph could not be read.");
            var trigger = WorkflowTriggerPolicy.FromGraph(graph);
            result.Add(new(reader.GetGuid(0), reader.GetGuid(1), reader.GetInt32(2), reader.GetString(3),
                trigger.Mode, trigger.Summary, trigger.ManualStartPermission,
                reader.GetFieldValue<DateTimeOffset>(5)));
        }
        return result;
    }

    public async ValueTask<IReadOnlyList<WorkflowBlockTemplate>> ListBlockTemplatesAsync(
        string tenantId,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT template_id, tenant_id, template_code, name, description, version,
                   definition_json, created_by, created_at
            FROM workflow_block_templates
            WHERE tenant_id = @tenant
            ORDER BY lower(name), version DESC
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var result = new List<WorkflowBlockTemplate>();
        while (await reader.ReadAsync(cancellationToken))
        {
            var content = JsonSerializer.Deserialize<WorkflowBlockTemplateContent>(reader.GetString(6), JsonOptions)
                ?? throw new WorkflowRuntimeException("WorkflowBlockTemplateInvalid", "A reusable block could not be read.");
            result.Add(new(reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4), reader.GetInt32(5), content,
                reader.GetString(7), reader.GetFieldValue<DateTimeOffset>(8)));
        }
        return result;
    }

    public async ValueTask<WorkflowBlockTemplate> CreateBlockTemplateAsync(
        SaveWorkflowBlockTemplateCommand value,
        CancellationToken cancellationToken = default)
    {
        WorkflowBlockTemplateValidator.EnsureValid(value);
        var templateId = Guid.NewGuid();
        var code = WorkflowDefinitionValidator.NormalizeCode(value.TemplateCode);
        const string sql = """
            INSERT INTO workflow_block_templates (
                template_id, tenant_id, template_code, name, description, version,
                definition_json, created_by)
            VALUES (@id, @tenant, @code, @name, @description, 1, @definition, @user)
            RETURNING created_at
            """;
        try
        {
            await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            await using var command = new NpgsqlCommand(sql, connection, transaction);
            command.Parameters.AddWithValue("id", templateId);
            command.Parameters.AddWithValue("tenant", value.TenantId);
            command.Parameters.AddWithValue("code", code);
            command.Parameters.AddWithValue("name", value.Name.Trim());
            command.Parameters.AddWithValue("description", NpgsqlDbType.Text,
                string.IsNullOrWhiteSpace(value.Description) ? DBNull.Value : value.Description.Trim());
            command.Parameters.AddWithValue("definition", NpgsqlDbType.Jsonb,
                JsonSerializer.Serialize(value.Content, JsonOptions));
            command.Parameters.AddWithValue("user", value.ChangedBy);
            var createdAt = (DateTimeOffset)(await command.ExecuteScalarAsync(cancellationToken)
                ?? throw new InvalidOperationException("The reusable block was not created."));
            await InsertAuditAsync(connection, transaction, value.TenantId, value.ChangedBy,
                "workflow.block-template.created", "WorkflowBlockTemplate", templateId.ToString(),
                new Dictionary<string, string>
                {
                    ["templateCode"] = code,
                    ["version"] = "1",
                    ["nodeCount"] = value.Content.Nodes.Count.ToString()
                }, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new(templateId, value.TenantId, code, value.Name.Trim(), value.Description?.Trim(), 1,
                value.Content, value.ChangedBy, createdAt);
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            throw new WorkflowValidationException([
                new("BlockCodeDuplicate", "templateCode", "A reusable block with this code already exists. Choose another name.")
            ]);
        }
    }

    private static async ValueTask<WorkflowDefinition?> ReadAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        string tenantId,
        Guid workflowId,
        int? version,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            SELECT w.workflow_id, w.tenant_id, w.workflow_code, w.lifecycle_status,
                   w.active_version, w.draft_version, w.row_version,
                   v.version_number, v.version_status, v.name, v.description, v.room_scope, v.graph_json,
                   v.created_at, v.updated_at
            FROM workflows w
            JOIN workflow_versions v ON v.workflow_id = w.workflow_id
             AND v.version_number = COALESCE(@version, w.draft_version, w.active_version)
            WHERE w.tenant_id = @tenant AND w.workflow_id = @id
            """, connection, transaction);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("id", workflowId);
        command.Parameters.AddWithValue("version", NpgsqlDbType.Integer, (object?)version ?? DBNull.Value);
        WorkflowDefinition header;
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            if (!await reader.ReadAsync(cancellationToken)) return null;
            header = new(
                WorkflowId: reader.GetGuid(0),
                TenantId: reader.GetString(1),
                WorkflowCode: reader.GetString(2),
                Name: reader.GetString(9),
                Description: reader.IsDBNull(10) ? null : reader.GetString(10),
                LifecycleStatus: Enum.Parse<WorkflowLifecycleStatus>(reader.GetString(3)),
                ActiveVersion: reader.IsDBNull(4) ? null : reader.GetInt32(4),
                DraftVersion: reader.IsDBNull(5) ? null : reader.GetInt32(5),
                RowVersion: reader.GetInt64(6),
                VersionNumber: reader.GetInt32(7),
                VersionStatus: Enum.Parse<WorkflowVersionStatus>(reader.GetString(8)),
                RoomScope: Enum.Parse<WorkflowRoomScope>(reader.GetString(11)),
                RoomIds: [],
                Graph: JsonSerializer.Deserialize<WorkflowGraphDefinition>(reader.GetString(12), JsonOptions)
                    ?? new([], []),
                CreatedAt: reader.GetFieldValue<DateTimeOffset>(13),
                UpdatedAt: reader.GetFieldValue<DateTimeOffset>(14));
        }

        await using var roomsCommand = new NpgsqlCommand("""
            SELECT room_id
            FROM workflow_version_rooms
            WHERE workflow_id = @id AND version_number = @version
              AND EXISTS (SELECT 1 FROM workflows w
                  WHERE w.tenant_id = @tenant
                    AND w.workflow_id = workflow_version_rooms.workflow_id)
            ORDER BY room_id
            """, connection, transaction);
        roomsCommand.Parameters.AddWithValue("id", workflowId);
        roomsCommand.Parameters.AddWithValue("tenant", tenantId);
        roomsCommand.Parameters.AddWithValue("version", header.VersionNumber);
        await using var roomsReader = await roomsCommand.ExecuteReaderAsync(cancellationToken);
        var roomIds = new List<Guid>();
        while (await roomsReader.ReadAsync(cancellationToken))
            roomIds.Add(roomsReader.GetGuid(0));

        return header with { RoomIds = roomIds };
    }

    private static async ValueTask<(string Code, int? Active, int? Draft, WorkflowLifecycleStatus Lifecycle, long RowVersion)> LockAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid workflowId,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            SELECT workflow_code, active_version, draft_version, lifecycle_status, row_version
            FROM workflows WHERE tenant_id = @tenant AND workflow_id = @id FOR UPDATE
            """, connection, transaction);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("id", workflowId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) throw new WorkflowNotFoundException("Workflow was not found.");
        return (
            reader.GetString(0),
            reader.IsDBNull(1) ? null : reader.GetInt32(1),
            reader.IsDBNull(2) ? null : reader.GetInt32(2),
            Enum.Parse<WorkflowLifecycleStatus>(reader.GetString(3)),
            reader.GetInt64(4));
    }

    private static async ValueTask ExecuteVersionStatusAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid workflowId,
        int version,
        string status,
        string changedBy,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            UPDATE workflow_versions SET version_status = @status, updated_by = @user, updated_at = now()
            WHERE workflow_id = @id AND version_number = @version
              AND EXISTS (SELECT 1 FROM workflows w
                  WHERE w.tenant_id = @tenant
                    AND w.workflow_id = workflow_versions.workflow_id)
            """, connection, transaction);
        command.Parameters.AddWithValue("status", status);
        command.Parameters.AddWithValue("user", changedBy);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("id", workflowId);
        command.Parameters.AddWithValue("version", version);
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new WorkflowNotFoundException(
                "The tenant-scoped Workflow version could not be updated.");
    }

    private static async ValueTask ReplaceRoomScopeAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid workflowId,
        int version,
        WorkflowRoomScope roomScope,
        IReadOnlyList<Guid> roomIds,
        CancellationToken cancellationToken)
    {
        await using (var delete = new NpgsqlCommand("""
            DELETE FROM workflow_version_rooms room
            USING workflows workflow
            WHERE room.workflow_id = @id AND room.version_number = @version
              AND workflow.tenant_id = @tenant
              AND workflow.workflow_id = room.workflow_id
            """, connection, transaction))
        {
            delete.Parameters.AddWithValue("id", workflowId);
            delete.Parameters.AddWithValue("tenant", tenantId);
            delete.Parameters.AddWithValue("version", version);
            await delete.ExecuteNonQueryAsync(cancellationToken);
        }

        if (roomScope != WorkflowRoomScope.SelectedRooms) return;

        foreach (var roomId in roomIds.Distinct())
        {
            await using var insert = new NpgsqlCommand("""
                INSERT INTO workflow_version_rooms (workflow_id, version_number, room_id)
                SELECT workflow.workflow_id, @version, r.room_id
                FROM rooms r
                JOIN workflows workflow ON workflow.tenant_id = r.tenant_id
                 AND workflow.workflow_id = @id
                WHERE r.tenant_id = @tenant AND r.room_id = @room_id
                """, connection, transaction);
            insert.Parameters.AddWithValue("id", workflowId);
            insert.Parameters.AddWithValue("version", version);
            insert.Parameters.AddWithValue("tenant", tenantId);
            insert.Parameters.AddWithValue("room_id", roomId);
            if (await insert.ExecuteNonQueryAsync(cancellationToken) != 1)
                throw new WorkflowValidationException([
                    new("RoomInvalid", "workflow.roomIds", "Every selected room must belong to this organization.")
                ]);
        }
    }

    private static IReadOnlyDictionary<string, string> WorkflowAuditMetadata(WorkflowDefinition value)
        => new Dictionary<string, string>
        {
            ["workflowCode"] = value.WorkflowCode,
            ["version"] = value.VersionNumber.ToString(),
            ["versionStatus"] = value.VersionStatus.ToString(),
            ["lifecycleStatus"] = value.LifecycleStatus.ToString(),
            ["rowVersion"] = value.RowVersion.ToString()
        };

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

    private static SaveWorkflowCommand ToCommand(WorkflowDefinition value, string changedBy)
        => new(value.WorkflowId, value.TenantId, value.WorkflowCode, value.Name, value.Description,
            value.RoomScope, value.RoomIds, value.Graph, value.RowVersion, changedBy);
}
