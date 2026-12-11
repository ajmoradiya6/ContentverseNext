using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Net;
using Contentverse.Modules.Audit;
using Contentverse.Modules.Configuration;
using Contentverse.Modules.DocumentTypes;
using Contentverse.Modules.Workflows;
using Npgsql;
using NpgsqlTypes;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed partial class PostgreSqlUnifiedDocumentWorkflowRepository(
    NpgsqlDataSource dataSource,
    IWorkflowCapabilityProtector capabilityProtector)
    : IUnifiedDocumentWorkflowRepository
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public PostgreSqlUnifiedDocumentWorkflowRepository(string connectionString)
        : this(NpgsqlDataSource.Create(connectionString)) { }

    public PostgreSqlUnifiedDocumentWorkflowRepository(NpgsqlDataSource dataSource)
        : this(dataSource, new EphemeralWorkflowCapabilityProtector()) { }

    public async ValueTask<UnifiedDocumentWorkflowWork?> FindForDocumentAsync(
        string tenantId, Guid documentId, CancellationToken cancellationToken = default)
    {
        await using (var exists = dataSource.CreateCommand(
            "SELECT EXISTS (SELECT 1 FROM documents WHERE tenant_id = @tenant AND document_id = @document)"))
        {
            exists.Parameters.AddWithValue("tenant", tenantId);
            exists.Parameters.AddWithValue("document", documentId);
            if (!(bool)(await exists.ExecuteScalarAsync(cancellationToken) ?? false)) return null;
        }

        var projection = await FindProjectionAsync(tenantId, documentId, cancellationToken);
        var participants = await ListParticipantsAsync(tenantId, documentId, cancellationToken);
        var evidence = await ListEvidenceAsync(tenantId, documentId, cancellationToken);
        var requests = await ListRequestsAsync(tenantId, documentId, cancellationToken);
        var communications = await ListCommunicationsAsync(tenantId, documentId, cancellationToken);
        var supportingFiles = await ListSupportingFilesAsync(tenantId, documentId, cancellationToken);
        return new(projection, participants, evidence, requests, communications, supportingFiles);
    }

    public async ValueTask<WorkflowDocumentParticipant> SaveParticipantAsync(
        SaveWorkflowParticipantCommand value, CancellationToken cancellationToken = default)
    {
        UnifiedDocumentWorkflowValidator.EnsureValid(value);
        var participantId = value.ParticipantId ?? Guid.NewGuid();
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await EnsureDocumentContextAsync(connection, transaction, value.TenantId, value.DocumentId,
            value.WorkflowInstanceId, cancellationToken);

        var current = await LockParticipantAsync(connection, transaction, value.TenantId,
            participantId, cancellationToken);
        if (value.ParticipantId is null && current is not null)
            throw new UnifiedDocumentWorkflowConcurrencyException("The participant already exists.");
        if (value.ParticipantId is not null && current is null)
            throw new UnifiedDocumentWorkflowNotFoundException("The participant was not found.");
        if (current is not null && current.RowVersion != value.ExpectedRowVersion)
            throw new UnifiedDocumentWorkflowConcurrencyException(
                "The participant changed after it was loaded. Refresh and try again.");

        if (current is null)
        {
            await using var insert = new NpgsqlCommand("""
                INSERT INTO workflow_document_participants (
                    participant_id, tenant_id, document_id, workflow_instance_id,
                    role_code, role_name, participant_type, display_name, organization_name,
                    preferred_channel, language_code, time_zone_id, verification_status,
                    consent_status, communication_restrictions_json, source_type,
                    source_reference, created_by, updated_by)
                VALUES (@id, @tenant, @document, @instance, @role_code, @role_name,
                    @participant_type, @display_name, @organization_name, @preferred_channel,
                    @language_code, @time_zone_id, @verification_status, @consent_status,
                    @restrictions, @source_type, @source_reference, @actor, @actor)
                """, connection, transaction);
            AddParticipantParameters(insert, value, participantId);
            await insert.ExecuteNonQueryAsync(cancellationToken);
        }
        else
        {
            await using var update = new NpgsqlCommand("""
                UPDATE workflow_document_participants SET
                    workflow_instance_id = @instance, role_code = @role_code,
                    role_name = @role_name, participant_type = @participant_type,
                    display_name = @display_name, organization_name = @organization_name,
                    preferred_channel = @preferred_channel, language_code = @language_code,
                    time_zone_id = @time_zone_id, verification_status = @verification_status,
                    consent_status = @consent_status,
                    communication_restrictions_json = @restrictions,
                    source_type = @source_type, source_reference = @source_reference,
                    is_active = true, row_version = row_version + 1,
                    updated_by = @actor, updated_at = now()
                WHERE tenant_id = @tenant AND document_id = @document
                  AND participant_id = @id AND row_version = @expected
                """, connection, transaction);
            AddParticipantParameters(update, value, participantId);
            update.Parameters.AddWithValue("expected", value.ExpectedRowVersion!.Value);
            if (await update.ExecuteNonQueryAsync(cancellationToken) != 1)
                throw new UnifiedDocumentWorkflowConcurrencyException(
                    "The participant changed after it was loaded. Refresh and try again.");
        }

        await SaveContactPointsAsync(connection, transaction, value, participantId,
            value.ContactPoints, cancellationToken);
        var nextVersion = current is null ? 1 : current.RowVersion + 1;
        await InsertParticipantHistoryAsync(connection, transaction, value, participantId,
            current, nextVersion, cancellationToken);
        await QueueProjectionEventAsync(connection, transaction, value.TenantId, value.DocumentId,
            "ParticipantChanged", participantId, nextVersion, cancellationToken);
        await InsertAuditAsync(connection, transaction, value.TenantId, value.ChangedBy,
            AuditAction.WorkflowParticipantSaved, "WorkflowParticipant", participantId,
            value.DocumentId, value.WorkflowInstanceId, value.NodeId,
            new Dictionary<string, string>
            {
                ["roleCode"] = value.RoleCode.Trim(),
                ["source"] = value.Source.ToString(),
                ["contactPointCount"] = value.ContactPoints.Count.ToString()
            }, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return await FindParticipantAsync(value.TenantId, participantId, cancellationToken)
            ?? throw new InvalidOperationException("Saved participant could not be loaded.");
    }

    public async ValueTask<WorkflowEvidenceRequirement> CreateEvidenceRequirementAsync(
        CreateWorkflowEvidenceRequirementCommand value, CancellationToken cancellationToken = default)
    {
        UnifiedDocumentWorkflowValidator.EnsureValid(value);
        var id = Guid.NewGuid();
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await EnsureDocumentContextAsync(connection, transaction, value.TenantId, value.DocumentId,
            value.WorkflowInstanceId, cancellationToken);
        if (value.ResponsibleParticipantId is { } participantId)
            await EnsureParticipantDocumentAsync(connection, transaction, value.TenantId,
                value.DocumentId, participantId, cancellationToken);

        await using (var insert = new NpgsqlCommand("""
            INSERT INTO workflow_evidence_requirements (
                evidence_requirement_id, tenant_id, document_id, workflow_instance_id,
                definition_node_id, requirement_code, label, responsible_role_code,
                responsible_participant_id, requirement_rule_json, minimum_file_count,
                maximum_file_count, accepted_media_types_json, maximum_file_size_bytes,
                destination_json, verification_policy_json, reminder_policy_json,
                correction_policy_json, state, due_at)
            VALUES (@id, @tenant, @document, @instance, @node, @code, @label, @role,
                @participant, @rule, @minimum, @maximum, @media_types, @maximum_size,
                @destination, @verification, @reminder, @correction, 'Required', @due)
            """, connection, transaction))
        {
            insert.Parameters.AddWithValue("id", id);
            insert.Parameters.AddWithValue("tenant", value.TenantId);
            insert.Parameters.AddWithValue("document", value.DocumentId);
            AddNullableGuid(insert, "instance", value.WorkflowInstanceId);
            AddNullableGuid(insert, "node", value.DefinitionNodeId);
            insert.Parameters.AddWithValue("code", value.RequirementCode.Trim());
            insert.Parameters.AddWithValue("label", value.Label.Trim());
            AddNullableText(insert, "role", value.ResponsibleRoleCode);
            AddNullableGuid(insert, "participant", value.ResponsibleParticipantId);
            AddJson(insert, "rule", value.RequirementRuleJson);
            insert.Parameters.AddWithValue("minimum", value.MinimumFileCount);
            insert.Parameters.AddWithValue("maximum", value.MaximumFileCount);
            AddJson(insert, "media_types", JsonSerializer.Serialize(value.AcceptedMediaTypes, JsonOptions));
            insert.Parameters.Add("maximum_size", NpgsqlDbType.Bigint).Value =
                (object?)value.MaximumFileSizeBytes ?? DBNull.Value;
            AddJson(insert, "destination", value.DestinationJson);
            AddJson(insert, "verification", value.VerificationPolicyJson);
            AddJson(insert, "reminder", value.ReminderPolicyJson);
            AddJson(insert, "correction", value.CorrectionPolicyJson);
            insert.Parameters.Add("due", NpgsqlDbType.TimestampTz).Value = (object?)value.DueAt ?? DBNull.Value;
            try { await insert.ExecuteNonQueryAsync(cancellationToken); }
            catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
            {
                throw new UnifiedDocumentWorkflowValidationException(
                    "An evidence requirement with this code already exists for the Workflow instance.");
            }
        }

        await QueueProjectionEventAsync(connection, transaction, value.TenantId, value.DocumentId,
            "EvidenceChanged", id, 1, cancellationToken);
        await InsertAuditAsync(connection, transaction, value.TenantId, value.ChangedBy,
            AuditAction.WorkflowEvidenceRequirementCreated, "WorkflowEvidenceRequirement", id,
            value.DocumentId, value.WorkflowInstanceId, value.DefinitionNodeId,
            new Dictionary<string, string> { ["requirementCode"] = value.RequirementCode.Trim() },
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return await FindEvidenceAsync(value.TenantId, id, cancellationToken)
            ?? throw new InvalidOperationException("Created evidence requirement could not be loaded.");
    }

    public async ValueTask<WorkflowEvidenceRequirement> TransitionEvidenceAsync(
        TransitionWorkflowEvidenceCommand value, CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        WorkflowEvidenceState current;
        Guid documentId;
        Guid? instanceId;
        await using (var query = new NpgsqlCommand("""
            SELECT document_id, workflow_instance_id, state, row_version
            FROM workflow_evidence_requirements
            WHERE tenant_id = @tenant AND document_id = @document
              AND evidence_requirement_id = @id
            FOR UPDATE
            """, connection, transaction))
        {
            query.Parameters.AddWithValue("tenant", value.TenantId);
            query.Parameters.AddWithValue("document", value.DocumentId);
            query.Parameters.AddWithValue("id", value.EvidenceRequirementId);
            await using var reader = await query.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
                throw new UnifiedDocumentWorkflowNotFoundException("The evidence requirement was not found.");
            documentId = reader.GetGuid(0);
            instanceId = reader.IsDBNull(1) ? null : reader.GetGuid(1);
            current = Enum.Parse<WorkflowEvidenceState>(reader.GetString(2));
            if (reader.GetInt64(3) != value.ExpectedRowVersion)
                throw new UnifiedDocumentWorkflowConcurrencyException(
                    "The evidence requirement changed after it was loaded. Refresh and try again.");
        }
        UnifiedDocumentWorkflowValidator.EnsureEvidenceTransition(current, value.State, value.Reason);
        if (current != value.State)
        {
            await using var update = new NpgsqlCommand("""
                UPDATE workflow_evidence_requirements SET state = @state,
                    decision_reason = @reason, decided_by = @actor, decided_at = now(),
                    row_version = row_version + 1, updated_at = now()
                WHERE tenant_id = @tenant AND evidence_requirement_id = @id
                  AND document_id = @document AND row_version = @expected
                """, connection, transaction);
            update.Parameters.AddWithValue("state", value.State.ToString());
            AddNullableText(update, "reason", value.Reason);
            update.Parameters.AddWithValue("actor", value.ChangedBy);
            update.Parameters.AddWithValue("tenant", value.TenantId);
            update.Parameters.AddWithValue("document", value.DocumentId);
            update.Parameters.AddWithValue("id", value.EvidenceRequirementId);
            update.Parameters.AddWithValue("expected", value.ExpectedRowVersion);
            if (await update.ExecuteNonQueryAsync(cancellationToken) != 1)
                throw new UnifiedDocumentWorkflowConcurrencyException(
                    "The evidence requirement changed after it was loaded. Refresh and try again.");
        }

        var nextVersion = current == value.State ? value.ExpectedRowVersion : value.ExpectedRowVersion + 1;
        await QueueProjectionEventAsync(connection, transaction, value.TenantId, documentId,
            "EvidenceChanged", value.EvidenceRequirementId, nextVersion, cancellationToken);
        await InsertAuditAsync(connection, transaction, value.TenantId, value.ChangedBy,
            AuditAction.WorkflowEvidenceStateChanged, "WorkflowEvidenceRequirement",
            value.EvidenceRequirementId, documentId, instanceId, value.NodeId,
            new Dictionary<string, string>
            {
                ["previousState"] = current.ToString(), ["newState"] = value.State.ToString(),
                ["reasonProvided"] = (!string.IsNullOrWhiteSpace(value.Reason)).ToString()
            }, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return await FindEvidenceAsync(value.TenantId, value.EvidenceRequirementId, cancellationToken)
            ?? throw new InvalidOperationException("Updated evidence requirement could not be loaded.");
    }

    public async ValueTask<WorkflowEvidenceRequirement> LinkEvidenceFileAsync(
        LinkWorkflowEvidenceFileCommand value, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(value.TenantId) || value.DocumentId == Guid.Empty
            || value.EvidenceRequirementId == Guid.Empty || value.ContentItemId == Guid.Empty
            || value.ItemVersionId == Guid.Empty || value.ExpectedRequirementRowVersion < 1)
            throw new UnifiedDocumentWorkflowValidationException(
                "Tenant, document, evidence requirement, immutable content version, and row version are required.");
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        Guid? workflowInstanceId;
        Guid? definitionNodeId;
        int minimumFiles;
        int maximumFiles;
        string[] acceptedMediaTypes;
        long? maximumFileSize;
        long rowVersion;
        await using (var requirement = new NpgsqlCommand("""
            SELECT workflow_instance_id, definition_node_id, minimum_file_count,
                   maximum_file_count, accepted_media_types_json::text,
                   maximum_file_size_bytes, row_version
            FROM workflow_evidence_requirements
            WHERE tenant_id = @tenant AND document_id = @document
              AND evidence_requirement_id = @evidence
            FOR UPDATE
            """, connection, transaction))
        {
            requirement.Parameters.AddWithValue("tenant", value.TenantId);
            requirement.Parameters.AddWithValue("document", value.DocumentId);
            requirement.Parameters.AddWithValue("evidence", value.EvidenceRequirementId);
            await using var reader = await requirement.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
                throw new UnifiedDocumentWorkflowNotFoundException("The evidence requirement was not found.");
            workflowInstanceId = reader.IsDBNull(0) ? null : reader.GetGuid(0);
            definitionNodeId = reader.IsDBNull(1) ? null : reader.GetGuid(1);
            minimumFiles = reader.GetInt32(2);
            maximumFiles = reader.GetInt32(3);
            acceptedMediaTypes = JsonSerializer.Deserialize<string[]>(reader.GetString(4), JsonOptions) ?? [];
            maximumFileSize = reader.IsDBNull(5) ? null : reader.GetInt64(5);
            rowVersion = reader.GetInt64(6);
        }
        if (rowVersion != value.ExpectedRequirementRowVersion)
            throw new UnifiedDocumentWorkflowConcurrencyException(
                "The evidence requirement changed after it was loaded. Refresh and try again.");
        if (value.SuppliedByParticipantId is { } participantId)
            await EnsureParticipantDocumentAsync(connection, transaction, value.TenantId,
                value.DocumentId, participantId, cancellationToken);

        string mediaType;
        long sizeBytes;
        string plaintextSha256;
        await using (var version = new NpgsqlCommand("""
            SELECT v.media_type, v.size_bytes, v.plaintext_sha256
            FROM document_content_item_versions v
            WHERE v.tenant_id = @tenant AND v.document_id = @document
              AND v.content_item_id = @content_item AND v.item_version_id = @item_version
            """, connection, transaction))
        {
            version.Parameters.AddWithValue("tenant", value.TenantId);
            version.Parameters.AddWithValue("document", value.DocumentId);
            version.Parameters.AddWithValue("content_item", value.ContentItemId);
            version.Parameters.AddWithValue("item_version", value.ItemVersionId);
            await using var reader = await version.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
                throw new UnifiedDocumentWorkflowNotFoundException(
                    "The immutable content-item version was not found on this document.");
            mediaType = reader.GetString(0);
            sizeBytes = reader.GetInt64(1);
            plaintextSha256 = reader.GetString(2);
        }
        if (acceptedMediaTypes.Length > 0
            && !acceptedMediaTypes.Contains(mediaType, StringComparer.OrdinalIgnoreCase))
            throw new UnifiedDocumentWorkflowValidationException(
                $"Evidence policy does not accept content type '{mediaType}'.");
        if (maximumFileSize is { } maximumSize && sizeBytes > maximumSize)
            throw new UnifiedDocumentWorkflowValidationException(
                "The immutable content version exceeds the evidence file-size policy.");

        int existingCount;
        await using (var count = new NpgsqlCommand("""
            SELECT count(*)::integer FROM workflow_evidence_files
            WHERE tenant_id = @tenant AND evidence_requirement_id = @evidence
              AND review_state <> 'Superseded'
            """, connection, transaction))
        {
            count.Parameters.AddWithValue("tenant", value.TenantId);
            count.Parameters.AddWithValue("evidence", value.EvidenceRequirementId);
            existingCount = (int)(await count.ExecuteScalarAsync(cancellationToken) ?? 0);
        }
        if (existingCount >= maximumFiles)
            throw new UnifiedDocumentWorkflowValidationException(
                "The evidence requirement already contains its maximum number of files.");

        var evidenceFileId = Guid.NewGuid();
        await using (var insert = new NpgsqlCommand("""
            INSERT INTO workflow_evidence_files (
                evidence_file_id, tenant_id, evidence_requirement_id, document_id,
                content_item_id, item_version_id, supplied_by_participant_id,
                arrival_channel, plaintext_sha256, malware_scan_state,
                processing_results_json, review_state)
            VALUES (@id, @tenant, @evidence, @document, @content_item, @item_version,
                @participant, @channel, @sha, 'Pending', '{}'::jsonb, 'Pending')
            """, connection, transaction))
        {
            insert.Parameters.AddWithValue("id", evidenceFileId);
            insert.Parameters.AddWithValue("tenant", value.TenantId);
            insert.Parameters.AddWithValue("evidence", value.EvidenceRequirementId);
            insert.Parameters.AddWithValue("document", value.DocumentId);
            insert.Parameters.AddWithValue("content_item", value.ContentItemId);
            insert.Parameters.AddWithValue("item_version", value.ItemVersionId);
            AddNullableGuid(insert, "participant", value.SuppliedByParticipantId);
            insert.Parameters.AddWithValue("channel", value.ArrivalChannel.ToString());
            insert.Parameters.AddWithValue("sha", plaintextSha256);
            try { await insert.ExecuteNonQueryAsync(cancellationToken); }
            catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
            {
                throw new UnifiedDocumentWorkflowConcurrencyException(
                    "This immutable content version is already linked to the evidence requirement.");
            }
        }
        await using (var enqueue = new NpgsqlCommand("""
            INSERT INTO workflow_evidence_processing_jobs (
                evidence_processing_job_id, tenant_id, document_id,
                evidence_requirement_id, evidence_file_id)
            VALUES (@id, @tenant, @document, @evidence, @file)
            ON CONFLICT (tenant_id, evidence_file_id) DO NOTHING
            """, connection, transaction))
        {
            enqueue.Parameters.AddWithValue("id", Guid.NewGuid());
            enqueue.Parameters.AddWithValue("tenant", value.TenantId);
            enqueue.Parameters.AddWithValue("document", value.DocumentId);
            enqueue.Parameters.AddWithValue("evidence", value.EvidenceRequirementId);
            enqueue.Parameters.AddWithValue("file", evidenceFileId);
            await enqueue.ExecuteNonQueryAsync(cancellationToken);
        }
        var nextState = existingCount + 1 >= minimumFiles ? "Received" : "Waiting";
        await using (var update = new NpgsqlCommand("""
            UPDATE workflow_evidence_requirements
            SET state = @state, row_version = row_version + 1, updated_at = now()
            WHERE tenant_id = @tenant AND evidence_requirement_id = @evidence
            """, connection, transaction))
        {
            update.Parameters.AddWithValue("state", nextState);
            update.Parameters.AddWithValue("tenant", value.TenantId);
            update.Parameters.AddWithValue("evidence", value.EvidenceRequirementId);
            await update.ExecuteNonQueryAsync(cancellationToken);
        }
        await QueueProjectionEventAsync(connection, transaction, value.TenantId, value.DocumentId,
            "EvidenceChanged", value.EvidenceRequirementId, rowVersion + 1, cancellationToken);
        await InsertAuditAsync(connection, transaction, value.TenantId, value.ChangedBy,
            AuditAction.WorkflowEvidenceFileLinked, "WorkflowEvidenceFile", evidenceFileId,
            value.DocumentId, workflowInstanceId, value.NodeId ?? definitionNodeId,
            new Dictionary<string, string>
            {
                ["evidenceRequirementId"] = value.EvidenceRequirementId.ToString(),
                ["itemVersionId"] = value.ItemVersionId.ToString(),
                ["arrivalChannel"] = value.ArrivalChannel.ToString(),
                ["state"] = nextState
            }, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return await FindEvidenceAsync(value.TenantId, value.EvidenceRequirementId, cancellationToken)
            ?? throw new InvalidOperationException("Linked evidence requirement could not be loaded.");
    }

    public async ValueTask<IReadOnlyList<WorkflowEvidenceProcessingLease>> ClaimEvidenceProcessingAsync(
        string workerId, int take, TimeSpan lease, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(workerId) || workerId.Trim().Length > 200
            || take is < 1 or > 100 || lease < TimeSpan.FromSeconds(30)
            || lease > TimeSpan.FromMinutes(30))
            throw new UnifiedDocumentWorkflowValidationException(
                "Evidence processing claims require a bounded worker, batch, and lease.");
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using (var terminal = new NpgsqlCommand("""
            WITH exhausted AS (
                UPDATE workflow_evidence_processing_jobs job
                SET status = 'DeadLettered',
                    last_error_code = 'EvidenceProcessingAttemptsExhausted',
                    completed_at = now(),locked_by=NULL,locked_at=NULL,lease_expires_at=NULL
                WHERE ((job.status IN ('Pending','RetryScheduled')
                            AND job.available_at <= now())
                        OR (job.status='Processing' AND job.lease_expires_at<=now()))
                  AND job.attempt_count >= job.maximum_attempts
                RETURNING job.tenant_id, job.document_id,
                    job.evidence_processing_job_id,
                    job.evidence_requirement_id, job.evidence_file_id,
                    job.attempt_count, job.maximum_attempts)
            INSERT INTO audit_events (
                audit_event_id, tenant_id, user_id, action, entity_type,
                entity_id, succeeded, failure_reason, metadata_json, occurred_at)
            SELECT gen_random_uuid(), exhausted.tenant_id, @worker, @action,
                'WorkflowEvidenceProcessingJob',
                CAST(exhausted.evidence_processing_job_id AS text), false,
                'EvidenceProcessingAttemptsExhausted', jsonb_build_object(
                    'documentId', CAST(exhausted.document_id AS text),
                    'workflowInstanceId', CAST(requirement.workflow_instance_id AS text),
                    'evidenceRequirementId', CAST(exhausted.evidence_requirement_id AS text),
                    'evidenceFileId', CAST(exhausted.evidence_file_id AS text),
                    'attemptCount', exhausted.attempt_count,
                    'maximumAttempts', exhausted.maximum_attempts), now()
            FROM exhausted
            JOIN workflow_evidence_requirements requirement
              ON requirement.tenant_id = exhausted.tenant_id
             AND requirement.document_id = exhausted.document_id
             AND requirement.evidence_requirement_id = exhausted.evidence_requirement_id
            """, connection))
        {
            terminal.Parameters.AddWithValue("worker", workerId.Trim());
            terminal.Parameters.AddWithValue("action",
                AuditAction.WorkflowEvidenceProcessingDeadLettered);
            await terminal.ExecuteNonQueryAsync(cancellationToken);
        }
        await using var command = new NpgsqlCommand("""
            WITH candidates AS (
                SELECT job.evidence_processing_job_id
                FROM workflow_evidence_processing_jobs job
                WHERE ((job.status IN ('Pending', 'RetryScheduled') AND job.available_at <= now())
                   OR (job.status='Processing' AND job.lease_expires_at<=now()))
                  AND job.attempt_count < job.maximum_attempts
                ORDER BY job.available_at, job.created_at
                LIMIT @take
                FOR UPDATE SKIP LOCKED
            ), claimed AS (
                UPDATE workflow_evidence_processing_jobs job
                SET status='Processing',locked_by=@worker,locked_at=now(),lease_expires_at=now()+@lease,
                    attempt_count = attempt_count + 1, last_error_code = NULL
                FROM candidates
                WHERE job.evidence_processing_job_id = candidates.evidence_processing_job_id
                RETURNING job.*)
            SELECT claimed.evidence_processing_job_id, claimed.tenant_id,
                   claimed.document_id, claimed.evidence_requirement_id,
                   claimed.evidence_file_id, version.artifact_id, version.name,
                   version.media_type, version.size_bytes, version.plaintext_sha256,
                   claimed.attempt_count, claimed.maximum_attempts,
                   evidence.row_version
            FROM claimed
            JOIN workflow_evidence_files file
              ON file.tenant_id = claimed.tenant_id
             AND file.document_id = claimed.document_id
             AND file.evidence_requirement_id = claimed.evidence_requirement_id
             AND file.evidence_file_id = claimed.evidence_file_id
            JOIN workflow_evidence_requirements evidence
              ON evidence.tenant_id = claimed.tenant_id
             AND evidence.document_id = claimed.document_id
             AND evidence.evidence_requirement_id = claimed.evidence_requirement_id
            JOIN document_content_item_versions version
              ON version.tenant_id = claimed.tenant_id
             AND version.document_id = file.document_id
             AND version.content_item_id = file.content_item_id
             AND version.item_version_id = file.item_version_id
            ORDER BY claimed.created_at
            """, connection);
        command.Parameters.AddWithValue("worker", workerId.Trim());
        command.Parameters.AddWithValue("take", take);
        command.Parameters.AddWithValue("lease", lease);
        var values = new List<WorkflowEvidenceProcessingLease>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            values.Add(new(reader.GetGuid(0), reader.GetString(1), reader.GetGuid(2),
                reader.GetGuid(3), reader.GetGuid(4), reader.GetGuid(5), reader.GetString(6),
                reader.GetString(7), reader.GetInt64(8), reader.GetString(9),
                reader.GetInt32(10), reader.GetInt32(11), reader.GetInt64(12)));
        return values;
    }

    public async ValueTask<bool> RenewEvidenceProcessingLeaseAsync(
        Guid evidenceProcessingJobId, string tenantId, string workerId, int attempt,
        TimeSpan lease, CancellationToken cancellationToken = default)
    {
        if (evidenceProcessingJobId == Guid.Empty || string.IsNullOrWhiteSpace(tenantId)
            || string.IsNullOrWhiteSpace(workerId) || workerId.Trim().Length > 200
            || attempt < 1 || lease < TimeSpan.FromSeconds(30)
            || lease > TimeSpan.FromMinutes(30))
            throw new UnifiedDocumentWorkflowValidationException(
                "Evidence processing lease renewal requires its bounded claim identity.");
        await using var command = dataSource.CreateCommand("""
            UPDATE workflow_evidence_processing_jobs
            SET lease_expires_at = GREATEST(lease_expires_at, now() + @lease)
            WHERE evidence_processing_job_id = @job AND tenant_id = @tenant
              AND status = 'Processing' AND locked_by = @worker
              AND attempt_count = @attempt AND lease_expires_at > now()
            """);
        command.Parameters.AddWithValue("job", evidenceProcessingJobId);
        command.Parameters.AddWithValue("tenant", tenantId.Trim());
        command.Parameters.AddWithValue("worker", workerId.Trim());
        command.Parameters.AddWithValue("attempt", attempt);
        command.Parameters.AddWithValue("lease", lease);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    public async ValueTask<WorkflowEvidenceRequirement> RecordEvidenceProcessingAsync(
        RecordWorkflowEvidenceProcessingCommand value, CancellationToken cancellationToken = default)
    {
        ValidateEvidenceFileMutation(value.TenantId, value.DocumentId, value.EvidenceRequirementId,
            value.EvidenceFileId, value.ExpectedRequirementRowVersion, value.ChangedBy);
        if (value.ProcessingResults.Count > 50
            || value.ProcessingResults.Any(item => string.IsNullOrWhiteSpace(item.Key)
                || item.Key.Length > 100 || item.Value?.Length > 2_000))
            throw new UnifiedDocumentWorkflowValidationException(
                "Evidence processing results must contain at most 50 bounded values.");
        if (value.ProposedFields.Count > 50
            || value.ProposedFields.Any(item => string.IsNullOrWhiteSpace(item.Key)
                || item.Key.Length > 100 || string.IsNullOrWhiteSpace(item.Value)
                || item.Value.Length > 2_000))
            throw new UnifiedDocumentWorkflowValidationException(
                "Evidence field proposals must contain at most 50 bounded JSON values.");
        if(value.LeaseOwner is not null&&(string.IsNullOrWhiteSpace(value.LeaseOwner)||value.LeaseOwner.Trim().Length>200))
            throw new UnifiedDocumentWorkflowValidationException(
                "Evidence processing lease ownership must be bounded.");
        if((value.LeaseOwner is null)!=(value.LeaseAttempt is null)||value.LeaseAttempt is <1)
            throw new UnifiedDocumentWorkflowValidationException(
                "Evidence processing lease completion requires the claimed attempt.");
        var effectiveResults = new Dictionary<string, string>(
            value.ProcessingResults, StringComparer.OrdinalIgnoreCase);

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        if (value.LeaseOwner is not null)
        {
            await using var extendClaim = new NpgsqlCommand("""
                UPDATE workflow_evidence_processing_jobs
                SET lease_expires_at = GREATEST(
                    lease_expires_at, now() + interval '30 minutes')
                WHERE tenant_id = @tenant AND evidence_file_id = @file
                  AND status = 'Processing' AND locked_by = @worker
                  AND attempt_count = @attempt AND lease_expires_at >= now()
                """, connection, transaction);
            extendClaim.Parameters.AddWithValue("tenant", value.TenantId);
            extendClaim.Parameters.AddWithValue("file", value.EvidenceFileId);
            extendClaim.Parameters.AddWithValue("worker", value.LeaseOwner.Trim());
            extendClaim.Parameters.AddWithValue("attempt", value.LeaseAttempt!.Value);
            if (await extendClaim.ExecuteNonQueryAsync(cancellationToken) != 1)
                throw new UnifiedDocumentWorkflowConcurrencyException(
                    "The evidence processing lease is no longer owned by this worker.");
        }
        var context = await LockEvidenceMutationAsync(connection, transaction, value.TenantId,
            value.DocumentId, value.EvidenceRequirementId, value.EvidenceFileId,
            value.ExpectedRequirementRowVersion, cancellationToken);
        var mappedFieldCount = 0;
        if (value.MalwareScanState == WorkflowEvidenceMalwareScanState.Passed
            && value.ProposedFields.Count > 0)
        {
            mappedFieldCount = await ApplyGovernedEvidenceMappingsAsync(
                connection, transaction, value, context.VerificationPolicyJson,
                context.WorkflowInstanceId,
                cancellationToken);
            effectiveResults["mapping.status"] = mappedFieldCount > 0
                ? "Passed" : "NeedsReview";
            effectiveResults["mapping.fieldCount"] = mappedFieldCount.ToString();
        }
        var processingJson = JsonSerializer.Serialize(effectiveResults, JsonOptions);
        if (processingJson.Length > 40_000)
            throw new UnifiedDocumentWorkflowValidationException(
                "Evidence processing results exceed the governed size limit.");
        await using (var updateFile = new NpgsqlCommand("""
            UPDATE workflow_evidence_files
            SET malware_scan_state = @scan, processing_results_json = @results
            WHERE tenant_id = @tenant AND evidence_requirement_id = @evidence
              AND evidence_file_id = @file
            """, connection, transaction))
        {
            updateFile.Parameters.AddWithValue("scan", value.MalwareScanState.ToString());
            updateFile.Parameters.AddWithValue("results", NpgsqlDbType.Jsonb, processingJson);
            updateFile.Parameters.AddWithValue("tenant", value.TenantId);
            updateFile.Parameters.AddWithValue("evidence", value.EvidenceRequirementId);
            updateFile.Parameters.AddWithValue("file", value.EvidenceFileId);
            await updateFile.ExecuteNonQueryAsync(cancellationToken);
        }

        var totals = await ReadEvidenceFileTotalsAsync(connection, transaction, value.TenantId,
            value.EvidenceRequirementId, cancellationToken);
        var autoAccept = VerificationAutoAccept(
            context.VerificationPolicyJson, effectiveResults);
        var nextState = totals.Failed > 0 ? WorkflowEvidenceState.Rejected
            : totals.Unavailable > 0 ? WorkflowEvidenceState.NeedsReview
            : totals.Pending > 0 ? WorkflowEvidenceState.AutomatedChecks
            : autoAccept && totals.Passed >= context.MinimumFileCount
                ? WorkflowEvidenceState.Accepted : WorkflowEvidenceState.NeedsReview;
        if (nextState == WorkflowEvidenceState.Accepted)
        {
            await using var autoReview = new NpgsqlCommand("""
                UPDATE workflow_evidence_files SET review_state = 'Accepted',
                    review_reason = 'Accepted by governed automated validation policy',
                    reviewed_by = @actor, reviewed_at = now()
                WHERE tenant_id = @tenant AND evidence_requirement_id = @evidence
                  AND malware_scan_state = 'Passed' AND review_state = 'Pending'
                """, connection, transaction);
            autoReview.Parameters.AddWithValue("actor", value.ChangedBy);
            autoReview.Parameters.AddWithValue("tenant", value.TenantId);
            autoReview.Parameters.AddWithValue("evidence", value.EvidenceRequirementId);
            await autoReview.ExecuteNonQueryAsync(cancellationToken);
        }
        await UpdateEvidenceDecisionAsync(connection, transaction, value.TenantId,
            value.EvidenceRequirementId, value.ExpectedRequirementRowVersion, nextState,
            nextState == WorkflowEvidenceState.Rejected ? "Malware was detected in supplied evidence."
                : nextState == WorkflowEvidenceState.NeedsReview ? "Automated validation requires human review." : null,
            value.ChangedBy, cancellationToken);
        Guid processingJobId;
        string processingJobStatus;
        await using (var completeJob = new NpgsqlCommand("""
            UPDATE workflow_evidence_processing_jobs
            SET status = CASE
                    WHEN @unavailable AND attempt_count >= maximum_attempts THEN 'DeadLettered'
                    WHEN @unavailable THEN 'RetryScheduled' ELSE 'Completed' END,
                available_at = CASE
                    WHEN @unavailable AND attempt_count < maximum_attempts
                        THEN now() + interval '5 minutes' ELSE available_at END,
                completed_at = CASE
                    WHEN @unavailable AND attempt_count < maximum_attempts
                        THEN NULL ELSE now() END,
                last_error_code = CASE
                    WHEN @unavailable AND attempt_count >= maximum_attempts
                        THEN 'EvidenceProcessingAttemptsExhausted'
                    WHEN @unavailable THEN 'ScannerUnavailable' ELSE NULL END,
                locked_by=NULL,locked_at=NULL,lease_expires_at=NULL
            WHERE tenant_id = @tenant AND evidence_file_id = @file
              AND (@lease_owner IS NULL OR (status='Processing' AND locked_by=@lease_owner
                  AND attempt_count=@lease_attempt AND lease_expires_at>=now()))
            RETURNING evidence_processing_job_id, status
            """, connection, transaction))
        {
            completeJob.Parameters.AddWithValue("unavailable",
                value.MalwareScanState == WorkflowEvidenceMalwareScanState.Unavailable);
            completeJob.Parameters.AddWithValue("tenant", value.TenantId);
            completeJob.Parameters.AddWithValue("file", value.EvidenceFileId);
            completeJob.Parameters.Add("lease_owner", NpgsqlDbType.Text).Value =
                (object?)value.LeaseOwner?.Trim() ?? DBNull.Value;
            completeJob.Parameters.Add("lease_attempt",NpgsqlDbType.Integer).Value=
                (object?)value.LeaseAttempt??DBNull.Value;
            await using var completed = await completeJob.ExecuteReaderAsync(cancellationToken);
            if (!await completed.ReadAsync(cancellationToken))
                throw new UnifiedDocumentWorkflowConcurrencyException(
                    "The evidence processing lease is no longer owned by this worker.");
            processingJobId = completed.GetGuid(0);
            processingJobStatus = completed.GetString(1);
        }
        await QueueProjectionEventAsync(connection, transaction, value.TenantId, value.DocumentId,
            "EvidenceChanged", value.EvidenceRequirementId, value.ExpectedRequirementRowVersion + 1,
            cancellationToken);
        await InsertAuditAsync(connection, transaction, value.TenantId, value.ChangedBy,
            AuditAction.WorkflowEvidenceFileProcessed, "WorkflowEvidenceFile", value.EvidenceFileId,
            value.DocumentId, context.WorkflowInstanceId, value.NodeId ?? context.DefinitionNodeId,
            new Dictionary<string, string>
            {
                ["evidenceRequirementId"] = value.EvidenceRequirementId.ToString(),
                ["malwareScanState"] = value.MalwareScanState.ToString(),
                ["resultingEvidenceState"] = nextState.ToString(),
                ["processingResultCount"] = effectiveResults.Count.ToString(),
                ["mappedFieldCount"] = mappedFieldCount.ToString(),
                ["processingJobStatus"] = processingJobStatus
            }, cancellationToken);
        if (processingJobStatus == "DeadLettered")
            await InsertAuditAsync(connection, transaction, value.TenantId, value.ChangedBy,
                AuditAction.WorkflowEvidenceProcessingDeadLettered,
                "WorkflowEvidenceProcessingJob", processingJobId,
                value.DocumentId, context.WorkflowInstanceId,
                value.NodeId ?? context.DefinitionNodeId,
                new Dictionary<string, string>
                {
                    ["evidenceRequirementId"] = value.EvidenceRequirementId.ToString(),
                    ["evidenceFileId"] = value.EvidenceFileId.ToString(),
                    ["errorCode"] = "EvidenceProcessingAttemptsExhausted"
                }, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return await FindEvidenceAsync(value.TenantId, value.EvidenceRequirementId, cancellationToken)
            ?? throw new InvalidOperationException("Processed evidence requirement could not be loaded.");
    }

    public async ValueTask<WorkflowEvidenceRequirement> ReviewEvidenceFileAsync(
        ReviewWorkflowEvidenceFileCommand value, CancellationToken cancellationToken = default)
    {
        ValidateEvidenceFileMutation(value.TenantId, value.DocumentId, value.EvidenceRequirementId,
            value.EvidenceFileId, value.ExpectedRequirementRowVersion, value.ChangedBy);
        if (value.ReviewState is not (WorkflowEvidenceReviewState.Accepted
            or WorkflowEvidenceReviewState.Rejected or WorkflowEvidenceReviewState.Superseded))
            throw new UnifiedDocumentWorkflowValidationException(
                "Evidence review must accept, reject, or supersede the immutable file.");
        if (string.IsNullOrWhiteSpace(value.Reason) || value.Reason.Trim().Length > 1_000)
            throw new UnifiedDocumentWorkflowValidationException(
                "A bounded review reason is required for every evidence decision.");

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var context = await LockEvidenceMutationAsync(connection, transaction, value.TenantId,
            value.DocumentId, value.EvidenceRequirementId, value.EvidenceFileId,
            value.ExpectedRequirementRowVersion, cancellationToken);
        if (value.ReviewState == WorkflowEvidenceReviewState.Accepted
            && context.MalwareScanState != WorkflowEvidenceMalwareScanState.Passed.ToString())
            throw new UnifiedDocumentWorkflowValidationException(
                "Evidence cannot be accepted until malware scanning has passed.");

        await using (var updateFile = new NpgsqlCommand("""
            UPDATE workflow_evidence_files
            SET review_state = @state, review_reason = @reason,
                reviewed_by = @actor, reviewed_at = now()
            WHERE tenant_id = @tenant AND evidence_requirement_id = @evidence
              AND evidence_file_id = @file
            """, connection, transaction))
        {
            updateFile.Parameters.AddWithValue("state", value.ReviewState.ToString());
            updateFile.Parameters.AddWithValue("reason", value.Reason.Trim());
            updateFile.Parameters.AddWithValue("actor", value.ChangedBy);
            updateFile.Parameters.AddWithValue("tenant", value.TenantId);
            updateFile.Parameters.AddWithValue("evidence", value.EvidenceRequirementId);
            updateFile.Parameters.AddWithValue("file", value.EvidenceFileId);
            await updateFile.ExecuteNonQueryAsync(cancellationToken);
        }
        var totals = await ReadEvidenceFileTotalsAsync(connection, transaction, value.TenantId,
            value.EvidenceRequirementId, cancellationToken);
        var nextState = totals.Rejected > 0 ? WorkflowEvidenceState.Rejected
            : totals.Accepted >= context.MinimumFileCount ? WorkflowEvidenceState.Accepted
            : WorkflowEvidenceState.NeedsReview;
        await UpdateEvidenceDecisionAsync(connection, transaction, value.TenantId,
            value.EvidenceRequirementId, value.ExpectedRequirementRowVersion, nextState,
            value.Reason.Trim(), value.ChangedBy, cancellationToken);
        await QueueProjectionEventAsync(connection, transaction, value.TenantId, value.DocumentId,
            "EvidenceChanged", value.EvidenceRequirementId, value.ExpectedRequirementRowVersion + 1,
            cancellationToken);
        await InsertAuditAsync(connection, transaction, value.TenantId, value.ChangedBy,
            AuditAction.WorkflowEvidenceFileReviewed, "WorkflowEvidenceFile", value.EvidenceFileId,
            value.DocumentId, context.WorkflowInstanceId, value.NodeId ?? context.DefinitionNodeId,
            new Dictionary<string, string>
            {
                ["evidenceRequirementId"] = value.EvidenceRequirementId.ToString(),
                ["reviewState"] = value.ReviewState.ToString(),
                ["resultingEvidenceState"] = nextState.ToString(),
                ["reasonProvided"] = "True"
            }, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return await FindEvidenceAsync(value.TenantId, value.EvidenceRequirementId, cancellationToken)
            ?? throw new InvalidOperationException("Reviewed evidence requirement could not be loaded.");
    }

    public async ValueTask<CreatedWorkflowExternalRequest> CreateExternalRequestAsync(
        CreateWorkflowExternalRequestCommand value, CancellationToken cancellationToken = default)
    {
        UnifiedDocumentWorkflowValidator.EnsureValid(value);
        var id = Guid.NewGuid();
        var capability = WorkflowExternalCapability.Create();
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await EnsureExternalRequestContextAsync(connection, transaction, value.TenantId,
            value.DocumentId, value.WorkflowInstanceId, value.NodeId, value.ParticipantId,
            value.RequestKind, cancellationToken);
        if (value.EvidenceRequirementId is { } evidenceId)
        {
            await using var evidence = new NpgsqlCommand("""
                SELECT EXISTS (SELECT 1 FROM workflow_evidence_requirements
                    WHERE tenant_id = @tenant AND document_id = @document
                      AND workflow_instance_id = @instance
                      AND evidence_requirement_id = @evidence
                      AND (responsible_participant_id = @participant
                           OR (responsible_participant_id IS NULL AND
                               (responsible_role_code IS NULL OR EXISTS (
                                   SELECT 1 FROM workflow_document_participants participant
                                   WHERE participant.tenant_id = @tenant
                                     AND participant.participant_id = @participant
                                     AND lower(participant.role_code) = lower(responsible_role_code))))))
                """, connection, transaction);
            evidence.Parameters.AddWithValue("tenant", value.TenantId);
            evidence.Parameters.AddWithValue("document", value.DocumentId);
            evidence.Parameters.AddWithValue("instance", value.WorkflowInstanceId);
            evidence.Parameters.AddWithValue("evidence", evidenceId);
            evidence.Parameters.AddWithValue("participant", value.ParticipantId);
            if (!(bool)(await evidence.ExecuteScalarAsync(cancellationToken) ?? false))
                throw new UnifiedDocumentWorkflowNotFoundException("The evidence requirement was not found.");
        }
        await using (var insert = new NpgsqlCommand("""
            INSERT INTO workflow_external_requests (
                external_request_id, tenant_id, document_id, workflow_instance_id, node_id,
                participant_id, evidence_requirement_id, request_kind, channel,
                capability_hash, protected_capability, state, allowed_action,
                request_payload_json, idempotency_key,
                maximum_reminders, reminder_interval_seconds, maximum_correction_rounds,
                due_at, expires_at, next_reminder_at)
            VALUES (@id, @tenant, @document, @instance, @node, @participant, @evidence,
                @kind, @channel, @capability_hash, @protected_capability,
                'Queued', @allowed_action, @payload,
                @idempotency_key, @maximum_reminders, @reminder_interval_seconds,
                @maximum_corrections, @due, @expires, @next_reminder)
            """, connection, transaction))
        {
            insert.Parameters.AddWithValue("id", id);
            insert.Parameters.AddWithValue("tenant", value.TenantId);
            insert.Parameters.AddWithValue("document", value.DocumentId);
            insert.Parameters.AddWithValue("instance", value.WorkflowInstanceId);
            insert.Parameters.AddWithValue("node", value.NodeId);
            insert.Parameters.AddWithValue("participant", value.ParticipantId);
            AddNullableGuid(insert, "evidence", value.EvidenceRequirementId);
            insert.Parameters.AddWithValue("kind", value.RequestKind.ToString());
            insert.Parameters.AddWithValue("channel", value.Channel.ToString());
            insert.Parameters.AddWithValue("capability_hash", capability.Hash);
            insert.Parameters.AddWithValue("protected_capability",
                capabilityProtector.Protect(value.TenantId, id, capability.Token));
            insert.Parameters.AddWithValue("allowed_action", value.AllowedAction.Trim());
            AddJson(insert, "payload", value.RequestPayloadJson);
            insert.Parameters.AddWithValue("idempotency_key", value.IdempotencyKey.Trim());
            insert.Parameters.AddWithValue("maximum_reminders", value.MaximumReminders);
            insert.Parameters.Add("reminder_interval_seconds", NpgsqlDbType.Integer).Value =
                value.NextReminderAt is { } nextReminder
                    ? Math.Clamp((int)Math.Ceiling((nextReminder - DateTimeOffset.UtcNow).TotalSeconds), 60, 2_592_000)
                    : DBNull.Value;
            insert.Parameters.AddWithValue("maximum_corrections", value.MaximumCorrectionRounds);
            insert.Parameters.Add("due", NpgsqlDbType.TimestampTz).Value = (object?)value.DueAt ?? DBNull.Value;
            insert.Parameters.AddWithValue("expires", value.ExpiresAt);
            insert.Parameters.Add("next_reminder", NpgsqlDbType.TimestampTz).Value =
                (object?)value.NextReminderAt ?? DBNull.Value;
            try { await insert.ExecuteNonQueryAsync(cancellationToken); }
            catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
            {
                throw new UnifiedDocumentWorkflowConcurrencyException(
                    "This external request was already created. Refresh the Workflow work view.");
            }
        }
        await using (var delivery = new NpgsqlCommand("""
            INSERT INTO workflow_communication_deliveries (
                communication_delivery_id, tenant_id, document_id, workflow_instance_id,
                external_request_id, participant_id, channel, provider_key, template_key,
                idempotency_key, state)
            VALUES (@id, @tenant, @document, @instance, @request, @participant, @channel,
                'participant-preference', 'external-request', @idempotency, 'Queued')
            """, connection, transaction))
        {
            delivery.Parameters.AddWithValue("id", Guid.NewGuid());
            delivery.Parameters.AddWithValue("tenant", value.TenantId);
            delivery.Parameters.AddWithValue("document", value.DocumentId);
            delivery.Parameters.AddWithValue("instance", value.WorkflowInstanceId);
            delivery.Parameters.AddWithValue("request", id);
            delivery.Parameters.AddWithValue("participant", value.ParticipantId);
            delivery.Parameters.AddWithValue("channel", value.Channel.ToString());
            delivery.Parameters.AddWithValue("idempotency", $"external:{id:N}:initial");
            await delivery.ExecuteNonQueryAsync(cancellationToken);
        }
        await QueueProjectionEventAsync(connection, transaction, value.TenantId, value.DocumentId,
            "ExternalRequestChanged", id, 1, cancellationToken);
        await InsertAuditAsync(connection, transaction, value.TenantId, value.ChangedBy,
            AuditAction.WorkflowExternalRequestCreated, "WorkflowExternalRequest", id,
            value.DocumentId, value.WorkflowInstanceId, value.NodeId,
            new Dictionary<string, string>
            {
                ["requestKind"] = value.RequestKind.ToString(), ["channel"] = value.Channel.ToString(),
                ["maximumReminders"] = value.MaximumReminders.ToString(),
                ["maximumCorrectionRounds"] = value.MaximumCorrectionRounds.ToString()
            }, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        var request = await FindExternalRequestByIdAsync(value.TenantId, id, cancellationToken)
            ?? throw new InvalidOperationException("Created external request could not be loaded.");
        return new(request, capability.Token);
    }

    public ValueTask<WorkflowExternalRequestPublicView?> FindExternalRequestAsync(
        string capabilityToken, CancellationToken cancellationToken = default)
        => FindExternalRequestPublicAsync(WorkflowExternalCapability.Hash(capabilityToken), cancellationToken);

    public async ValueTask<WorkflowExternalRequestPublicView?> MarkExternalRequestViewedAsync(
        string capabilityToken, CancellationToken cancellationToken = default)
    {
        var hash = WorkflowExternalCapability.Hash(capabilityToken);
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using var command = new NpgsqlCommand("""
            UPDATE workflow_external_requests SET
                state = CASE WHEN state IN ('Pending', 'Queued', 'Delivered') THEN 'Viewed' ELSE state END,
                viewed_at = COALESCE(viewed_at, now()), updated_at = now(),
                row_version = CASE WHEN state IN ('Pending', 'Queued', 'Delivered') THEN row_version + 1 ELSE row_version END
            WHERE capability_hash = @hash
              AND state IN ('Pending', 'Queued', 'Delivered')
              AND expires_at > now()
            RETURNING tenant_id, document_id, workflow_instance_id, node_id,
                      external_request_id, row_version
            """, connection, transaction);
        command.Parameters.AddWithValue("hash", hash);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            await reader.DisposeAsync();
            await transaction.RollbackAsync(cancellationToken);
            return await FindExternalRequestPublicAsync(hash, cancellationToken);
        }
        var tenantId = reader.GetString(0);
        var documentId = reader.GetGuid(1);
        var instanceId = reader.GetGuid(2);
        var nodeId = reader.GetGuid(3);
        var requestId = reader.GetGuid(4);
        var rowVersion = reader.GetInt64(5);
        await reader.DisposeAsync();
        await QueueProjectionEventAsync(connection, transaction, tenantId, documentId,
            "ExternalRequestChanged", requestId, rowVersion, cancellationToken);
        await InsertAuditAsync(connection, transaction, tenantId, "external-capability",
            AuditAction.WorkflowExternalRequestViewed, "WorkflowExternalRequest", requestId,
            documentId, instanceId, nodeId, new Dictionary<string, string>(), cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return await FindExternalRequestPublicAsync(hash, cancellationToken);
    }

    public async ValueTask<WorkflowExternalRequestPublicView?> CompleteExternalRequestAsync(
        CompleteWorkflowExternalRequestCommand value, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(value.IdempotencyKey)
            || value.IdempotencyKey.Trim().Length is < 8 or > 200)
            throw new UnifiedDocumentWorkflowValidationException(
                "Submission idempotency key must contain 8-200 characters.");
        var capabilityHash = WorkflowExternalCapability.Hash(value.CapabilityToken);
        var idempotencyHash = Sha256(value.IdempotencyKey.Trim());
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await LockConfiguredRequestContextAsync(connection, transaction, capabilityHash, cancellationToken);
        Guid requestId;
        string tenantId;
        Guid documentId;
        Guid instanceId;
        Guid nodeId;
        bool evidenceMinimumSatisfied;
        string requestKind;
        string requestPayloadJson;
        string requestState;
        await using (var query = new NpgsqlCommand("""
            SELECT request.external_request_id, request.tenant_id, request.document_id,
                   request.workflow_instance_id, request.node_id,
                   CASE WHEN request.request_kind NOT IN ('Evidence', 'Correction')
                              OR request.evidence_requirement_id IS NULL THEN true
                        ELSE (SELECT count(*) FROM workflow_evidence_files file
                              WHERE file.tenant_id = request.tenant_id
                                AND file.evidence_requirement_id = request.evidence_requirement_id
                                AND file.review_state <> 'Superseded') >=
                             COALESCE((SELECT evidence.minimum_file_count
                               FROM workflow_evidence_requirements evidence
                               WHERE evidence.tenant_id = request.tenant_id
                                 AND evidence.evidence_requirement_id = request.evidence_requirement_id), 1)
                   END, request.request_kind, request.request_payload_json::text,
                   request.state
            FROM workflow_external_requests request
            WHERE request.capability_hash = @hash AND request.expires_at > now()
              AND request.state NOT IN ('Revoked', 'Expired', 'DeliveryFailed', 'NoResponse', 'NeedsResolution')
              AND (request.state='Completed' OR workflow_external_invitation_access(request))
              AND (COALESCE(request.request_payload_json->>'setupVersion','') <> '1' OR request.state='Completed'
                OR EXISTS(SELECT 1 FROM workflow_instances i WHERE i.tenant_id=request.tenant_id AND i.workflow_instance_id=request.workflow_instance_id
                  AND i.status='Running' AND i.current_node_id=request.node_id AND i.current_iteration::text=request.request_payload_json->>'iteration'))
            FOR UPDATE
            """, connection, transaction))
        {
            query.Parameters.AddWithValue("hash", capabilityHash);
            await using var reader = await query.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken)) return null;
            requestId = reader.GetGuid(0);
            tenantId = reader.GetString(1);
            documentId = reader.GetGuid(2);
            instanceId = reader.GetGuid(3);
            nodeId = reader.GetGuid(4);
            evidenceMinimumSatisfied = reader.GetBoolean(5);
            requestKind = reader.GetString(6);
            requestPayloadJson = reader.GetString(7);
            requestState = reader.GetString(8);
        }
        if (requestState == "Completed")
        {
            await transaction.CommitAsync(cancellationToken);
            return await FindExternalRequestPublicAsync(capabilityHash, cancellationToken);
        }
        var configured = WorkflowConfiguredExternalRequest.Read(requestPayloadJson);
        if (configured is not null)
            await ValidateConfiguredFilesAsync(connection,transaction,tenantId,documentId,configured,cancellationToken);
        if (!evidenceMinimumSatisfied)
        {
            long partialVersion;
            await using (var partial = new NpgsqlCommand("""
                UPDATE workflow_external_requests
                SET state = 'PartiallyCompleted', updated_at = now(),
                    row_version = CASE WHEN state = 'PartiallyCompleted' THEN row_version ELSE row_version + 1 END
                WHERE tenant_id = @tenant AND external_request_id = @request
                RETURNING row_version
                """, connection, transaction))
            {
                partial.Parameters.AddWithValue("tenant", tenantId);
                partial.Parameters.AddWithValue("request", requestId);
                partialVersion = (long)(await partial.ExecuteScalarAsync(cancellationToken)
                    ?? throw new InvalidOperationException("Partial external response was not persisted."));
            }
            await QueueProjectionEventAsync(connection, transaction, tenantId, documentId,
                "ExternalRequestChanged", requestId, partialVersion, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return await FindExternalRequestPublicAsync(capabilityHash, cancellationToken);
        }
        IReadOnlyList<WorkflowExternalInformationFieldDefinition> informationFields = [];
        IReadOnlyDictionary<string, object?> informationValues =
            new Dictionary<string, object?>();
        if (configured is not null)
        {
            informationFields = configured.InformationFields;
            informationValues = WorkflowConfiguredExternalRequest.ValidateValues(configured,value.Values);
            await ValidateConfiguredCorrectionsAsync(connection,transaction,tenantId,instanceId,configured,informationValues,cancellationToken);
        }
        else if (requestKind == "Information")
        {
            var payload = JsonSerializer.Deserialize<ExternalRequestPayload>(
                requestPayloadJson, JsonOptions);
            informationFields = payload?.InformationFields ?? [];
            if (informationFields.Count == 0 && value.Values is { Count: > 0 })
                throw new UnifiedDocumentWorkflowValidationException(
                    "The information request schema is unavailable.");
            if (informationFields.Count > 0)
                informationValues = WorkflowExternalInformationSchema.ValidateSubmission(
                    informationFields, value.Values);
        }
        var submissionJson = JsonSerializer.Serialize(informationValues, JsonOptions);
        var insertedSubmission = false;
        await using (var submission = new NpgsqlCommand("""
            INSERT INTO workflow_external_request_submissions (
                external_request_submission_id, tenant_id, external_request_id,
                idempotency_hash, submission_json)
            VALUES (@id, @tenant, @request, @hash, @submission)
            ON CONFLICT (tenant_id, external_request_id, idempotency_hash) DO NOTHING
            RETURNING external_request_submission_id
            """, connection, transaction))
        {
            submission.Parameters.AddWithValue("id", Guid.NewGuid());
            submission.Parameters.AddWithValue("tenant", tenantId);
            submission.Parameters.AddWithValue("request", requestId);
            submission.Parameters.AddWithValue("hash", idempotencyHash);
            submission.Parameters.AddWithValue("submission", NpgsqlDbType.Jsonb, submissionJson);
            insertedSubmission = await submission.ExecuteScalarAsync(cancellationToken) is Guid;
        }
        if (insertedSubmission && informationFields.Count > 0)
        {
            foreach (var field in informationFields)
            {
                var serialized = JsonSerializer.Serialize(informationValues[field.Key], JsonOptions);
                if (configured is not null)
                {
                    await MapConfiguredExternalFieldAsync(connection,transaction,tenantId,documentId,instanceId,nodeId,configured,field,serialized,cancellationToken);
                    continue;
                }
                await using var mapping = new NpgsqlCommand("""
                    WITH target AS (
                        SELECT field_id, value_json AS previous_value
                        FROM document_metadata_values
                        WHERE tenant_id = @tenant AND document_id = @document
                          AND lower(field_key) = lower(@field) AND NOT is_sensitive
                          AND uniqueness_scope = 'None'
                          AND CASE @schema_type
                              WHEN 'Text' THEN field_type IN ('Text','MultilineText')
                              WHEN 'Email' THEN field_type = 'Email'
                              WHEN 'Number' THEN field_type IN ('Number','Currency')
                              WHEN 'Date' THEN field_type = 'Date'
                              WHEN 'Boolean' THEN field_type = 'Checkbox'
                              ELSE false END
                        FOR UPDATE)
                    UPDATE document_metadata_values metadata
                    SET value_json = @value,
                        normalized_value_hash = NULL
                    FROM target
                    WHERE metadata.tenant_id = @tenant
                      AND metadata.document_id = @document
                      AND metadata.field_id = target.field_id
                    RETURNING target.field_id, target.previous_value::text
                    """, connection, transaction);
                mapping.Parameters.AddWithValue("value", NpgsqlDbType.Jsonb, serialized);
                mapping.Parameters.AddWithValue("tenant", tenantId);
                mapping.Parameters.AddWithValue("document", documentId);
                mapping.Parameters.AddWithValue("field", field.TargetFieldKey);
                mapping.Parameters.AddWithValue("schema_type", field.FieldType);
                Guid fieldId;
                string previousValue;
                await using (var reader = await mapping.ExecuteReaderAsync(cancellationToken))
                {
                    if (!await reader.ReadAsync(cancellationToken))
                        throw new UnifiedDocumentWorkflowValidationException(
                            $"The configured target for '{field.Label}' is unavailable, sensitive, unique, or has a different type.");
                    fieldId = reader.GetGuid(0);
                    previousValue = reader.IsDBNull(1) ? "null" : reader.GetString(1);
                }
                await InsertAuditAsync(connection, transaction, tenantId, "external-capability",
                    AuditAction.WorkflowExternalInformationMapped, "DocumentField", fieldId,
                    documentId, instanceId, nodeId,
                    new Dictionary<string, string>
                    {
                        ["fieldKey"] = field.TargetFieldKey,
                        ["beforeValueHash"] = Sha256(previousValue),
                        ["afterValueHash"] = Sha256(serialized)
                    }, cancellationToken);
            }
            await using var updateDocument = new NpgsqlCommand("""
                UPDATE documents
                SET row_version = row_version + 1, updated_at = now()
                WHERE tenant_id = @tenant AND document_id = @document
                """, connection, transaction);
            updateDocument.Parameters.AddWithValue("tenant", tenantId);
            updateDocument.Parameters.AddWithValue("document", documentId);
            if (await updateDocument.ExecuteNonQueryAsync(cancellationToken) != 1)
                throw new UnifiedDocumentWorkflowConcurrencyException(
                    "The Document changed while applying the external response.");
        }
        long nextVersion;
        await using (var update = new NpgsqlCommand("""
            UPDATE workflow_external_requests SET state = 'Completed', completed_at = COALESCE(completed_at, now()),
                protected_capability = '', updated_at = now(),
                row_version = CASE WHEN state = 'Completed' THEN row_version ELSE row_version + 1 END
            WHERE external_request_id = @request AND tenant_id = @tenant
            RETURNING row_version
            """, connection, transaction))
        {
            update.Parameters.AddWithValue("request", requestId);
            update.Parameters.AddWithValue("tenant", tenantId);
            nextVersion = (long)(await update.ExecuteScalarAsync(cancellationToken)
                ?? throw new InvalidOperationException("External request completion was not persisted."));
        }
        await QueueProjectionEventAsync(connection, transaction, tenantId, documentId,
            "ExternalRequestChanged", requestId, nextVersion, cancellationToken);
        await InsertAuditAsync(connection, transaction, tenantId, "external-capability",
            AuditAction.WorkflowExternalRequestCompleted, "WorkflowExternalRequest", requestId,
            documentId, instanceId, nodeId,
            new Dictionary<string, string>
            {
                ["idempotentSubmission"] = "True",
                ["informationFieldCount"] = informationFields.Count.ToString()
            }, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return await FindExternalRequestPublicAsync(capabilityHash, cancellationToken);
    }

    public ValueTask<WorkflowExternalEvidenceUploadContext?> FindExternalEvidenceUploadContextAsync(
        string capabilityToken, CancellationToken cancellationToken = default)
        => FindExternalEvidenceUploadContextCoreAsync(capabilityToken,null,cancellationToken);

    public ValueTask<WorkflowExternalEvidenceUploadContext?> FindConfiguredExternalEvidenceUploadContextAsync(
        string capabilityToken, Guid requirementId, CancellationToken cancellationToken = default)
        => FindExternalEvidenceUploadContextCoreAsync(capabilityToken,requirementId,cancellationToken);

    private async ValueTask<WorkflowExternalEvidenceUploadContext?> FindExternalEvidenceUploadContextCoreAsync(
        string capabilityToken, Guid? requirementId, CancellationToken cancellationToken)
    {
        var capabilityHash = WorkflowExternalCapability.Hash(capabilityToken);
        await using var command = dataSource.CreateCommand("""
            SELECT request.tenant_id, request.external_request_id, request.document_id,
                   document.room_id, document.name, request.participant_id,
                   evidence.evidence_requirement_id, evidence.row_version,
                   evidence.minimum_file_count, evidence.maximum_file_count,
                   (SELECT count(*)::integer FROM workflow_evidence_files file
                    WHERE file.tenant_id = evidence.tenant_id
                      AND file.evidence_requirement_id = evidence.evidence_requirement_id
                      AND file.review_state <> 'Superseded'),
                   evidence.accepted_media_types_json::text,
                   evidence.maximum_file_size_bytes, document.folder_id
            FROM workflow_external_requests request
            JOIN workflow_evidence_requirements evidence
              ON evidence.tenant_id = request.tenant_id
             AND ((@requirement IS NULL AND evidence.evidence_requirement_id=request.evidence_requirement_id AND request.request_kind IN ('Evidence','Correction'))
               OR (@requirement IS NOT NULL AND request.request_payload_json->>'setupVersion'='1'
                 AND request.request_payload_json->'permissions'->>'uploadRequestedDocuments'='true'
                 AND request.request_payload_json->'evidenceRequirements'->>@requirement=evidence.evidence_requirement_id::text
                 AND evidence.document_id=request.document_id AND evidence.workflow_instance_id=request.workflow_instance_id
                 AND EXISTS(SELECT 1 FROM workflow_instances i WHERE i.tenant_id=request.tenant_id AND i.workflow_instance_id=request.workflow_instance_id
                   AND i.status='Running' AND i.current_node_id=request.node_id AND i.current_iteration::text=request.request_payload_json->>'iteration')))
            JOIN documents document
              ON document.tenant_id = request.tenant_id
             AND document.document_id = request.document_id
            WHERE request.capability_hash = @hash AND request.expires_at > now()
              AND request.state IN ('Pending', 'Queued', 'Delivered', 'Viewed', 'PartiallyCompleted')
              AND workflow_external_invitation_access(request)
            """);
        command.Parameters.AddWithValue("hash", capabilityHash);
        command.Parameters.AddWithValue("requirement",NpgsqlDbType.Text,(object?)requirementId?.ToString()??DBNull.Value);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        var mediaTypes = JsonSerializer.Deserialize<string[]>(reader.GetString(11), JsonOptions) ?? [];
        return new(reader.GetString(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetGuid(3),
            reader.GetString(4), reader.GetGuid(5), reader.GetGuid(6), reader.GetInt64(7),
            reader.GetInt32(8), reader.GetInt32(9), reader.GetInt32(10), mediaTypes,
            reader.IsDBNull(12) ? null : reader.GetInt64(12),
            reader.IsDBNull(13) ? null : reader.GetGuid(13));
    }

    public async ValueTask<WorkflowExternalRequest> RevokeExternalRequestAsync(
        RevokeWorkflowExternalRequestCommand value, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(value.Reason) || value.Reason.Trim().Length > 1_000)
            throw new UnifiedDocumentWorkflowValidationException("A bounded revocation reason is required.");
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        Guid instanceId;
        Guid nodeId;
        await using (var update = new NpgsqlCommand("""
            UPDATE workflow_external_requests SET state = 'Revoked', revoked_at = now(),
                revoked_by = @actor, protected_capability = '', updated_at = now(),
                row_version = row_version + 1
            WHERE tenant_id = @tenant AND document_id = @document AND external_request_id = @request
              AND row_version = @expected
              AND state NOT IN ('Completed', 'Expired', 'Revoked', 'DeliveryFailed', 'NoResponse', 'NeedsResolution')
            RETURNING workflow_instance_id, node_id
            """, connection, transaction))
        {
            update.Parameters.AddWithValue("actor", value.ChangedBy);
            update.Parameters.AddWithValue("tenant", value.TenantId);
            update.Parameters.AddWithValue("document", value.DocumentId);
            update.Parameters.AddWithValue("request", value.ExternalRequestId);
            update.Parameters.AddWithValue("expected", value.ExpectedRowVersion);
            await using var reader = await update.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
                throw new UnifiedDocumentWorkflowConcurrencyException(
                    "The external request changed or can no longer be revoked. Refresh and try again.");
            instanceId = reader.GetGuid(0);
            nodeId = reader.GetGuid(1);
        }
        await QueueProjectionEventAsync(connection, transaction, value.TenantId, value.DocumentId,
            "ExternalRequestChanged", value.ExternalRequestId, value.ExpectedRowVersion + 1, cancellationToken);
        await InsertAuditAsync(connection, transaction, value.TenantId, value.ChangedBy,
            AuditAction.WorkflowExternalRequestRevoked, "WorkflowExternalRequest", value.ExternalRequestId,
            value.DocumentId, instanceId, nodeId,
            new Dictionary<string, string> { ["reasonProvided"] = "True" }, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return await FindExternalRequestByIdAsync(value.TenantId, value.ExternalRequestId, cancellationToken)
            ?? throw new InvalidOperationException("Revoked external request could not be loaded.");
    }

    public async ValueTask<WorkflowExternalRequestProcessingResult> ProcessExternalRequestsAsync(
        int take, CancellationToken cancellationToken = default)
    {
        var batch = Math.Clamp(take, 1, 500);
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        async ValueTask<List<ExternalRequestTransition>> TransitionAsync(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection, transaction);
            command.Parameters.AddWithValue("take", batch);
            var values = new List<ExternalRequestTransition>();
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
                values.Add(new(reader.GetGuid(0), reader.GetString(1), reader.GetGuid(2),
                    reader.GetGuid(3), reader.GetGuid(4), reader.GetGuid(5), reader.GetString(6),
                    reader.GetInt32(7), reader.GetInt64(8)));
            return values;
        }

        async ValueTask RecordTransitionsAsync(IReadOnlyList<ExternalRequestTransition> transitions,
            string action, string state)
        {
            foreach (var item in transitions)
            {
                await QueueProjectionEventAsync(connection, transaction, item.TenantId, item.DocumentId,
                    "ExternalRequestChanged", item.RequestId, item.RowVersion, cancellationToken);
                await InsertAuditAsync(connection, transaction, item.TenantId, "workflow-worker", action,
                    "WorkflowExternalRequest", item.RequestId, item.DocumentId, item.WorkflowInstanceId,
                    item.NodeId, new Dictionary<string, string>
                    {
                        ["state"] = state,
                        ["reminderCount"] = item.ReminderCount.ToString()
                    }, cancellationToken);
            }
        }

        const string activeStates = "'Pending', 'Queued', 'Delivered', 'Viewed', 'PartiallyCompleted'";
        var expired = await TransitionAsync($"""
            WITH candidates AS (
                SELECT external_request_id FROM workflow_external_requests
                WHERE state IN ({activeStates}) AND expires_at <= now()
                ORDER BY expires_at, external_request_id
                FOR UPDATE SKIP LOCKED LIMIT @take)
            UPDATE workflow_external_requests request
            SET state = 'Expired', protected_capability = '', updated_at = now(),
                row_version = row_version + 1
            FROM candidates WHERE request.external_request_id = candidates.external_request_id
            RETURNING request.external_request_id, request.tenant_id, request.document_id,
                request.workflow_instance_id, request.node_id, request.participant_id,
                request.channel, request.reminder_count, request.row_version
            """);
        await RecordTransitionsAsync(expired, AuditAction.WorkflowExternalRequestExpired, "Expired");

        var deliveryFailed = await TransitionAsync($"""
            WITH candidates AS (
                SELECT request.external_request_id
                FROM workflow_external_requests request
                WHERE request.state IN ({activeStates})
                  AND EXISTS (SELECT 1 FROM workflow_communication_deliveries delivery
                      WHERE delivery.tenant_id = request.tenant_id
                        AND delivery.external_request_id = request.external_request_id
                        AND delivery.state = 'DeadLettered')
                ORDER BY request.updated_at, request.external_request_id
                FOR UPDATE OF request SKIP LOCKED LIMIT @take)
            UPDATE workflow_external_requests request
            SET state = 'DeliveryFailed', protected_capability = '', updated_at = now(),
                row_version = row_version + 1
            FROM candidates WHERE request.external_request_id = candidates.external_request_id
            RETURNING request.external_request_id, request.tenant_id, request.document_id,
                request.workflow_instance_id, request.node_id, request.participant_id,
                request.channel, request.reminder_count, request.row_version
            """);
        await RecordTransitionsAsync(deliveryFailed,
            AuditAction.WorkflowExternalRequestDeliveryFailed, "DeliveryFailed");

        var noResponse = await TransitionAsync($"""
            WITH candidates AS (
                SELECT external_request_id FROM workflow_external_requests
                WHERE state IN ({activeStates}) AND due_at IS NOT NULL AND due_at <= now()
                ORDER BY due_at, external_request_id
                FOR UPDATE SKIP LOCKED LIMIT @take)
            UPDATE workflow_external_requests request
            SET state = 'NoResponse', next_reminder_at = NULL, protected_capability = '',
                updated_at = now(), row_version = row_version + 1
            FROM candidates WHERE request.external_request_id = candidates.external_request_id
            RETURNING request.external_request_id, request.tenant_id, request.document_id,
                request.workflow_instance_id, request.node_id, request.participant_id,
                request.channel, request.reminder_count, request.row_version
            """);
        await RecordTransitionsAsync(noResponse, AuditAction.WorkflowExternalRequestNoResponse, "NoResponse");

        var reminders = await TransitionAsync($"""
            WITH candidates AS (
                SELECT external_request_id FROM workflow_external_requests
                WHERE state IN ({activeStates}) AND next_reminder_at <= now()
                  AND reminder_count < maximum_reminders
                  AND (due_at IS NULL OR due_at > now()) AND expires_at > now()
                ORDER BY next_reminder_at, external_request_id
                FOR UPDATE SKIP LOCKED LIMIT @take)
            UPDATE workflow_external_requests request
            SET reminder_count = reminder_count + 1,
                next_reminder_at = CASE
                    WHEN reminder_count + 1 < maximum_reminders THEN LEAST(
                        GREATEST(now(), next_reminder_at) + make_interval(secs => reminder_interval_seconds),
                        expires_at - interval '1 second')
                    ELSE NULL END,
                -- The final reminder still clears next_reminder_at. Only shorten the
                -- response deadline; never schedule another reminder after the cap.
                due_at = CASE WHEN request_payload_json->>'setupVersion'='1' AND reminder_count + 1 = maximum_reminders
                    THEN LEAST(COALESCE(due_at, expires_at), now() + make_interval(secs => reminder_interval_seconds))
                    ELSE due_at END,
                updated_at = now(), row_version = row_version + 1
            FROM candidates WHERE request.external_request_id = candidates.external_request_id
            RETURNING request.external_request_id, request.tenant_id, request.document_id,
                request.workflow_instance_id, request.node_id, request.participant_id,
                request.channel, request.reminder_count, request.row_version
            """);
        foreach (var item in reminders)
        {
            await using var delivery = new NpgsqlCommand("""
                INSERT INTO workflow_communication_deliveries (
                    communication_delivery_id, tenant_id, document_id, workflow_instance_id,
                    external_request_id, participant_id, channel, provider_key, template_key,
                    idempotency_key, state)
                VALUES (@id, @tenant, @document, @instance, @request, @participant, @channel,
                    'participant-preference', 'external-request-reminder', @idempotency, 'Queued')
                ON CONFLICT (tenant_id, idempotency_key) DO NOTHING
                """, connection, transaction);
            delivery.Parameters.AddWithValue("id", Guid.NewGuid());
            delivery.Parameters.AddWithValue("tenant", item.TenantId);
            delivery.Parameters.AddWithValue("document", item.DocumentId);
            delivery.Parameters.AddWithValue("instance", item.WorkflowInstanceId);
            delivery.Parameters.AddWithValue("request", item.RequestId);
            delivery.Parameters.AddWithValue("participant", item.ParticipantId);
            delivery.Parameters.AddWithValue("channel", item.Channel);
            delivery.Parameters.AddWithValue("idempotency",
                $"external:{item.RequestId:N}:reminder:{item.ReminderCount}");
            await delivery.ExecuteNonQueryAsync(cancellationToken);
        }
        await RecordTransitionsAsync(reminders,
            AuditAction.WorkflowExternalRequestReminderQueued, "ReminderQueued");

        await transaction.CommitAsync(cancellationToken);
        return new(expired.Count, noResponse.Count, reminders.Count, deliveryFailed.Count);
    }

    public async ValueTask<WorkflowCommunicationProcessingResult> ProcessCommunicationDeliveriesAsync(
        string workerId, string publicBaseUrl, int take, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(workerId))
            throw new ArgumentException("Communication worker ID is required.", nameof(workerId));
        if (!Uri.TryCreate(publicBaseUrl, UriKind.Absolute, out var baseUri)
            || baseUri.Scheme is not ("https" or "http")
            || baseUri.Scheme == "http" && !baseUri.IsLoopback)
            throw new ArgumentException("Public Workflow links require HTTPS, except for loopback development.", nameof(publicBaseUrl));
        var batch = Math.Clamp(take, 1, 200);
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        var reconciled = new List<CommunicationStateChange>();
        await using (var reconcile = new NpgsqlCommand("""
            UPDATE workflow_communication_deliveries delivery
            SET state = CASE job.status
                    WHEN 'Succeeded' THEN 'Delivered'
                    WHEN 'DeadLettered' THEN 'DeadLettered'
                    ELSE delivery.state END,
                delivered_at = CASE WHEN job.status = 'Succeeded' THEN job.sent_at ELSE delivery.delivered_at END,
                last_error_code = CASE WHEN job.status = 'DeadLettered' THEN job.last_error_code ELSE NULL END,
                updated_at = now()
            FROM email_notification_jobs job
            WHERE delivery.provider_key = 'contentverse-email'
              AND delivery.provider_message_id = job.notification_id::text
              AND ((job.status = 'Succeeded' AND delivery.state <> 'Delivered')
                OR (job.status = 'DeadLettered' AND delivery.state <> 'DeadLettered'))
            RETURNING delivery.communication_delivery_id, delivery.tenant_id,
                delivery.document_id, delivery.workflow_instance_id,
                delivery.external_request_id, delivery.state
            """, connection, transaction))
        await using (var reader = await reconcile.ExecuteReaderAsync(cancellationToken))
            while (await reader.ReadAsync(cancellationToken))
                reconciled.Add(new(reader.GetGuid(0), reader.GetString(1), reader.GetGuid(2),
                    reader.GetGuid(3), reader.IsDBNull(4) ? null : reader.GetGuid(4), reader.GetString(5)));
        await using (var reconcileSms = new NpgsqlCommand("""
            UPDATE workflow_communication_deliveries delivery
            SET state = CASE job.status
                    WHEN 'Succeeded' THEN 'Delivered'
                    WHEN 'DeadLettered' THEN 'DeadLettered'
                    ELSE delivery.state END,
                delivered_at = CASE WHEN job.status = 'Succeeded' THEN job.sent_at ELSE delivery.delivered_at END,
                last_error_code = CASE WHEN job.status = 'DeadLettered' THEN job.last_error_code ELSE NULL END,
                updated_at = now()
            FROM workflow_sms_notification_jobs job
            WHERE delivery.provider_key = 'contentverse-sms'
              AND delivery.provider_message_id = job.notification_id::text
              AND ((job.status = 'Succeeded' AND delivery.state <> 'Delivered')
                OR (job.status = 'DeadLettered' AND delivery.state <> 'DeadLettered'))
            RETURNING delivery.communication_delivery_id, delivery.tenant_id,
                delivery.document_id, delivery.workflow_instance_id,
                delivery.external_request_id, delivery.state
            """, connection, transaction))
        await using (var reader = await reconcileSms.ExecuteReaderAsync(cancellationToken))
            while (await reader.ReadAsync(cancellationToken))
                reconciled.Add(new(reader.GetGuid(0), reader.GetString(1), reader.GetGuid(2),
                    reader.GetGuid(3), reader.IsDBNull(4) ? null : reader.GetGuid(4), reader.GetString(5)));

        foreach (var change in reconciled)
        {
            if (change.ExternalRequestId is { } requestId && change.State == "Delivered")
            {
                await using var delivered = new NpgsqlCommand("""
                    UPDATE workflow_external_requests
                    SET state = CASE WHEN state IN ('Pending', 'Queued') THEN 'Delivered' ELSE state END,
                        delivered_at = COALESCE(delivered_at, now()), updated_at = now(),
                        row_version = CASE WHEN state IN ('Pending', 'Queued') THEN row_version + 1 ELSE row_version END
                    WHERE tenant_id = @tenant AND external_request_id = @request
                    RETURNING row_version
                    """, connection, transaction);
                delivered.Parameters.AddWithValue("tenant", change.TenantId);
                delivered.Parameters.AddWithValue("request", requestId);
                if (await delivered.ExecuteScalarAsync(cancellationToken) is long version)
                    await QueueProjectionEventAsync(connection, transaction, change.TenantId,
                        change.DocumentId, "ExternalRequestChanged", requestId, version, cancellationToken);
            }
            await InsertAuditAsync(connection, transaction, change.TenantId, $"workflow-worker:{workerId}",
                change.State == "Delivered" ? AuditAction.WorkflowCommunicationDelivered
                    : AuditAction.WorkflowCommunicationDeadLettered,
                "WorkflowCommunicationDelivery", change.DeliveryId, change.DocumentId,
                change.WorkflowInstanceId, null,
                new Dictionary<string, string> { ["state"] = change.State }, cancellationToken);
        }

        var claimed = new List<CommunicationClaim>();
        await using (var claim = new NpgsqlCommand("""
            WITH candidates AS (
                SELECT communication_delivery_id FROM workflow_communication_deliveries
                WHERE channel IN ('Email', 'Sms') AND state IN ('Queued', 'Failed')
                  AND available_at <= now() AND attempt_count < 5
                ORDER BY available_at, created_at
                FOR UPDATE SKIP LOCKED LIMIT @take)
            UPDATE workflow_communication_deliveries delivery
            SET state = 'Sending', attempt_count = attempt_count + 1, updated_at = now()
            FROM candidates
            WHERE delivery.communication_delivery_id = candidates.communication_delivery_id
            RETURNING delivery.communication_delivery_id, delivery.tenant_id,
                      delivery.document_id, delivery.workflow_instance_id
            """, connection, transaction))
        {
            claim.Parameters.AddWithValue("take", batch);
            await using var reader = await claim.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
                claimed.Add(new(reader.GetGuid(0), reader.GetString(1),
                    reader.GetGuid(2), reader.GetGuid(3)));
        }

        var queued = 0;
        var failed = 0;
        foreach (var claimContext in claimed)
        {
            var deliveryId = claimContext.DeliveryId;
            CommunicationEmailTarget? target;
            await using (var load = new NpgsqlCommand("""
                SELECT delivery.tenant_id, delivery.document_id, delivery.workflow_instance_id,
                       delivery.external_request_id, delivery.participant_id, document.room_id,
                       participant.display_name, participant.consent_status,
                       participant.communication_restrictions_json::text,
                       delivery.channel, contact.normalized_value, request.protected_capability,
                       delivery.template_key, instance.workflow_name, document.name,
                       COALESCE(request.request_payload_json->>'setupVersion'='1' AND request.request_payload_json->'invitation' IS NOT NULL,false)
                FROM workflow_communication_deliveries delivery
                JOIN documents document ON document.tenant_id = delivery.tenant_id
                    AND document.document_id = delivery.document_id
                JOIN workflow_instances instance ON instance.tenant_id = delivery.tenant_id
                    AND instance.workflow_instance_id = delivery.workflow_instance_id
                JOIN workflow_document_participants participant
                    ON participant.tenant_id = delivery.tenant_id
                    AND participant.participant_id = delivery.participant_id
                    AND participant.document_id = delivery.document_id
                LEFT JOIN workflow_external_requests request
                    ON request.tenant_id = delivery.tenant_id
                    AND request.external_request_id = delivery.external_request_id
                LEFT JOIN workflow_participant_contact_points contact
                    ON contact.tenant_id = participant.tenant_id
                    AND contact.participant_id = participant.participant_id
                    AND contact.channel = delivery.channel AND contact.is_primary AND contact.is_active
                    AND ((contact.verification_status = 'Verified' AND (request.request_payload_json->>'setupVersion' IS DISTINCT FROM '1' OR request.request_payload_json->'invitation' IS NULL))
                      OR (request.request_payload_json->>'setupVersion'='1' AND request.request_payload_json->'invitation' IS NOT NULL
                        AND contact.contact_point_id::text=request.request_payload_json->'invitation'->>'contactPointId'
                        AND workflow_external_invitation_matches(request)))
                WHERE delivery.tenant_id = @tenant
                  AND delivery.communication_delivery_id = @delivery
                  AND delivery.state = 'Sending'
                """, connection, transaction))
            {
                load.Parameters.AddWithValue("tenant", claimContext.TenantId);
                load.Parameters.AddWithValue("delivery", deliveryId);
                await using var reader = await load.ExecuteReaderAsync(cancellationToken);
                target = await reader.ReadAsync(cancellationToken)
                    ? new(reader.GetString(0), reader.GetGuid(1), reader.GetGuid(2),
                        reader.IsDBNull(3) ? null : reader.GetGuid(3), reader.GetGuid(4),
                        reader.GetGuid(5), reader.GetString(6), reader.GetString(7),
                        reader.GetString(8), reader.GetString(9),
                        reader.IsDBNull(10) ? null : reader.GetString(10),
                        reader.IsDBNull(11) ? null : reader.GetString(11),
                        reader.GetString(12), reader.GetString(13), reader.GetString(14),reader.GetBoolean(15))
                    : null;
            }
            string? failureCode = null;
            string? capabilityToken = null;
            if (target is null) failureCode = "CommunicationTargetUnavailable";
            else if (target.Destination is null) failureCode = $"Verified{target.Channel}Unavailable";
            else if (target.ConsentStatus is not ("Granted" or "NotRequired") && !(target.Invitation && target.ConsentStatus=="Unknown"))
                failureCode = "CommunicationConsentUnavailable";
            else if (CommunicationRestricted(target.CommunicationRestrictionsJson, target.Channel))
                failureCode = "CommunicationRestricted";
            (string Subject, string Body, string Format)? governedTemplate = null;
            if (target is not null)
            {
                governedTemplate = target.Invitation ? null : await ReadCommunicationTemplateAsync(
                    connection, transaction, target.TenantId, target.TemplateKey,
                    cancellationToken);
                if (target.ExternalRequestId is null && governedTemplate is null)
                    failureCode = "CommunicationTemplateUnavailable";
                else if (target.Channel == "Sms" && governedTemplate?.Format == "Html")
                    failureCode = "SmsTemplateMustBePlainText";
                if (target.ExternalRequestId is { } requestId)
                {
                    if (target.ProtectedCapability is null)
                        failureCode = "ProtectedCapabilityUnavailable";
                    else
                    {
                        try
                        {
                            capabilityToken = capabilityProtector.Unprotect(
                                target.TenantId, requestId, target.ProtectedCapability);
                        }
                        catch (Exception exception) when (exception is CryptographicException or FormatException)
                        {
                            failureCode = "ProtectedCapabilityInvalid";
                        }
                    }
                }
            }
            if (failureCode is not null || target is null)
            {
                var terminalCode = failureCode ?? "CommunicationTargetUnavailable";
                await MarkCommunicationDeadLetteredAsync(connection, transaction,
                    claimContext.TenantId, deliveryId, terminalCode, cancellationToken);
                failed++;
                await InsertAuditAsync(connection, transaction, claimContext.TenantId,
                    $"workflow-worker:{workerId}", AuditAction.WorkflowCommunicationDeadLettered,
                    "WorkflowCommunicationDelivery", deliveryId, claimContext.DocumentId,
                    claimContext.WorkflowInstanceId, null,
                    new Dictionary<string, string> { ["errorCode"] = terminalCode }, cancellationToken);
                continue;
            }

            var notificationId = Guid.NewGuid();
            var requestUrl = capabilityToken is null ? null
                : new Uri(baseUri, $"external-request/{Uri.EscapeDataString(capabilityToken)}").ToString();
            var encodeTemplateTokens = governedTemplate?.Format == "Html";
            string Token(string value) => encodeTemplateTokens
                ? WebUtility.HtmlEncode(value) : value;
            var tokens = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["participantName"] = Token(target.DisplayName),
                ["documentName"] = Token(target.DocumentName),
                ["workflowName"] = Token(target.WorkflowName),
                ["workflowInstanceId"] = target.WorkflowInstanceId.ToString(),
                ["externalRequestUrl"] = Token(requestUrl ?? string.Empty)
            };
            var subject = governedTemplate is { } configured
                ? RenderCommunicationTemplate(configured.Subject, tokens)
                : "Secure Contentverse document request";
            var body = target.Invitation
                ? $"<p>You have a private Contentverse request.</p><p><a href=\"{WebUtility.HtmlEncode(requestUrl)}\">Verify and open request</a></p><p>After confirmation, your task opens immediately. Verification does not submit the task or extend its deadline. This link expires automatically. Do not forward it.</p>"
                : governedTemplate is { } configuredBody
                ? RenderCommunicationTemplate(configuredBody.Body, tokens)
                : requestUrl is null
                    ? $"<p>Hello {WebUtility.HtmlEncode(target.DisplayName)},</p><p>You have a secure Contentverse document update.</p>"
                    : $"<p>Hello {WebUtility.HtmlEncode(target.DisplayName)},</p><p>An organization has requested information for a document.</p><p><a href=\"{WebUtility.HtmlEncode(requestUrl)}\">Open secure request</a></p><p>This private link expires automatically and should not be forwarded.</p>";
            var bodyFormat = governedTemplate?.Format ?? "Html";
            if (target.Channel == "Email")
            {
            await using (var enqueue = new NpgsqlCommand("""
                INSERT INTO email_notification_jobs (
                    notification_id, tenant_id, room_id, requested_by_user_id,
                    idempotency_key, correlation_id, to_addresses_json,
                    cc_addresses_json, bcc_addresses_json, subject, body,
                    body_format, max_attempts, created_at)
                VALUES (@id, @tenant, @room, @actor, @idempotency, @correlation,
                    @to, '[]'::jsonb, '[]'::jsonb, @subject, @body, @format, 5, now())
                ON CONFLICT (tenant_id, idempotency_key) WHERE idempotency_key IS NOT NULL
                DO NOTHING
                """, connection, transaction))
            {
                enqueue.Parameters.AddWithValue("id", notificationId);
                enqueue.Parameters.AddWithValue("tenant", target.TenantId);
                enqueue.Parameters.AddWithValue("room", target.RoomId);
                enqueue.Parameters.AddWithValue("actor", $"workflow-worker:{workerId}");
                enqueue.Parameters.AddWithValue("idempotency", $"workflow-delivery:{deliveryId:N}");
                enqueue.Parameters.AddWithValue("correlation", deliveryId.ToString());
                enqueue.Parameters.AddWithValue("to", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(new[] { target.Destination! }));
                enqueue.Parameters.AddWithValue("subject", subject);
                enqueue.Parameters.AddWithValue("body", body);
                enqueue.Parameters.AddWithValue("format", bodyFormat);
                await enqueue.ExecuteNonQueryAsync(cancellationToken);
            }
            await using (var findJob = new NpgsqlCommand("""
                SELECT notification_id FROM email_notification_jobs
                WHERE tenant_id = @tenant AND idempotency_key = @idempotency
                """, connection, transaction))
            {
                findJob.Parameters.AddWithValue("tenant", target.TenantId);
                findJob.Parameters.AddWithValue("idempotency", $"workflow-delivery:{deliveryId:N}");
                notificationId = (Guid)(await findJob.ExecuteScalarAsync(cancellationToken)
                    ?? throw new InvalidOperationException("Queued communication email could not be loaded."));
            }
            await using (var update = new NpgsqlCommand("""
                UPDATE workflow_communication_deliveries
                SET provider_key = 'contentverse-email', provider_message_id = @message,
                    state = 'Sending', updated_at = now(), last_error_code = NULL
                WHERE tenant_id = @tenant AND communication_delivery_id = @delivery
                """, connection, transaction))
            {
                update.Parameters.AddWithValue("tenant", target.TenantId);
                update.Parameters.AddWithValue("message", notificationId.ToString());
                update.Parameters.AddWithValue("delivery", deliveryId);
                await update.ExecuteNonQueryAsync(cancellationToken);
            }
            }
            else
            {
                var smsBody = governedTemplate is not null
                    ? body
                    : requestUrl is null
                        ? "You have a secure Contentverse document update."
                        : $"Secure Contentverse request: {requestUrl} Do not forward this private link.";
                if (smsBody.Length > 1_600)
                {
                    await MarkCommunicationDeadLetteredAsync(connection, transaction,
                        target.TenantId, deliveryId, "SmsTemplateTooLong", cancellationToken);
                    await InsertAuditAsync(connection, transaction, target.TenantId,
                        $"workflow-worker:{workerId}",
                        AuditAction.WorkflowCommunicationDeadLettered,
                        "WorkflowCommunicationDelivery", deliveryId,
                        target.DocumentId, target.WorkflowInstanceId, null,
                        new Dictionary<string, string>
                        { ["errorCode"] = "SmsTemplateTooLong" }, cancellationToken);
                    failed++;
                    continue;
                }
                await using (var enqueueSms = new NpgsqlCommand("""
                    INSERT INTO workflow_sms_notification_jobs (
                        notification_id, tenant_id, room_id, requested_by_user_id,
                        idempotency_key, correlation_id, to_phone, body,
                        max_attempts, created_at)
                    VALUES (@id, @tenant, @room, @actor, @idempotency,
                        @correlation, @to, @body, 5, now())
                    ON CONFLICT (tenant_id, idempotency_key) DO NOTHING
                    """, connection, transaction))
                {
                    enqueueSms.Parameters.AddWithValue("id", notificationId);
                    enqueueSms.Parameters.AddWithValue("tenant", target.TenantId);
                    enqueueSms.Parameters.AddWithValue("room", target.RoomId);
                    enqueueSms.Parameters.AddWithValue("actor", $"workflow-worker:{workerId}");
                    enqueueSms.Parameters.AddWithValue("idempotency", $"workflow-delivery:{deliveryId:N}");
                    enqueueSms.Parameters.AddWithValue("correlation", deliveryId.ToString());
                    enqueueSms.Parameters.AddWithValue("to", target.Destination!);
                    enqueueSms.Parameters.AddWithValue("body", smsBody);
                    await enqueueSms.ExecuteNonQueryAsync(cancellationToken);
                }
                await using (var findSms = new NpgsqlCommand("""
                    SELECT notification_id FROM workflow_sms_notification_jobs
                    WHERE tenant_id = @tenant AND idempotency_key = @idempotency
                    """, connection, transaction))
                {
                    findSms.Parameters.AddWithValue("tenant", target.TenantId);
                    findSms.Parameters.AddWithValue("idempotency", $"workflow-delivery:{deliveryId:N}");
                    notificationId = (Guid)(await findSms.ExecuteScalarAsync(cancellationToken)
                        ?? throw new InvalidOperationException("Queued communication SMS could not be loaded."));
                }
                await using var updateSms = new NpgsqlCommand("""
                    UPDATE workflow_communication_deliveries
                    SET provider_key = 'contentverse-sms', provider_message_id = @message,
                        state = 'Sending', updated_at = now(), last_error_code = NULL
                    WHERE tenant_id = @tenant AND communication_delivery_id = @delivery
                    """, connection, transaction);
                updateSms.Parameters.AddWithValue("tenant", target.TenantId);
                updateSms.Parameters.AddWithValue("message", notificationId.ToString());
                updateSms.Parameters.AddWithValue("delivery", deliveryId);
                await updateSms.ExecuteNonQueryAsync(cancellationToken);
            }
            await InsertAuditAsync(connection, transaction, target.TenantId, $"workflow-worker:{workerId}",
                AuditAction.WorkflowCommunicationQueued, "WorkflowCommunicationDelivery", deliveryId,
                target.DocumentId, target.WorkflowInstanceId, null,
                new Dictionary<string, string> { ["channel"] = target.Channel }, cancellationToken);
            queued++;
        }
        await transaction.CommitAsync(cancellationToken);
        return new(reconciled.Count, queued, failed);
    }

    public async ValueTask<WorkflowSearchProjectionProcessingResult> ProcessProjectionEventsAsync(
        string workerId, int take, CancellationToken cancellationToken = default)
    {
        if(string.IsNullOrWhiteSpace(workerId)||workerId.Length>200||workerId!=workerId.Trim()||
           workerId.Any(char.IsControl)||take is <1 or >200)
            throw new ArgumentException("Projection worker identity and batch size are invalid.",nameof(workerId));
        var batchSize=take;
        var claims = new List<ProjectionClaim>();
        await using (var connection = await dataSource.OpenConnectionAsync(cancellationToken))
        await using (var transaction = await connection.BeginTransactionAsync(cancellationToken))
        {
            await using var claim = new NpgsqlCommand("""
                WITH candidates AS (
                    SELECT projection_event_id
                    FROM workflow_search_projection_events
                    WHERE (state IN ('Pending', 'Failed') AND available_at <= now())
                       OR (state='Processing' AND lease_expires_at<=now())
                    ORDER BY created_at, projection_event_id
                    FOR UPDATE SKIP LOCKED
                    LIMIT @take)
                UPDATE workflow_search_projection_events event SET
                    state = 'Processing', attempt_count = event.attempt_count + 1,
                    locked_by=@worker,locked_at=now(),lease_expires_at=now()+interval '5 minutes',last_error_code=NULL
                FROM candidates
                WHERE event.projection_event_id = candidates.projection_event_id
                RETURNING event.projection_event_id, event.tenant_id,
                          event.document_id, event.attempt_count
                """, connection, transaction);
            claim.Parameters.AddWithValue("take", batchSize);
            claim.Parameters.AddWithValue("worker", workerId.Trim());
            await using var reader = await claim.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
                claims.Add(new(reader.GetGuid(0), reader.GetString(1), reader.GetGuid(2), reader.GetInt32(3)));
            await reader.DisposeAsync();
            await transaction.CommitAsync(cancellationToken);
        }

        var completed = 0;
        var failed = 0;
        var deadLettered = 0;
        foreach (var claim in claims)
        {
            try
            {
                await RebuildProjectionAsync(claim.TenantId, claim.DocumentId, cancellationToken);
                await using var success = dataSource.CreateCommand("""
                    UPDATE workflow_search_projection_events SET
                        state='Completed',locked_by=NULL,locked_at=NULL,lease_expires_at=NULL,
                        completed_at = now(), last_error_code = NULL
                    WHERE tenant_id=@tenant AND projection_event_id=@id AND state='Processing'
                      AND locked_by=@worker AND attempt_count=@attempt AND lease_expires_at>=now()
                    """);
                success.Parameters.AddWithValue("id", claim.EventId);
                success.Parameters.AddWithValue("tenant",claim.TenantId);
                success.Parameters.AddWithValue("worker", workerId.Trim());
                success.Parameters.AddWithValue("attempt",claim.AttemptCount);
                completed += await success.ExecuteNonQueryAsync(cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                var terminal = claim.AttemptCount >= 5;
                await using var failure = dataSource.CreateCommand("""
                    UPDATE workflow_search_projection_events SET
                        state=@state,locked_by=NULL,locked_at=NULL,lease_expires_at=NULL,
                        last_error_code = @error,
                        available_at=CASE WHEN @state='DeadLettered' THEN available_at
                            ELSE now()+make_interval(secs=>LEAST(300,power(2,attempt_count)::integer)) END,
                        completed_at=CASE WHEN @state='DeadLettered' THEN now() ELSE NULL END
                    WHERE tenant_id=@tenant AND projection_event_id=@id AND state='Processing'
                      AND locked_by=@worker AND attempt_count=@attempt AND lease_expires_at>=now()
                    """);
                failure.Parameters.AddWithValue("state", terminal ? "DeadLettered" : "Failed");
                failure.Parameters.AddWithValue("error", exception.GetType().Name[..Math.Min(120, exception.GetType().Name.Length)]);
                failure.Parameters.AddWithValue("id", claim.EventId);
                failure.Parameters.AddWithValue("tenant",claim.TenantId);
                failure.Parameters.AddWithValue("worker", workerId.Trim());
                failure.Parameters.AddWithValue("attempt",claim.AttemptCount);
                if(await failure.ExecuteNonQueryAsync(cancellationToken)==1)
                {if(terminal)deadLettered++;else failed++;}
            }
        }
        return new(claims.Count, completed, failed, deadLettered);
    }

    public async ValueTask<DocumentWorkflowProjection?> RebuildProjectionAsync(
        string tenantId, Guid documentId, CancellationToken cancellationToken = default)
    {
        await using var command = dataSource.CreateCommand("""
            INSERT INTO document_workflow_projections (
                tenant_id, document_id, room_id, workflow_instance_id, workflow_id,
                workflow_version_number, workflow_status, workflow_stage_key,
                workflow_stage_name, owner_user_id, current_assignee, due_at,
                sla_state, evidence_total, evidence_accepted, missing_evidence_count,
                external_response_status, last_external_contact_at,
                workflow_started_at, workflow_completed_at)
            SELECT d.tenant_id, d.document_id, d.room_id, w.workflow_instance_id,
                   w.workflow_id, w.workflow_version_number, w.status,
                   w.current_stage_key, w.current_stage_name, w.owner_user_id,
                   (SELECT COALESCE(NULLIF(item.assigned_user_id, ''), item.assigned_role)
                    FROM workflow_work_items item
                    WHERE item.tenant_id = d.tenant_id AND item.document_id = d.document_id
                      AND item.status = 'Open'
                    ORDER BY item.due_at NULLS LAST, item.created_at, item.work_item_id LIMIT 1),
                   LEAST(w.due_at,
                       (SELECT min(e.due_at) FROM workflow_evidence_requirements e
                        WHERE e.tenant_id = d.tenant_id AND e.document_id = d.document_id
                          AND e.state NOT IN ('NotRequired', 'Accepted', 'Waived', 'Superseded')),
                       (SELECT min(r.due_at) FROM workflow_external_requests r
                        WHERE r.tenant_id = d.tenant_id AND r.document_id = d.document_id
                          AND r.state NOT IN ('Completed', 'Expired', 'Revoked',
                              'DeliveryFailed', 'NoResponse', 'NeedsResolution'))),
                   w.sla_state,
                   (SELECT count(*)::integer FROM workflow_evidence_requirements e
                    WHERE e.tenant_id = d.tenant_id AND e.document_id = d.document_id
                      AND e.state NOT IN ('NotRequired', 'Superseded')),
                   (SELECT count(*)::integer FROM workflow_evidence_requirements e
                    WHERE e.tenant_id = d.tenant_id AND e.document_id = d.document_id
                      AND e.state IN ('Accepted', 'Waived')),
                   (SELECT count(*)::integer FROM workflow_evidence_requirements e
                    WHERE e.tenant_id = d.tenant_id AND e.document_id = d.document_id
                      AND e.state NOT IN ('NotRequired', 'Accepted', 'Waived', 'Superseded')),
                   (SELECT r.state FROM workflow_external_requests r
                    WHERE r.tenant_id = d.tenant_id AND r.document_id = d.document_id
                    ORDER BY r.updated_at DESC, r.external_request_id LIMIT 1),
                   (SELECT max(COALESCE(r.delivered_at, r.viewed_at, r.updated_at))
                    FROM workflow_external_requests r
                    WHERE r.tenant_id = d.tenant_id AND r.document_id = d.document_id),
                   w.started_at, w.completed_at
            FROM documents d
            LEFT JOIN LATERAL (
                SELECT instance.* FROM workflow_instances instance
                WHERE instance.tenant_id = d.tenant_id AND instance.document_id = d.document_id
                ORDER BY CASE WHEN instance.status IN ('Running', 'Failed') THEN 0 ELSE 1 END,
                         instance.updated_at DESC, instance.workflow_instance_id
                LIMIT 1) w ON true
            WHERE d.tenant_id = @tenant AND d.document_id = @document
              AND d.room_id IS NOT NULL
            ON CONFLICT (tenant_id, document_id) DO UPDATE SET
                room_id = EXCLUDED.room_id,
                workflow_instance_id = EXCLUDED.workflow_instance_id,
                workflow_id = EXCLUDED.workflow_id,
                workflow_version_number = EXCLUDED.workflow_version_number,
                workflow_status = EXCLUDED.workflow_status,
                workflow_stage_key = EXCLUDED.workflow_stage_key,
                workflow_stage_name = EXCLUDED.workflow_stage_name,
                owner_user_id = EXCLUDED.owner_user_id,
                current_assignee = EXCLUDED.current_assignee,
                due_at = EXCLUDED.due_at,
                sla_state = EXCLUDED.sla_state,
                evidence_total = EXCLUDED.evidence_total,
                evidence_accepted = EXCLUDED.evidence_accepted,
                missing_evidence_count = EXCLUDED.missing_evidence_count,
                external_response_status = EXCLUDED.external_response_status,
                last_external_contact_at = EXCLUDED.last_external_contact_at,
                workflow_started_at = EXCLUDED.workflow_started_at,
                workflow_completed_at = EXCLUDED.workflow_completed_at,
                projection_version = document_workflow_projections.projection_version + 1,
                updated_at = now()
            """);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("document", documentId);
        if (await command.ExecuteNonQueryAsync(cancellationToken) == 0) return null;
        return await FindProjectionAsync(tenantId, documentId, cancellationToken);
    }

    public async ValueTask<WorkflowSearchProjectionHealth> GetProjectionHealthAsync(
        string tenantId, CancellationToken cancellationToken = default)
    {
        await using var command = dataSource.CreateCommand("""
            SELECT count(*) FILTER (WHERE state = 'Pending')::integer,
                   count(*) FILTER (WHERE state = 'Processing')::integer,
                   count(*) FILTER (WHERE state = 'Failed')::integer,
                   count(*) FILTER (WHERE state = 'DeadLettered')::integer,
                   count(*) FILTER (WHERE state = 'Processing'
                       AND lease_expires_at<now())::integer,
                   min(created_at) FILTER (WHERE state IN ('Pending', 'Failed'))
            FROM workflow_search_projection_events
            WHERE tenant_id = @tenant
            """);
        command.Parameters.AddWithValue("tenant", tenantId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);
        return new(reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(2), reader.GetInt32(3),
            reader.GetInt32(4), reader.IsDBNull(5) ? null : reader.GetFieldValue<DateTimeOffset>(5),
            DateTimeOffset.UtcNow);
    }

    public async ValueTask<WorkflowAutomationHealth> GetAutomationHealthAsync(
        string tenantId, CancellationToken cancellationToken = default)
    {
        await using var command = dataSource.CreateCommand("""
            WITH insurance_adapter_health AS (
              SELECT
                count(*) FILTER (WHERE adapter.status='Active')::integer AS active_count,
                count(*) FILTER (WHERE adapter.status='Active' AND (
                  adapter.certification_expires_at IS NULL
                  OR adapter.connector_subject IS NULL
                  OR adapter.certification_expires_at<=now()+interval '30 days'
                  OR connection.connection_id IS NULL OR connection.status<>'Active'
                  OR adapter.certified_connection_version IS DISTINCT FROM connection.row_version
                  OR adapter.contract_version<>@insurance_contract
                  OR adapter.conformance_suite_version IS DISTINCT FROM @insurance_suite
                ))::integer AS attention_count,
                count(*) FILTER (WHERE adapter.status='Active'
                  AND adapter.certification_expires_at>now()
                  AND adapter.certification_expires_at<=now()+interval '30 days')::integer
                  AS expiring_count,
                count(*) FILTER (WHERE adapter.status='Active'
                  AND (adapter.certification_expires_at IS NULL
                    OR adapter.certification_expires_at<=now()))::integer AS expired_count,
                count(*) FILTER (WHERE adapter.status='Active' AND (
                  connection.connection_id IS NULL OR connection.status<>'Active'
                  OR adapter.certified_connection_version IS DISTINCT FROM connection.row_version
                ))::integer AS configuration_changed_count,
                count(*) FILTER (WHERE adapter.status='Active' AND (
                  adapter.contract_version<>@insurance_contract
                  OR adapter.conformance_suite_version IS DISTINCT FROM @insurance_suite
                ))::integer AS contract_outdated_count,
                min(adapter.certification_expires_at) FILTER (WHERE adapter.status='Active'
                  AND adapter.certification_expires_at>now()) AS next_expiry_at
              FROM insurance_connector_adapters adapter
              LEFT JOIN integration_connections connection
                ON connection.tenant_id=adapter.tenant_id
               AND connection.connection_id=adapter.connection_id
              WHERE adapter.tenant_id=@tenant
            )
            SELECT
              (SELECT count(*) FROM workflow_evidence_processing_jobs
                 WHERE tenant_id = @tenant AND status IN ('Pending','RetryScheduled'))::integer,
              (SELECT count(*) FROM workflow_evidence_processing_jobs
                 WHERE tenant_id = @tenant AND status = 'DeadLettered')::integer,
              (SELECT count(*) FROM workflow_integration_jobs
                 WHERE tenant_id = @tenant AND status IN ('Pending','RetryScheduled','AwaitingCallback'))::integer,
              (SELECT count(*) FROM workflow_integration_jobs
                 WHERE tenant_id = @tenant AND status = 'AwaitingCallback')::integer,
              (SELECT count(*) FROM workflow_integration_jobs
                 WHERE tenant_id = @tenant AND status = 'AwaitingCallback'
                   AND callback_expires_at <= now())::integer,
              (SELECT count(*) FROM workflow_integration_jobs
                 WHERE tenant_id = @tenant AND status IN ('DeadLettered','NeedsResolution'))::integer,
              (SELECT count(*) FROM workflow_integration_jobs
                 WHERE tenant_id = @tenant AND status = 'NeedsResolution'
                   AND last_error_code IN ('InsuranceCanonicalRequestInvalid',
                        'InsuranceCanonicalResponseInvalid',
                        'InsuranceSensitiveOutputDetected',
                        'InsuranceResponseCorrelationInvalid',
                        'InsuranceConnectionConfigurationChanged'))::integer,
              insurance.active_count,
              insurance.attention_count,
              insurance.expiring_count,
              insurance.expired_count,
              insurance.configuration_changed_count,
              insurance.contract_outdated_count,
              insurance.next_expiry_at,
              (SELECT count(*) FROM workflow_generation_jobs
                 WHERE tenant_id = @tenant AND status IN ('Pending','RetryScheduled'))::integer,
              (SELECT count(*) FROM workflow_generation_jobs
                 WHERE tenant_id = @tenant AND status = 'NeedsResolution')::integer,
              (SELECT count(*) FROM external_signature_envelopes
                 WHERE tenant_id = @tenant AND signed_version_id IS NULL
                   AND status IN ('Pending','Sending','Sent','Delivered','Completed','Failed'))::integer,
              (SELECT count(*) FROM external_signature_envelopes
                 WHERE tenant_id = @tenant AND status = 'NeedsAttention')::integer,
              (SELECT count(*) FROM workflow_communication_deliveries
                 WHERE tenant_id = @tenant AND state IN ('Queued','Sending','Failed'))::integer,
              (SELECT count(*) FROM workflow_communication_deliveries
                 WHERE tenant_id = @tenant AND state = 'DeadLettered')::integer,
              (SELECT count(*) FROM workflow_search_projection_events
                 WHERE tenant_id = @tenant AND state IN ('Pending','Failed'))::integer,
              (SELECT count(*) FROM workflow_search_projection_events
                 WHERE tenant_id = @tenant AND state = 'DeadLettered')::integer,
              ((SELECT count(*) FROM (
                 SELECT lease_expires_at FROM workflow_evidence_processing_jobs WHERE tenant_id=@tenant AND status='Processing'
                 UNION ALL SELECT lease_expires_at FROM workflow_integration_jobs WHERE tenant_id=@tenant AND status='Processing'
                 UNION ALL SELECT lease_expires_at FROM workflow_generation_jobs WHERE tenant_id=@tenant AND status='Processing'
                 UNION ALL SELECT lease_expires_at FROM workflow_search_projection_events WHERE tenant_id=@tenant AND state='Processing'
                 UNION ALL SELECT lease_expires_at FROM email_notification_jobs WHERE tenant_id=@tenant AND status='Processing'
                 UNION ALL SELECT lease_expires_at FROM workflow_sms_notification_jobs WHERE tenant_id=@tenant AND status='Processing'
               ) leases WHERE lease_expires_at>=now())
               + (SELECT count(*) FROM external_signature_envelopes
                    WHERE tenant_id = @tenant AND lease_owner IS NOT NULL
                      AND lease_expires_at >= now()))::integer,
              ((SELECT count(*) FROM (
                 SELECT lease_expires_at FROM workflow_evidence_processing_jobs WHERE tenant_id=@tenant AND status='Processing'
                 UNION ALL SELECT lease_expires_at FROM workflow_integration_jobs WHERE tenant_id=@tenant AND status='Processing'
                 UNION ALL SELECT lease_expires_at FROM workflow_generation_jobs WHERE tenant_id=@tenant AND status='Processing'
                 UNION ALL SELECT lease_expires_at FROM workflow_search_projection_events WHERE tenant_id=@tenant AND state='Processing'
                 UNION ALL SELECT lease_expires_at FROM email_notification_jobs WHERE tenant_id=@tenant AND status='Processing'
                 UNION ALL SELECT lease_expires_at FROM workflow_sms_notification_jobs WHERE tenant_id=@tenant AND status='Processing'
               ) leases WHERE lease_expires_at<now())
               + (SELECT count(*) FROM external_signature_envelopes
                    WHERE tenant_id = @tenant AND lease_owner IS NOT NULL
                      AND lease_expires_at < now()))::integer,
              (SELECT min(created_at) FROM (
                 SELECT created_at FROM workflow_evidence_processing_jobs WHERE tenant_id = @tenant AND status IN ('Pending','RetryScheduled')
                 UNION ALL SELECT created_at FROM workflow_integration_jobs WHERE tenant_id = @tenant AND status IN ('Pending','RetryScheduled','AwaitingCallback')
                 UNION ALL SELECT created_at FROM workflow_generation_jobs WHERE tenant_id = @tenant AND status IN ('Pending','RetryScheduled')
                 UNION ALL SELECT created_at FROM external_signature_envelopes WHERE tenant_id = @tenant
                   AND signed_version_id IS NULL AND status IN ('Pending','Sending','Sent','Delivered','Completed','Failed')
                 UNION ALL SELECT created_at FROM workflow_communication_deliveries WHERE tenant_id = @tenant
                   AND state IN ('Queued','Sending','Failed')
                 UNION ALL SELECT created_at FROM workflow_search_projection_events WHERE tenant_id = @tenant AND state IN ('Pending','Failed')
               ) pending),
              now()
            FROM insurance_adapter_health insurance
            """);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("insurance_contract",
            InsuranceConnectorContract.ContractVersion);
        command.Parameters.AddWithValue("insurance_suite",
            InsuranceConnectorContract.ConformanceSuiteVersion);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);
        return new(reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(2),
            reader.GetInt32(3), reader.GetInt32(4), reader.GetInt32(5),
            reader.GetInt32(6), reader.GetInt32(7), reader.GetInt32(8),
            reader.GetInt32(9), reader.GetInt32(10), reader.GetInt32(11),
            reader.GetInt32(12), reader.IsDBNull(13) ? null
                : reader.GetFieldValue<DateTimeOffset>(13),
            reader.GetInt32(14), reader.GetInt32(15), reader.GetInt32(16),
            reader.GetInt32(17), reader.GetInt32(18), reader.GetInt32(19),
            reader.GetInt32(20), reader.GetInt32(21), reader.GetInt32(22),
            reader.GetInt32(23), reader.IsDBNull(24) ? null
                : reader.GetFieldValue<DateTimeOffset>(24),
            reader.GetFieldValue<DateTimeOffset>(25));
    }

    public async ValueTask<WorkflowPilotMetrics> GetPilotMetricsAsync(
        string tenantId, DateTimeOffset windowFrom, DateTimeOffset windowTo,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(tenantId) || tenantId.Trim().Length > 200
            || windowFrom >= windowTo || windowTo > DateTimeOffset.UtcNow.AddMinutes(5)
            || windowTo - windowFrom > TimeSpan.FromDays(366))
            throw new ArgumentException(
                "Workflow pilot metrics require a tenant and a window of at most 366 days.");
        await using var command = dataSource.CreateCommand("""
            WITH window_instances AS (
                SELECT workflow_instance_id, document_id, status, started_at, completed_at
                FROM workflow_instances
                WHERE tenant_id = @tenant AND started_at >= @from AND started_at < @to
            ), window_documents AS (
                SELECT DISTINCT document_id FROM window_instances
            ), activations AS (
                SELECT workflow.workflow_id, workflow.created_at,
                       min(audit.occurred_at) AS activated_at
                FROM workflows workflow
                JOIN audit_events audit
                  ON audit.tenant_id = workflow.tenant_id
                 AND audit.action = 'workflow.activated'
                 AND audit.entity_type = 'Workflow'
                 AND audit.entity_id = CAST(workflow.workflow_id AS text)
                WHERE workflow.tenant_id = @tenant
                  AND audit.occurred_at >= @from AND audit.occurred_at < @to
                GROUP BY workflow.workflow_id, workflow.created_at
            ), repaired_instances AS (
                SELECT instance.workflow_instance_id
                FROM window_instances instance
                JOIN audit_events audit ON audit.tenant_id = @tenant
                 AND audit.action = 'workflow.instance_retried'
                 AND audit.entity_id = CAST(instance.workflow_instance_id AS text)
                UNION
                SELECT job.workflow_instance_id
                FROM workflow_integration_jobs job
                JOIN window_instances instance
                  ON instance.workflow_instance_id = job.workflow_instance_id
                JOIN audit_events audit ON audit.tenant_id = job.tenant_id
                 AND audit.action = 'workflow.automation_job_requeued'
                 AND audit.entity_id = CAST(job.workflow_integration_job_id AS text)
                WHERE job.tenant_id = @tenant
                UNION
                SELECT job.workflow_instance_id
                FROM workflow_generation_jobs job
                JOIN window_instances instance
                  ON instance.workflow_instance_id = job.workflow_instance_id
                JOIN audit_events audit ON audit.tenant_id = job.tenant_id
                 AND audit.action = 'workflow.automation_job_requeued'
                 AND audit.entity_id = CAST(job.workflow_generation_job_id AS text)
                WHERE job.tenant_id = @tenant
                UNION
                SELECT requirement.workflow_instance_id
                FROM workflow_evidence_processing_jobs job
                JOIN workflow_evidence_requirements requirement
                  ON requirement.tenant_id = job.tenant_id
                 AND requirement.evidence_requirement_id = job.evidence_requirement_id
                JOIN window_instances instance
                  ON instance.workflow_instance_id = requirement.workflow_instance_id
                JOIN audit_events audit ON audit.tenant_id = job.tenant_id
                 AND audit.action = 'workflow.automation_job_requeued'
                 AND audit.entity_id = CAST(job.evidence_processing_job_id AS text)
                WHERE job.tenant_id = @tenant
                UNION
                SELECT instance.workflow_instance_id
                FROM workflow_search_projection_events event
                JOIN window_instances instance ON instance.document_id = event.document_id
                 AND event.created_at >= instance.started_at
                 AND event.created_at < COALESCE(instance.completed_at, @to)
                JOIN audit_events audit ON audit.tenant_id = event.tenant_id
                 AND audit.action = 'workflow.automation_job_requeued'
                 AND audit.entity_id = CAST(event.projection_event_id AS text)
                WHERE event.tenant_id = @tenant
            ), submitted_evidence AS (
                SELECT requirement.evidence_requirement_id, requirement.state,
                    EXISTS (SELECT 1 FROM workflow_evidence_files file
                        WHERE file.tenant_id = requirement.tenant_id
                          AND file.evidence_requirement_id = requirement.evidence_requirement_id
                          AND file.review_state = 'Rejected') AS has_rejected_file,
                    EXISTS (SELECT 1 FROM workflow_external_requests request
                        WHERE request.tenant_id = requirement.tenant_id
                          AND request.evidence_requirement_id = requirement.evidence_requirement_id
                          AND (request.request_kind = 'Correction'
                            OR request.correction_round > 0)) AS has_correction
                FROM workflow_evidence_requirements requirement
                JOIN window_instances instance
                  ON instance.workflow_instance_id = requirement.workflow_instance_id
                WHERE requirement.tenant_id = @tenant
                  AND EXISTS (SELECT 1 FROM workflow_evidence_files file
                    WHERE file.tenant_id = requirement.tenant_id
                      AND file.evidence_requirement_id = requirement.evidence_requirement_id)
            )
            SELECT
              (SELECT count(*)::integer FROM activations) AS activation_count,
              (SELECT percentile_cont(0.5) WITHIN GROUP (ORDER BY
                    EXTRACT(EPOCH FROM (activated_at - created_at))::double precision) FROM activations)
                    AS median_configuration_seconds,
              (SELECT count(*)::integer FROM window_instances) AS instance_count,
              (SELECT count(*)::integer FROM window_instances WHERE status = 'Completed')
                    AS completed_count,
              (SELECT count(*)::integer FROM window_instances instance
                 WHERE status = 'Completed' AND NOT EXISTS (
                    SELECT 1 FROM repaired_instances repaired
                    WHERE repaired.workflow_instance_id = instance.workflow_instance_id))
                    AS completed_without_repair,
              (SELECT count(*)::double precision / NULLIF(
                    (SELECT count(*) FROM window_instances), 0)
                 FROM window_instances instance WHERE status = 'Completed'
                   AND NOT EXISTS (SELECT 1 FROM repaired_instances repaired
                     WHERE repaired.workflow_instance_id = instance.workflow_instance_id))
                    AS completion_without_repair_rate,
              (SELECT count(item.work_item_id)::double precision
                    / NULLIF(count(DISTINCT instance.document_id), 0)
                 FROM window_instances instance LEFT JOIN workflow_work_items item
                   ON item.tenant_id = @tenant
                  AND item.workflow_instance_id = instance.workflow_instance_id
                  AND item.status = 'Completed') AS average_manual_touches,
              (SELECT count(*)::integer FROM workflow_external_requests request
                 JOIN window_instances instance USING (workflow_instance_id)
                 WHERE request.tenant_id = @tenant) AS request_count,
              (SELECT count(*)::integer FROM workflow_external_requests request
                 JOIN window_instances instance USING (workflow_instance_id)
                 WHERE request.tenant_id = @tenant
                   AND request.delivered_at IS NOT NULL) AS request_delivered_count,
              (SELECT count(*)::integer FROM workflow_external_requests request
                 JOIN window_instances instance USING (workflow_instance_id)
                 WHERE request.tenant_id = @tenant
                   AND request.completed_at IS NOT NULL) AS request_completed_count,
              (SELECT (count(*) FILTER (WHERE request.delivered_at IS NOT NULL))::double precision
                    / NULLIF(count(*), 0) FROM workflow_external_requests request
                 JOIN window_instances instance USING (workflow_instance_id)
                 WHERE request.tenant_id = @tenant) AS delivery_rate,
              (SELECT (count(*) FILTER (WHERE request.completed_at IS NOT NULL))::double precision
                    / NULLIF(count(*), 0) FROM workflow_external_requests request
                 JOIN window_instances instance USING (workflow_instance_id)
                 WHERE request.tenant_id = @tenant) AS request_completion_rate,
              (SELECT COALESCE(sum(request.reminder_count), 0)::integer
                 FROM workflow_external_requests request
                 JOIN window_instances instance USING (workflow_instance_id)
                 WHERE request.tenant_id = @tenant) AS reminder_count,
              (SELECT count(*)::integer FROM submitted_evidence) AS submitted_evidence_count,
              (SELECT count(*)::integer FROM submitted_evidence
                 WHERE state = 'Accepted' AND NOT has_rejected_file AND NOT has_correction)
                    AS first_complete_count,
              (SELECT (count(*) FILTER (WHERE state = 'Accepted'
                    AND NOT has_rejected_file AND NOT has_correction))::double precision
                    / NULLIF(count(*), 0) FROM submitted_evidence) AS first_complete_rate,
              (SELECT count(*)::integer FROM submitted_evidence
                 WHERE state = 'Rejected' OR has_rejected_file) AS rejected_evidence_count,
              (SELECT count(*)::integer FROM submitted_evidence
                 WHERE has_correction) AS corrected_evidence_count,
              (SELECT (count(*) FILTER (WHERE state = 'Rejected' OR has_rejected_file))::double precision
                    / NULLIF(count(*), 0) FROM submitted_evidence) AS evidence_rejection_rate,
              (SELECT (count(*) FILTER (WHERE has_correction))::double precision
                    / NULLIF(count(*), 0) FROM submitted_evidence) AS evidence_correction_rate,
              (SELECT percentile_cont(0.5) WITHIN GROUP (ORDER BY
                    EXTRACT(EPOCH FROM (request.completed_at - request.created_at))::double precision)
                 FROM workflow_external_requests request
                 JOIN window_instances instance USING (workflow_instance_id)
                 WHERE request.tenant_id = @tenant
                   AND request.completed_at IS NOT NULL) AS median_external_wait_seconds,
              (SELECT percentile_cont(0.5) WITHIN GROUP (ORDER BY
                    EXTRACT(EPOCH FROM (completed_at - started_at))::double precision)
                 FROM window_instances WHERE completed_at IS NOT NULL)
                    AS median_workflow_duration_seconds,
              (SELECT count(*)::integer FROM workflow_work_items item
                 JOIN window_instances instance USING (workflow_instance_id)
                 WHERE item.tenant_id = @tenant AND item.due_at IS NOT NULL) AS sla_measured_count,
              (SELECT count(*)::integer FROM workflow_work_items item
                 JOIN window_instances instance USING (workflow_instance_id)
                 WHERE item.tenant_id = @tenant AND item.due_at IS NOT NULL
                   AND COALESCE(item.completed_at, @to) > item.due_at) AS sla_breached_count,
              (SELECT (count(*) FILTER (WHERE COALESCE(item.completed_at, @to) > item.due_at))::double precision
                    / NULLIF(count(*), 0) FROM workflow_work_items item
                 JOIN window_instances instance USING (workflow_instance_id)
                 WHERE item.tenant_id = @tenant AND item.due_at IS NOT NULL) AS sla_breach_rate,
              (SELECT count(*)::integer FROM workflow_search_projection_events event
                 JOIN window_documents document USING (document_id)
                 WHERE event.tenant_id = @tenant
                   AND event.created_at >= @from AND event.created_at < @to
                   AND event.state = 'Completed') AS projection_processed_count,
              (SELECT percentile_cont(0.5) WITHIN GROUP (ORDER BY
                    EXTRACT(EPOCH FROM (event.completed_at - event.created_at))::double precision)
                 FROM workflow_search_projection_events event
                 JOIN window_documents document USING (document_id)
                 WHERE event.tenant_id = @tenant
                   AND event.created_at >= @from AND event.created_at < @to
                   AND event.state = 'Completed' AND event.completed_at IS NOT NULL)
                    AS median_projection_latency_seconds,
              (SELECT count(*)::integer FROM workflow_search_projection_events event
                 JOIN window_documents document USING (document_id)
                 WHERE event.tenant_id = @tenant
                   AND event.created_at >= @from AND event.created_at < @to
                   AND event.state = 'DeadLettered') AS projection_dead_letter_count,
              (SELECT count(*)::integer FROM workflow_integration_jobs job
                 JOIN window_instances instance USING (workflow_instance_id)
                 WHERE job.tenant_id = @tenant) AS integration_job_count,
              (SELECT count(*)::integer FROM workflow_integration_jobs job
                 JOIN window_instances instance USING (workflow_instance_id)
                 WHERE job.tenant_id = @tenant AND job.attempt_count > 1) AS integration_retried_count,
              (SELECT count(*)::integer FROM workflow_integration_jobs job
                 JOIN window_instances instance USING (workflow_instance_id)
                 WHERE job.tenant_id = @tenant
                   AND job.status IN ('NeedsResolution','DeadLettered'))
                    AS integration_needs_resolution_count,
              (SELECT (count(*) FILTER (WHERE job.attempt_count > 1))::double precision
                    / NULLIF(count(*), 0) FROM workflow_integration_jobs job
                 JOIN window_instances instance USING (workflow_instance_id)
                 WHERE job.tenant_id = @tenant)
                    AS integration_retry_rate,
              (SELECT (count(*) FILTER (WHERE job.status IN ('NeedsResolution','DeadLettered')))::double precision
                    / NULLIF(count(*), 0) FROM workflow_integration_jobs job
                 JOIN window_instances instance USING (workflow_instance_id)
                 WHERE job.tenant_id = @tenant)
                    AS integration_needs_resolution_rate,
              now() AS sampled_at
            """);
        command.Parameters.AddWithValue("tenant", tenantId.Trim());
        command.Parameters.AddWithValue("from", windowFrom.ToUniversalTime());
        command.Parameters.AddWithValue("to", windowTo.ToUniversalTime());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);
        double? OptionalDouble(string name) => reader.IsDBNull(reader.GetOrdinal(name))
            ? null : reader.GetDouble(reader.GetOrdinal(name));
        int Integer(string name) => reader.GetInt32(reader.GetOrdinal(name));
        return new(windowFrom.ToUniversalTime(), windowTo.ToUniversalTime(),
            Integer("activation_count"), OptionalDouble("median_configuration_seconds"),
            Integer("instance_count"), Integer("completed_count"),
            Integer("completed_without_repair"), OptionalDouble("completion_without_repair_rate"),
            OptionalDouble("average_manual_touches"), Integer("request_count"),
            Integer("request_delivered_count"), Integer("request_completed_count"),
            OptionalDouble("delivery_rate"), OptionalDouble("request_completion_rate"),
            Integer("reminder_count"), Integer("submitted_evidence_count"),
            Integer("first_complete_count"), OptionalDouble("first_complete_rate"),
            Integer("rejected_evidence_count"), Integer("corrected_evidence_count"),
            OptionalDouble("evidence_rejection_rate"), OptionalDouble("evidence_correction_rate"),
            OptionalDouble("median_external_wait_seconds"),
            OptionalDouble("median_workflow_duration_seconds"), Integer("sla_measured_count"),
            Integer("sla_breached_count"), OptionalDouble("sla_breach_rate"),
            Integer("projection_processed_count"), OptionalDouble("median_projection_latency_seconds"),
            Integer("projection_dead_letter_count"), Integer("integration_job_count"),
            Integer("integration_retried_count"), Integer("integration_needs_resolution_count"),
            OptionalDouble("integration_retry_rate"),
            OptionalDouble("integration_needs_resolution_rate"),
            [
                "Employee follow-up volume outside recorded Workflow tasks",
                "Search authorization correctness (requires controlled authorization verification)",
                "Duplicate/orphan file incidents outside enforced database constraints",
                "Support requests caused by terminology or configuration complexity"
            ], reader.GetFieldValue<DateTimeOffset>(reader.GetOrdinal("sampled_at")));
    }

    public async ValueTask<IReadOnlyList<WorkflowAutomationJobSummary>> ListAutomationJobsAsync(
        string tenantId,
        bool attentionOnly,
        int take,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(tenantId) || take is < 1 or > 200)
            throw new ArgumentException("Automation job listing requires a tenant and a limit from 1 through 200.");
        await using var command = dataSource.CreateCommand("""
            WITH jobs AS (
                SELECT 'EvidenceProcessing'::text AS job_kind,
                    job.evidence_processing_job_id AS job_id, job.document_id,
                    requirement.workflow_instance_id, job.status, job.attempt_count,
                    job.maximum_attempts, job.last_error_code,
                    job.available_at,job.locked_at,job.lease_expires_at,
                    NULL::timestamptz AS callback_expires_at,
                    job.created_at,
                    job.status = 'DeadLettered' AS needs_attention
                FROM workflow_evidence_processing_jobs job
                JOIN workflow_evidence_requirements requirement
                  ON requirement.tenant_id = job.tenant_id
                 AND requirement.evidence_requirement_id = job.evidence_requirement_id
                WHERE job.tenant_id = @tenant
                UNION ALL
                SELECT 'Integration', workflow_integration_job_id, document_id,
                    workflow_instance_id, status, attempt_count, maximum_attempts,
                    last_error_code,available_at,locked_at,lease_expires_at,
                    callback_expires_at,
                    created_at, status IN ('DeadLettered','NeedsResolution')
                FROM workflow_integration_jobs WHERE tenant_id = @tenant
                UNION ALL
                SELECT 'Generation', workflow_generation_job_id, document_id,
                    workflow_instance_id, status, attempt_count, maximum_attempts,
                    last_error_code,available_at,locked_at,lease_expires_at,
                    NULL::timestamptz,
                    created_at, status = 'NeedsResolution'
                FROM workflow_generation_jobs WHERE tenant_id = @tenant
                UNION ALL
                SELECT 'Signature', envelope_request_id, document_id,
                    workflow_instance_id, status, attempt, maximum_attempts,
                    error_code, next_attempt_at,
                    CASE WHEN lease_owner IS NULL THEN NULL ELSE updated_at END,
                    lease_expires_at, NULL::timestamptz,
                    created_at, status = 'NeedsAttention'
                FROM external_signature_envelopes WHERE tenant_id = @tenant
                UNION ALL
                SELECT 'Communication', delivery.communication_delivery_id, delivery.document_id,
                    delivery.workflow_instance_id,
                    CASE WHEN delivery.external_request_id IS NOT NULL AND delivery.state = 'DeadLettered'
                        THEN 'DeliveryFailed' ELSE state END,
                    COALESCE(email_job.attempts,sms_job.attempts,delivery.attempt_count),
                    COALESCE(email_job.max_attempts,sms_job.max_attempts,5),
                    COALESCE(email_job.last_error_code,sms_job.last_error_code,delivery.last_error_code),
                    COALESCE(email_job.available_at,sms_job.available_at,delivery.available_at),
                    COALESCE(email_job.locked_at,sms_job.locked_at),
                    COALESCE(email_job.lease_expires_at,sms_job.lease_expires_at),
                    NULL::timestamptz, delivery.created_at, delivery.state = 'DeadLettered'
                FROM workflow_communication_deliveries delivery
                LEFT JOIN email_notification_jobs email_job
                  ON delivery.provider_key = 'contentverse-email'
                 AND email_job.tenant_id = delivery.tenant_id
                 AND email_job.notification_id::text = delivery.provider_message_id
                LEFT JOIN workflow_sms_notification_jobs sms_job
                  ON delivery.provider_key = 'contentverse-sms'
                 AND sms_job.tenant_id = delivery.tenant_id
                 AND sms_job.notification_id::text = delivery.provider_message_id
                WHERE delivery.tenant_id = @tenant
                UNION ALL
                SELECT 'SearchProjection', projection_event_id, document_id,
                    NULL::uuid, state, attempt_count, NULL::integer,
                    last_error_code,available_at,locked_at,lease_expires_at,
                    NULL::timestamptz,
                    created_at, state = 'DeadLettered'
                FROM workflow_search_projection_events WHERE tenant_id = @tenant)
            SELECT job_kind, job_id, document_id, workflow_instance_id, status,
                attempt_count, maximum_attempts, last_error_code, available_at,
                locked_at, lease_expires_at, callback_expires_at, created_at
            FROM jobs
            WHERE NOT @attention_only OR needs_attention
            ORDER BY needs_attention DESC, created_at DESC, job_id
            LIMIT @take
            """);
        command.Parameters.AddWithValue("tenant", tenantId.Trim());
        command.Parameters.AddWithValue("attention_only", attentionOnly);
        command.Parameters.AddWithValue("take", take);
        var values = new List<WorkflowAutomationJobSummary>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            values.Add(new(
                Enum.Parse<WorkflowAutomationJobKind>(reader.GetString(0)),
                reader.GetGuid(1), reader.GetGuid(2),
                reader.IsDBNull(3) ? null : reader.GetGuid(3), reader.GetString(4),
                reader.GetInt32(5), reader.IsDBNull(6) ? null : reader.GetInt32(6),
                reader.IsDBNull(7) ? null : reader.GetString(7),
                reader.GetFieldValue<DateTimeOffset>(8),
                reader.IsDBNull(9) ? null : reader.GetFieldValue<DateTimeOffset>(9),
                reader.IsDBNull(10) ? null : reader.GetFieldValue<DateTimeOffset>(10),
                reader.IsDBNull(11) ? null : reader.GetFieldValue<DateTimeOffset>(11),
                reader.GetFieldValue<DateTimeOffset>(12)));
        return values;
    }

    public async ValueTask<WorkflowAutomationRepairResult?> RepairAutomationJobAsync(
        RepairWorkflowAutomationJobCommand value,
        CancellationToken cancellationToken = default)
    {
        var reason = value.Reason?.Trim();
        if (string.IsNullOrWhiteSpace(reason) || reason.Length > 1_000)
            throw new ArgumentException("A recovery reason of at most 1000 characters is required.");
        if (string.IsNullOrWhiteSpace(value.ChangedBy) || value.ChangedBy.Trim().Length > 200)
            throw new ArgumentException("A bounded recovery actor is required.");
        var sql = value.JobKind switch
        {
            WorkflowAutomationJobKind.EvidenceProcessing => """
                UPDATE workflow_evidence_processing_jobs
                SET status = 'Pending', attempt_count = 0, available_at = now(),
                    locked_by=NULL,locked_at=NULL,lease_expires_at=NULL,completed_at=NULL,
                    last_error_code = NULL
                WHERE tenant_id = @tenant AND evidence_processing_job_id = @id
                  AND status = 'DeadLettered' RETURNING status, available_at
                """,
            WorkflowAutomationJobKind.Integration => """
                UPDATE workflow_integration_jobs
                SET status = 'Pending', attempt_count = 0, available_at = now(),
                    locked_by=NULL,locked_at=NULL,lease_expires_at=NULL,completed_at=NULL,
                    last_error_code = NULL, last_error_message = NULL,
                    callback_capability_hash = NULL, callback_expires_at = NULL
                WHERE tenant_id = @tenant AND workflow_integration_job_id = @id
                  AND status IN ('DeadLettered','NeedsResolution')
                  AND last_error_code IS DISTINCT FROM 'WorkflowRepeatStopped'
                  AND last_error_code IS DISTINCT FROM 'WorkflowRepeatResultUnknown'
                  AND last_error_code IS DISTINCT FROM 'InsuranceCanonicalRequestInvalid'
                  AND last_error_code IS DISTINCT FROM 'InsuranceConnectionConfigurationChanged'
                  AND last_error_code IS DISTINCT FROM 'IntegrationConnectionConfigurationChanged'
                RETURNING status, available_at
                """,
            WorkflowAutomationJobKind.Generation => """
                UPDATE workflow_generation_jobs
                SET status = 'Pending', attempt_count = 0, available_at = now(),
                    locked_by=NULL,locked_at=NULL,lease_expires_at=NULL,completed_at=NULL,
                    generated_content_item_id = NULL,
                    generated_item_version_id = NULL, last_error_code = NULL
                WHERE tenant_id = @tenant AND workflow_generation_job_id = @id
                  AND status = 'NeedsResolution'
                  AND last_error_code IS DISTINCT FROM 'WorkflowRepeatStopped'
                  AND last_error_code IS DISTINCT FROM 'WorkflowRepeatResultUnknown' RETURNING status, available_at
                """,
            WorkflowAutomationJobKind.Signature => """
                UPDATE external_signature_envelopes
                SET status = 'Pending', attempt = 0, next_attempt_at = now(),
                    lease_owner = NULL, lease_id = NULL, lease_expires_at = NULL,
                    completed_at = NULL, error_code = NULL, error_message = NULL,
                    updated_at = now()
                WHERE tenant_id = @tenant AND envelope_request_id = @id
                  AND status = 'NeedsAttention' AND signed_version_id IS NULL
                  AND error_code IS DISTINCT FROM 'WorkflowRepeatStopped'
                  AND error_code IS DISTINCT FROM 'WorkflowRepeatResultUnknown'
                RETURNING status, next_attempt_at
                """,
            WorkflowAutomationJobKind.Communication => """
                WITH target AS MATERIALIZED (
                    SELECT communication_delivery_id, tenant_id, provider_key,
                           provider_message_id
                    FROM workflow_communication_deliveries
                    WHERE tenant_id = @tenant AND communication_delivery_id = @id
                      AND state = 'DeadLettered' AND external_request_id IS NULL
                    FOR UPDATE),
                reset_email AS (
                    UPDATE email_notification_jobs job
                    SET status = 'Queued', attempts = 0, available_at = now(),
                        locked_by = NULL, locked_at = NULL, lease_expires_at = NULL,
                        sent_at = NULL,
                        last_error_code = NULL, last_error_message = NULL
                    FROM target
                    WHERE target.provider_key = 'contentverse-email'
                      AND job.tenant_id = target.tenant_id
                      AND CAST(job.notification_id AS text) = target.provider_message_id
                    RETURNING job.notification_id),
                reset_sms AS (
                    UPDATE workflow_sms_notification_jobs job
                    SET status = 'Queued', attempts = 0, available_at = now(),
                        locked_by = NULL, locked_at = NULL, lease_expires_at = NULL,
                        sent_at = NULL,
                        provider_message_id = NULL,
                        last_error_code = NULL, last_error_message = NULL
                    FROM target
                    WHERE target.provider_key = 'contentverse-sms'
                      AND job.tenant_id = target.tenant_id
                      AND CAST(job.notification_id AS text) = target.provider_message_id
                    RETURNING job.notification_id)
                UPDATE workflow_communication_deliveries delivery
                SET state = 'Queued', attempt_count = 0, available_at = now(),
                    last_error_code = NULL, delivered_at = NULL, updated_at = now()
                FROM target
                WHERE delivery.tenant_id = target.tenant_id
                  AND delivery.communication_delivery_id = target.communication_delivery_id
                RETURNING delivery.state, delivery.available_at
                """,
            WorkflowAutomationJobKind.SearchProjection => """
                UPDATE workflow_search_projection_events
                SET state = 'Pending', attempt_count = 0, available_at = now(),
                    locked_by=NULL,locked_at=NULL,lease_expires_at=NULL,completed_at=NULL,
                    last_error_code = NULL
                WHERE tenant_id = @tenant AND projection_event_id = @id
                  AND state = 'DeadLettered' RETURNING state, available_at
                """,
            _ => throw new ArgumentOutOfRangeException(nameof(value.JobKind))
        };
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("tenant", value.TenantId);
        command.Parameters.AddWithValue("id", value.JobId);
        WorkflowAutomationRepairResult? result;
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            if (!await reader.ReadAsync(cancellationToken))
            {
                await reader.DisposeAsync();
                await transaction.RollbackAsync(cancellationToken);
                return null;
            }
            result = new(value.JobKind, value.JobId, reader.GetString(0),
                reader.GetFieldValue<DateTimeOffset>(1));
        }
        await using (var audit = new NpgsqlCommand("""
            INSERT INTO audit_events (audit_event_id, tenant_id, user_id, action,
                entity_type, entity_id, succeeded, metadata_json, occurred_at)
            VALUES (@audit_id, @tenant, @actor, @action,
                'WorkflowAutomationJob', @entity_id, true, @metadata, now())
            """, connection, transaction))
        {
            audit.Parameters.AddWithValue("audit_id", Guid.NewGuid());
            audit.Parameters.AddWithValue("tenant", value.TenantId);
            audit.Parameters.AddWithValue("actor", value.ChangedBy.Trim());
            audit.Parameters.AddWithValue("action", AuditAction.WorkflowAutomationJobRequeued);
            audit.Parameters.AddWithValue("entity_id", value.JobId.ToString());
            audit.Parameters.AddWithValue("metadata", NpgsqlDbType.Jsonb,
                JsonSerializer.Serialize(new Dictionary<string, string>
                {
                    ["jobKind"] = value.JobKind.ToString(),
                    ["reason"] = reason
                }, JsonOptions));
            await audit.ExecuteNonQueryAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        return result;
    }

    private async ValueTask<DocumentWorkflowProjection?> FindProjectionAsync(
        string tenantId, Guid documentId, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand("""
            SELECT document_id, room_id, workflow_instance_id, workflow_id,
                   workflow_version_number, workflow_status, workflow_stage_key,
                   workflow_stage_name, owner_user_id, current_assignee, due_at,
                   sla_state, evidence_total, evidence_accepted, missing_evidence_count,
                   external_response_status, last_external_contact_at,
                   workflow_started_at, workflow_completed_at, projection_version, updated_at
            FROM document_workflow_projections
            WHERE tenant_id = @tenant AND document_id = @document
            """);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("document", documentId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadProjection(reader) : null;
    }

    private async ValueTask<IReadOnlyList<WorkflowDocumentParticipant>> ListParticipantsAsync(
        string tenantId, Guid documentId, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(ParticipantSql +
            " AND p.document_id = @document ORDER BY lower(p.role_name), lower(p.display_name), p.participant_id");
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("document", documentId);
        return await ReadParticipantsAsync(command, cancellationToken);
    }

    private async ValueTask<WorkflowDocumentParticipant?> FindParticipantAsync(
        string tenantId, Guid participantId, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(ParticipantSql + " AND p.participant_id = @participant");
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("participant", participantId);
        return (await ReadParticipantsAsync(command, cancellationToken)).SingleOrDefault();
    }

    private static async ValueTask<IReadOnlyList<WorkflowDocumentParticipant>> ReadParticipantsAsync(
        NpgsqlCommand command, CancellationToken cancellationToken)
    {
        var values = new List<WorkflowDocumentParticipant>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var contacts = JsonSerializer.Deserialize<List<ContactJson>>(reader.GetString(20), JsonOptions) ?? [];
            values.Add(new(
                reader.GetGuid(0), reader.GetGuid(1), reader.IsDBNull(2) ? null : reader.GetGuid(2),
                reader.GetString(3), reader.GetString(4), Enum.Parse<WorkflowParticipantType>(reader.GetString(5)),
                reader.GetString(6), reader.IsDBNull(7) ? null : reader.GetString(7),
                Enum.Parse<WorkflowCommunicationChannel>(reader.GetString(8)),
                reader.IsDBNull(9) ? null : reader.GetString(9), reader.IsDBNull(10) ? null : reader.GetString(10),
                Enum.Parse<WorkflowParticipantVerificationStatus>(reader.GetString(11)),
                Enum.Parse<WorkflowParticipantConsentStatus>(reader.GetString(12)),
                JsonSerializer.Deserialize<Dictionary<string, string>>(reader.GetString(13), JsonOptions) ?? [],
                Enum.Parse<WorkflowParticipantSource>(reader.GetString(14)),
                reader.IsDBNull(15) ? null : reader.GetString(15), reader.GetBoolean(16), reader.GetInt64(17),
                reader.GetFieldValue<DateTimeOffset>(18), reader.GetFieldValue<DateTimeOffset>(19),
                contacts.Select(contact => new WorkflowParticipantContactPoint(contact.ContactPointId,
                    Enum.Parse<WorkflowCommunicationChannel>(contact.Channel), contact.Label,
                    contact.NormalizedValue, contact.IsPrimary,
                    Enum.Parse<WorkflowParticipantVerificationStatus>(contact.VerificationStatus),
                    contact.VerifiedAt, contact.IsActive, contact.RowVersion)).ToArray()));
        }
        return values;
    }

    private async ValueTask<IReadOnlyList<WorkflowEvidenceRequirement>> ListEvidenceAsync(
        string tenantId, Guid documentId, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(EvidenceSql +
            " AND e.document_id = @document ORDER BY lower(e.label), e.evidence_requirement_id");
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("document", documentId);
        return await ReadEvidenceAsync(command, cancellationToken);
    }

    private async ValueTask<WorkflowEvidenceRequirement?> FindEvidenceAsync(
        string tenantId, Guid evidenceId, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(EvidenceSql + " AND e.evidence_requirement_id = @evidence");
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("evidence", evidenceId);
        return (await ReadEvidenceAsync(command, cancellationToken)).SingleOrDefault();
    }

    private static async ValueTask<IReadOnlyList<WorkflowEvidenceRequirement>> ReadEvidenceAsync(
        NpgsqlCommand command, CancellationToken cancellationToken)
    {
        var values = new List<WorkflowEvidenceRequirement>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var files = JsonSerializer.Deserialize<List<EvidenceFileJson>>(reader.GetString(24), JsonOptions) ?? [];
            values.Add(new(
                reader.GetGuid(0), reader.GetGuid(1), reader.IsDBNull(2) ? null : reader.GetGuid(2),
                reader.IsDBNull(3) ? null : reader.GetGuid(3), reader.GetString(4), reader.GetString(5),
                reader.IsDBNull(6) ? null : reader.GetString(6), reader.IsDBNull(7) ? null : reader.GetGuid(7),
                reader.GetString(8), reader.GetInt32(9), reader.GetInt32(10),
                JsonSerializer.Deserialize<string[]>(reader.GetString(11), JsonOptions) ?? [],
                reader.IsDBNull(12) ? null : reader.GetInt64(12), reader.GetString(13), reader.GetString(14),
                reader.GetString(15), reader.GetString(16), Enum.Parse<WorkflowEvidenceState>(reader.GetString(17)),
                reader.IsDBNull(18) ? null : reader.GetFieldValue<DateTimeOffset>(18),
                reader.IsDBNull(19) ? null : reader.GetString(19), reader.IsDBNull(20) ? null : reader.GetString(20),
                reader.IsDBNull(21) ? null : reader.GetFieldValue<DateTimeOffset>(21), reader.GetInt64(22),
                reader.GetFieldValue<DateTimeOffset>(23), reader.GetFieldValue<DateTimeOffset>(25),
                files.Select(file => new WorkflowEvidenceFile(file.EvidenceFileId, reader.GetGuid(0), file.DocumentId,
                    file.ContentItemId, file.ItemVersionId, file.SuppliedByParticipantId,
                    Enum.Parse<WorkflowEvidenceArrivalChannel>(file.ArrivalChannel), file.PlaintextSha256,
                    file.MalwareScanState, file.ProcessingResults, file.ReviewState, file.ReviewReason,
                    file.ReviewedBy, file.ReviewedAt, file.CreatedAt)).ToArray()));
        }
        return values;
    }

    private async ValueTask<IReadOnlyList<WorkflowExternalRequest>> ListRequestsAsync(
        string tenantId, Guid documentId, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand("""
            SELECT external_request_id, document_id, workflow_instance_id, node_id,
                   participant_id, evidence_requirement_id, request_kind, channel, state,
                   allowed_action, maximum_reminders, reminder_count,
                   maximum_correction_rounds, correction_round, due_at, expires_at,
                   next_reminder_at, delivered_at, viewed_at, completed_at, revoked_at,
                   row_version, created_at, updated_at
            FROM workflow_external_requests
            WHERE tenant_id = @tenant AND document_id = @document
            ORDER BY created_at DESC, external_request_id
            """);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("document", documentId);
        var values = new List<WorkflowExternalRequest>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            values.Add(new(reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetGuid(3),
                reader.GetGuid(4), reader.IsDBNull(5) ? null : reader.GetGuid(5),
                Enum.Parse<WorkflowExternalRequestKind>(reader.GetString(6)),
                Enum.Parse<WorkflowCommunicationChannel>(reader.GetString(7)),
                Enum.Parse<WorkflowExternalRequestState>(reader.GetString(8)), reader.GetString(9),
                reader.GetInt32(10), reader.GetInt32(11), reader.GetInt32(12), reader.GetInt32(13),
                reader.IsDBNull(14) ? null : reader.GetFieldValue<DateTimeOffset>(14),
                reader.GetFieldValue<DateTimeOffset>(15),
                reader.IsDBNull(16) ? null : reader.GetFieldValue<DateTimeOffset>(16),
                reader.IsDBNull(17) ? null : reader.GetFieldValue<DateTimeOffset>(17),
                reader.IsDBNull(18) ? null : reader.GetFieldValue<DateTimeOffset>(18),
                reader.IsDBNull(19) ? null : reader.GetFieldValue<DateTimeOffset>(19),
                reader.IsDBNull(20) ? null : reader.GetFieldValue<DateTimeOffset>(20),
                reader.GetInt64(21), reader.GetFieldValue<DateTimeOffset>(22),
                reader.GetFieldValue<DateTimeOffset>(23)));
        return values;
    }

    private async ValueTask<WorkflowExternalRequest?> FindExternalRequestByIdAsync(
        string tenantId, Guid requestId, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand("""
            SELECT external_request_id, document_id, workflow_instance_id, node_id,
                   participant_id, evidence_requirement_id, request_kind, channel, state,
                   allowed_action, maximum_reminders, reminder_count,
                   maximum_correction_rounds, correction_round, due_at, expires_at,
                   next_reminder_at, delivered_at, viewed_at, completed_at, revoked_at,
                   row_version, created_at, updated_at
            FROM workflow_external_requests
            WHERE tenant_id = @tenant AND external_request_id = @request
            """);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("request", requestId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadExternalRequest(reader) : null;
    }

    private async ValueTask<WorkflowExternalRequestPublicView?> FindExternalRequestPublicAsync(
        string capabilityHash, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand("""
            SELECT request.external_request_id, request.request_kind,
                   CASE WHEN request.expires_at <= now()
                             AND request.state IN ('Pending', 'Queued', 'Delivered', 'Viewed', 'PartiallyCompleted')
                        THEN 'Expired' ELSE request.state END,
                   CASE WHEN request.expires_at > now()
                             AND request.state IN ('Pending', 'Queued', 'Delivered', 'Viewed', 'PartiallyCompleted')
                        THEN request.allowed_action ELSE '' END,
                   CASE WHEN request.expires_at > now()
                             AND request.state IN ('Pending', 'Queued', 'Delivered', 'Viewed', 'PartiallyCompleted')
                        THEN evidence.label ELSE NULL END,
                   CASE WHEN request.expires_at > now()
                             AND request.state IN ('Pending', 'Queued', 'Delivered', 'Viewed', 'PartiallyCompleted')
                        THEN request.correction_round ELSE 0 END,
                   CASE WHEN request.expires_at > now()
                             AND request.state IN ('Pending', 'Queued', 'Delivered', 'Viewed', 'PartiallyCompleted')
                        THEN request.maximum_correction_rounds ELSE 0 END,
                   CASE WHEN request.expires_at > now()
                             AND request.state IN ('Pending', 'Queued', 'Delivered', 'Viewed', 'PartiallyCompleted')
                        THEN request.due_at ELSE NULL END,
                   request.expires_at, request.completed_at,
                   CASE WHEN request.expires_at > now()
                             AND request.state IN ('Pending', 'Queued', 'Delivered', 'Viewed', 'PartiallyCompleted')
                        THEN request.request_payload_json ELSE '{}'::jsonb END::text,
                   COALESCE(request.request_payload_json->>'setupVersion'='1' AND request.request_payload_json->'invitation' IS NOT NULL AND request.recipient_verified_at IS NULL,false),
                   workflow_external_invitation_matches(request)
            FROM workflow_external_requests request
            LEFT JOIN workflow_evidence_requirements evidence
              ON evidence.tenant_id = request.tenant_id
             AND evidence.evidence_requirement_id = request.evidence_requirement_id
            WHERE request.capability_hash = @hash
            """);
        command.Parameters.AddWithValue("hash", capabilityHash);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        var payload = JsonSerializer.Deserialize<ExternalRequestPayload>(reader.GetString(10), JsonOptions);
        var configured = WorkflowConfiguredExternalRequest.Read(reader.GetString(10));
        var informationFields = (payload?.InformationFields ?? []).Select(field =>
            new WorkflowExternalInformationField(field.Key, field.Label, field.FieldType,
                field.Required, field.MaximumLength)).ToArray();
        var view = new WorkflowExternalRequestPublicView(reader.GetGuid(0), Enum.Parse<WorkflowExternalRequestKind>(reader.GetString(1)),
            Enum.Parse<WorkflowExternalRequestState>(reader.GetString(2)), reader.GetString(3),
            reader.IsDBNull(4) ? null : reader.GetString(4), reader.GetInt32(5), reader.GetInt32(6),
            reader.IsDBNull(7) ? null : reader.GetFieldValue<DateTimeOffset>(7),
            reader.GetFieldValue<DateTimeOffset>(8),
            reader.IsDBNull(9) ? null : reader.GetFieldValue<DateTimeOffset>(9),
            informationFields);
        var active=view.State is WorkflowExternalRequestState.Pending or WorkflowExternalRequestState.Queued or WorkflowExternalRequestState.Delivered or WorkflowExternalRequestState.Viewed or WorkflowExternalRequestState.PartiallyCompleted;
        if(active && !reader.GetBoolean(12)) return null;
        if(active && reader.GetBoolean(11)) return view with {VerificationRequired=true,AllowedAction="VerifyRecipient",EvidenceLabel=null,InformationFields=[],Instructions=null,RequestedItems=null};
        await reader.DisposeAsync();
        return configured is null ? view : await ConfigurePublicRequestAsync(view,configured,capabilityHash,cancellationToken);
    }

    private static WorkflowExternalRequest ReadExternalRequest(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetGuid(3),
        reader.GetGuid(4), reader.IsDBNull(5) ? null : reader.GetGuid(5),
        Enum.Parse<WorkflowExternalRequestKind>(reader.GetString(6)),
        Enum.Parse<WorkflowCommunicationChannel>(reader.GetString(7)),
        Enum.Parse<WorkflowExternalRequestState>(reader.GetString(8)), reader.GetString(9),
        reader.GetInt32(10), reader.GetInt32(11), reader.GetInt32(12), reader.GetInt32(13),
        reader.IsDBNull(14) ? null : reader.GetFieldValue<DateTimeOffset>(14),
        reader.GetFieldValue<DateTimeOffset>(15),
        reader.IsDBNull(16) ? null : reader.GetFieldValue<DateTimeOffset>(16),
        reader.IsDBNull(17) ? null : reader.GetFieldValue<DateTimeOffset>(17),
        reader.IsDBNull(18) ? null : reader.GetFieldValue<DateTimeOffset>(18),
        reader.IsDBNull(19) ? null : reader.GetFieldValue<DateTimeOffset>(19),
        reader.IsDBNull(20) ? null : reader.GetFieldValue<DateTimeOffset>(20),
        reader.GetInt64(21), reader.GetFieldValue<DateTimeOffset>(22),
        reader.GetFieldValue<DateTimeOffset>(23));

    private async ValueTask<IReadOnlyList<WorkflowCommunicationDelivery>> ListCommunicationsAsync(
        string tenantId, Guid documentId, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand("""
            SELECT communication_delivery_id, document_id, workflow_instance_id,
                   external_request_id, participant_id, channel, provider_key,
                   template_key, state, attempt_count, last_error_code, available_at,
                   sent_at, delivered_at, created_at, updated_at
            FROM workflow_communication_deliveries
            WHERE tenant_id = @tenant AND document_id = @document
            ORDER BY created_at DESC, communication_delivery_id
            """);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("document", documentId);
        var values = new List<WorkflowCommunicationDelivery>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            values.Add(new(reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2),
                reader.IsDBNull(3) ? null : reader.GetGuid(3), reader.GetGuid(4),
                Enum.Parse<WorkflowCommunicationChannel>(reader.GetString(5)), reader.GetString(6),
                reader.GetString(7), Enum.Parse<WorkflowCommunicationDeliveryState>(reader.GetString(8)),
                reader.GetInt32(9), reader.IsDBNull(10) ? null : reader.GetString(10),
                reader.GetFieldValue<DateTimeOffset>(11),
                reader.IsDBNull(12) ? null : reader.GetFieldValue<DateTimeOffset>(12),
                reader.IsDBNull(13) ? null : reader.GetFieldValue<DateTimeOffset>(13),
                reader.GetFieldValue<DateTimeOffset>(14), reader.GetFieldValue<DateTimeOffset>(15)));
        return values;
    }

    private async ValueTask<IReadOnlyList<WorkflowSupportingFileLink>> ListSupportingFilesAsync(
        string tenantId, Guid documentId, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand("""
            SELECT link.supporting_file_link_id, link.document_id,
                   link.workflow_instance_id, link.node_id, link.content_item_id,
                   link.item_version_id, link.source_kind, link.destination,
                   version.name, version.media_type, link.created_at
            FROM workflow_supporting_file_links link
            JOIN document_content_item_versions version
              ON version.tenant_id = link.tenant_id
             AND version.content_item_id = link.content_item_id
             AND version.item_version_id = link.item_version_id
            WHERE link.tenant_id = @tenant AND link.document_id = @document
            ORDER BY link.created_at DESC, link.supporting_file_link_id
            """);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("document", documentId);
        var values = new List<WorkflowSupportingFileLink>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            values.Add(new(reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2),
                reader.GetGuid(3), reader.GetGuid(4), reader.GetGuid(5), reader.GetString(6),
                reader.GetString(7), reader.GetString(8), reader.GetString(9),
                reader.GetFieldValue<DateTimeOffset>(10)));
        return values;
    }

    private static async ValueTask EnsureDocumentContextAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string tenantId,
        Guid documentId, Guid? workflowInstanceId, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            SELECT EXISTS (
                SELECT 1 FROM documents d
                WHERE d.tenant_id = @tenant AND d.document_id = @document
                  AND (@instance IS NULL OR EXISTS (
                      SELECT 1 FROM workflow_instances w
                      WHERE w.tenant_id = d.tenant_id AND w.document_id = d.document_id
                        AND w.workflow_instance_id = @instance)))
            """, connection, transaction);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("document", documentId);
        AddNullableGuid(command, "instance", workflowInstanceId);
        if (!(bool)(await command.ExecuteScalarAsync(cancellationToken) ?? false))
            throw new UnifiedDocumentWorkflowNotFoundException("The tenant Document or Workflow instance was not found.");
    }

    private static async ValueTask EnsureParticipantDocumentAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string tenantId,
        Guid documentId, Guid participantId, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            SELECT EXISTS (SELECT 1 FROM workflow_document_participants
                WHERE tenant_id = @tenant AND document_id = @document
                  AND participant_id = @participant AND is_active = true)
            """, connection, transaction);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("document", documentId);
        command.Parameters.AddWithValue("participant", participantId);
        if (!(bool)(await command.ExecuteScalarAsync(cancellationToken) ?? false))
            throw new UnifiedDocumentWorkflowValidationException(
                "The responsible participant must belong to the same Document.");
    }

    private static async ValueTask EnsureExternalRequestContextAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string tenantId,
        Guid documentId, Guid workflowInstanceId, Guid nodeId, Guid participantId,
        WorkflowExternalRequestKind requestKind,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            SELECT node ->> 'nodeType'
            FROM workflow_instances instance
            JOIN workflow_versions version
              ON version.workflow_id = instance.workflow_id
             AND version.version_number = instance.workflow_version_number
            JOIN workflows workflow
              ON workflow.workflow_id = version.workflow_id
             AND workflow.tenant_id = instance.tenant_id
            JOIN workflow_document_participants participant
              ON participant.tenant_id = instance.tenant_id
             AND participant.document_id = instance.document_id
             AND participant.participant_id = @participant
             AND participant.is_active = true
             AND (participant.workflow_instance_id IS NULL
                  OR participant.workflow_instance_id = instance.workflow_instance_id)
            CROSS JOIN LATERAL jsonb_array_elements(version.graph_json -> 'nodes') node
            WHERE instance.tenant_id = @tenant
              AND instance.document_id = @document
              AND instance.workflow_instance_id = @instance
              AND instance.status = 'Running'
              AND lower(node ->> 'nodeId') = lower(@node)
            """, connection, transaction);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("document", documentId);
        command.Parameters.AddWithValue("instance", workflowInstanceId);
        command.Parameters.AddWithValue("node", nodeId.ToString());
        command.Parameters.AddWithValue("participant", participantId);
        var nodeType = await command.ExecuteScalarAsync(cancellationToken) as string;
        var expectedNodeType = requestKind == WorkflowExternalRequestKind.Correction
            ? WorkflowNodeType.RequestCorrection.ToString()
            : WorkflowNodeType.ExternalRequest.ToString();
        if (!string.Equals(nodeType, expectedNodeType, StringComparison.Ordinal))
            throw new UnifiedDocumentWorkflowValidationException(
                "The running Workflow instance, governed request node, and active participant must belong to the same Document and Workflow context.");
    }

    private static async ValueTask<LockedParticipant?> LockParticipantAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string tenantId,
        Guid participantId, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            SELECT document_id, workflow_instance_id, role_code, role_name,
                   participant_type, display_name, preferred_channel,
                   verification_status, consent_status, source_type,
                   is_active, row_version
            FROM workflow_document_participants
            WHERE tenant_id = @tenant AND participant_id = @participant
            FOR UPDATE
            """, connection, transaction);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("participant", participantId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken)
            ? new(reader.GetGuid(0), reader.IsDBNull(1) ? null : reader.GetGuid(1),
                reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.GetString(5),
                reader.GetString(6), reader.GetString(7), reader.GetString(8), reader.GetString(9),
                reader.GetBoolean(10), reader.GetInt64(11))
            : null;
    }

    private static void AddParticipantParameters(
        NpgsqlCommand command, SaveWorkflowParticipantCommand value, Guid participantId)
    {
        command.Parameters.AddWithValue("id", participantId);
        command.Parameters.AddWithValue("tenant", value.TenantId);
        command.Parameters.AddWithValue("document", value.DocumentId);
        AddNullableGuid(command, "instance", value.WorkflowInstanceId);
        command.Parameters.AddWithValue("role_code", value.RoleCode.Trim());
        command.Parameters.AddWithValue("role_name", value.RoleName.Trim());
        command.Parameters.AddWithValue("participant_type", value.ParticipantType.ToString());
        command.Parameters.AddWithValue("display_name", value.DisplayName.Trim());
        AddNullableText(command, "organization_name", value.OrganizationName);
        command.Parameters.AddWithValue("preferred_channel", value.PreferredChannel.ToString());
        AddNullableText(command, "language_code", value.LanguageCode);
        AddNullableText(command, "time_zone_id", value.TimeZoneId);
        command.Parameters.AddWithValue("verification_status", value.VerificationStatus.ToString());
        command.Parameters.AddWithValue("consent_status", value.ConsentStatus.ToString());
        AddJson(command, "restrictions", JsonSerializer.Serialize(value.CommunicationRestrictions, JsonOptions));
        command.Parameters.AddWithValue("source_type", value.Source.ToString());
        AddNullableText(command, "source_reference", value.SourceReference);
        command.Parameters.AddWithValue("actor", value.ChangedBy);
    }

    private static async ValueTask SaveContactPointsAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction,
        SaveWorkflowParticipantCommand command, Guid participantId,
        IReadOnlyList<SaveWorkflowParticipantContactPoint> values,
        CancellationToken cancellationToken)
    {
        var retained = values.Where(value => value.ContactPointId is not null)
            .Select(value => value.ContactPointId!.Value).ToArray();
        var retired = new List<ContactHistorySnapshot>();
        await using (var retire = new NpgsqlCommand("""
            UPDATE workflow_participant_contact_points
            SET is_active = false, is_primary = false,
                row_version = row_version + 1, updated_at = now()
            WHERE tenant_id = @tenant AND participant_id = @participant
              AND is_active = true AND NOT (contact_point_id = ANY(@retained))
            RETURNING contact_point_id, channel, value_hash, is_primary,
                      verification_status, row_version
            """, connection, transaction))
        {
            retire.Parameters.AddWithValue("tenant", command.TenantId);
            retire.Parameters.AddWithValue("participant", participantId);
            retire.Parameters.AddWithValue("retained", retained);
            await using var reader = await retire.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
                retired.Add(new(reader.GetGuid(0), reader.GetString(1), reader.GetString(2),
                    reader.GetBoolean(3), reader.GetString(4), reader.GetInt64(5)));
        }
        foreach (var contact in retired)
            await InsertContactHistoryAsync(connection, transaction, command, participantId,
                contact, "Deactivated", cancellationToken);

        foreach (var value in values)
        {
            var normalized = UnifiedDocumentWorkflowValidator.NormalizeContactPoint(value);
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized))).ToLowerInvariant();
            if (value.ContactPointId is null)
            {
                var contactPointId = Guid.NewGuid();
                await using var insert = new NpgsqlCommand("""
                    INSERT INTO workflow_participant_contact_points (
                        contact_point_id, tenant_id, participant_id, channel, label,
                        normalized_value, value_hash, is_primary, verification_status,
                        verified_at)
                    VALUES (@id, @tenant, @participant, @channel, @label, @value,
                        @hash, @primary, @verification,
                        CASE WHEN @verification = 'Verified' THEN now() ELSE NULL END)
                    """, connection, transaction);
                AddContactParameters(insert, value, contactPointId, command.TenantId,
                    participantId, normalized, hash);
                await insert.ExecuteNonQueryAsync(cancellationToken);
                await InsertContactHistoryAsync(connection, transaction, command, participantId,
                    new(contactPointId, value.Channel.ToString(), hash, value.IsPrimary,
                        value.VerificationStatus.ToString(), 1), "Created", cancellationToken);
            }
            else
            {
                await using var update = new NpgsqlCommand("""
                    UPDATE workflow_participant_contact_points SET
                        channel = @channel, label = @label, normalized_value = @value,
                        value_hash = @hash, is_primary = @primary,
                        verification_status = @verification,
                        verified_at = CASE WHEN @verification = 'Verified'
                            THEN COALESCE(verified_at, now()) ELSE NULL END,
                        is_active = true, row_version = row_version + 1, updated_at = now()
                    WHERE tenant_id = @tenant AND participant_id = @participant
                      AND contact_point_id = @id AND row_version = @expected
                    RETURNING row_version
                    """, connection, transaction);
                AddContactParameters(update, value, value.ContactPointId.Value, command.TenantId,
                    participantId, normalized, hash);
                update.Parameters.AddWithValue("expected", value.ExpectedRowVersion
                    ?? throw new UnifiedDocumentWorkflowConcurrencyException(
                        "The current contact point row version is required."));
                var rowVersion = await update.ExecuteScalarAsync(cancellationToken);
                if (rowVersion is not long nextRowVersion)
                    throw new UnifiedDocumentWorkflowConcurrencyException(
                        "A contact point changed after it was loaded. Refresh and try again.");
                await InsertContactHistoryAsync(connection, transaction, command, participantId,
                    new(value.ContactPointId.Value, value.Channel.ToString(), hash, value.IsPrimary,
                        value.VerificationStatus.ToString(), nextRowVersion), "Updated",
                    cancellationToken);
            }
        }
    }

    private static async ValueTask InsertContactHistoryAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction,
        SaveWorkflowParticipantCommand command, Guid participantId,
        ContactHistorySnapshot contact, string action, CancellationToken cancellationToken)
    {
        await using var history = new NpgsqlCommand("""
            INSERT INTO workflow_participant_contact_history (
                contact_history_id, tenant_id, participant_id, contact_point_id,
                workflow_instance_id, node_id, actor_id, action, channel, value_hash,
                is_primary, verification_status, contact_row_version)
            VALUES (@id, @tenant, @participant, @contact, @instance, @node, @actor,
                @action, @channel, @hash, @primary, @verification, @version)
            """, connection, transaction);
        history.Parameters.AddWithValue("id", Guid.NewGuid());
        history.Parameters.AddWithValue("tenant", command.TenantId);
        history.Parameters.AddWithValue("participant", participantId);
        history.Parameters.AddWithValue("contact", contact.ContactPointId);
        AddNullableGuid(history, "instance", command.WorkflowInstanceId);
        AddNullableGuid(history, "node", command.NodeId);
        history.Parameters.AddWithValue("actor", command.ChangedBy);
        history.Parameters.AddWithValue("action", action);
        history.Parameters.AddWithValue("channel", contact.Channel);
        history.Parameters.AddWithValue("hash", contact.ValueHash);
        history.Parameters.AddWithValue("primary", contact.IsPrimary);
        history.Parameters.AddWithValue("verification", contact.VerificationStatus);
        history.Parameters.AddWithValue("version", contact.RowVersion);
        await history.ExecuteNonQueryAsync(cancellationToken);
    }

    private static void AddContactParameters(NpgsqlCommand command,
        SaveWorkflowParticipantContactPoint value, Guid id, string tenantId,
        Guid participantId, string normalized, string hash)
    {
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("participant", participantId);
        command.Parameters.AddWithValue("channel", value.Channel.ToString());
        command.Parameters.AddWithValue("label", value.Label.Trim());
        command.Parameters.AddWithValue("value", normalized);
        command.Parameters.AddWithValue("hash", hash);
        command.Parameters.AddWithValue("primary", value.IsPrimary);
        command.Parameters.AddWithValue("verification", value.VerificationStatus.ToString());
    }

    private static async ValueTask InsertParticipantHistoryAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction,
        SaveWorkflowParticipantCommand value, Guid participantId,
        LockedParticipant? current, long nextVersion, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            INSERT INTO workflow_participant_history (
                participant_history_id, tenant_id, participant_id,
                workflow_instance_id, node_id, actor_id, before_json, after_json)
            VALUES (@id, @tenant, @participant, @instance, @node, @actor, @before, @after)
            """, connection, transaction);
        command.Parameters.AddWithValue("id", Guid.NewGuid());
        command.Parameters.AddWithValue("tenant", value.TenantId);
        command.Parameters.AddWithValue("participant", participantId);
        AddNullableGuid(command, "instance", value.WorkflowInstanceId);
        AddNullableGuid(command, "node", value.NodeId);
        command.Parameters.AddWithValue("actor", value.ChangedBy);
        AddJson(command, "before", JsonSerializer.Serialize(current is null ? null : new
        {
            current.RoleCode, current.RoleName, current.ParticipantType,
            current.DisplayName, current.PreferredChannel,
            current.VerificationStatus, current.ConsentStatus,
            current.SourceType, current.IsActive, current.RowVersion
        }, JsonOptions));
        AddJson(command, "after", JsonSerializer.Serialize(new
        {
            RoleCode = value.RoleCode.Trim(), RoleName = value.RoleName.Trim(),
            ParticipantType = value.ParticipantType.ToString(), DisplayName = value.DisplayName.Trim(),
            PreferredChannel = value.PreferredChannel.ToString(),
            VerificationStatus = value.VerificationStatus.ToString(),
            ConsentStatus = value.ConsentStatus.ToString(), SourceType = value.Source.ToString(),
            ContactPointCount = value.ContactPoints.Count, RowVersion = nextVersion
        }, JsonOptions));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async ValueTask QueueProjectionEventAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string tenantId,
        Guid documentId, string eventType, Guid sourceId, long sourceVersion,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            INSERT INTO workflow_search_projection_events (
                projection_event_id, tenant_id, document_id, event_type,
                source_id, source_version, payload_json)
            VALUES (@id, @tenant, @document, @event, @source, @version, '{}'::jsonb)
            ON CONFLICT (tenant_id, event_type, source_id, source_version) DO NOTHING
            """, connection, transaction);
        command.Parameters.AddWithValue("id", Guid.NewGuid());
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("document", documentId);
        command.Parameters.AddWithValue("event", eventType);
        command.Parameters.AddWithValue("source", sourceId);
        command.Parameters.AddWithValue("version", sourceVersion);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async ValueTask MarkCommunicationDeadLetteredAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string tenantId,
        Guid deliveryId,
        string errorCode, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            UPDATE workflow_communication_deliveries
            SET state = 'DeadLettered', last_error_code = @error,
                updated_at = now()
            WHERE tenant_id = @tenant AND communication_delivery_id = @delivery
            """, connection, transaction);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("delivery", deliveryId);
        command.Parameters.AddWithValue("error", errorCode);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async ValueTask InsertAuditAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string tenantId,
        string actor, string action, string entityType, Guid entityId, Guid documentId,
        Guid? workflowInstanceId, Guid? nodeId, IReadOnlyDictionary<string, string> details,
        CancellationToken cancellationToken)
    {
        var metadata = new Dictionary<string, string>(details)
        {
            ["documentId"] = documentId.ToString(),
            ["workflowInstanceId"] = workflowInstanceId?.ToString() ?? string.Empty,
            ["nodeId"] = nodeId?.ToString() ?? string.Empty
        };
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
        command.Parameters.AddWithValue("entity_id", entityId.ToString());
        AddJson(command, "metadata", JsonSerializer.Serialize(metadata, JsonOptions));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static string Sha256(string value)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

    private static DocumentWorkflowProjection ReadProjection(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetGuid(1), reader.IsDBNull(2) ? null : reader.GetGuid(2),
        reader.IsDBNull(3) ? null : reader.GetGuid(3), reader.IsDBNull(4) ? null : reader.GetInt32(4),
        reader.IsDBNull(5) ? null : reader.GetString(5), reader.IsDBNull(6) ? null : reader.GetString(6),
        reader.IsDBNull(7) ? null : reader.GetString(7), reader.IsDBNull(8) ? null : reader.GetString(8),
        reader.IsDBNull(9) ? null : reader.GetString(9),
        reader.IsDBNull(10) ? null : reader.GetFieldValue<DateTimeOffset>(10),
        reader.IsDBNull(11) ? null : reader.GetString(11), reader.GetInt32(12), reader.GetInt32(13),
        reader.GetInt32(14), reader.IsDBNull(15) ? null : reader.GetString(15),
        reader.IsDBNull(16) ? null : reader.GetFieldValue<DateTimeOffset>(16),
        reader.IsDBNull(17) ? null : reader.GetFieldValue<DateTimeOffset>(17),
        reader.IsDBNull(18) ? null : reader.GetFieldValue<DateTimeOffset>(18), reader.GetInt64(19),
        reader.GetFieldValue<DateTimeOffset>(20));

    private static void AddJson(NpgsqlCommand command, string name, string value) =>
        command.Parameters.Add(name, NpgsqlDbType.Jsonb).Value = value;
    private static void AddNullableGuid(NpgsqlCommand command, string name, Guid? value) =>
        command.Parameters.Add(name, NpgsqlDbType.Uuid).Value = (object?)value ?? DBNull.Value;
    private static void AddNullableText(NpgsqlCommand command, string name, string? value) =>
        command.Parameters.Add(name, NpgsqlDbType.Text).Value =
            string.IsNullOrWhiteSpace(value) ? DBNull.Value : value.Trim();

    private static void ValidateEvidenceFileMutation(string tenantId, Guid documentId,
        Guid evidenceRequirementId, Guid evidenceFileId, long expectedRowVersion, string actor)
    {
        if (string.IsNullOrWhiteSpace(tenantId) || documentId == Guid.Empty
            || evidenceRequirementId == Guid.Empty || evidenceFileId == Guid.Empty
            || expectedRowVersion < 1 || string.IsNullOrWhiteSpace(actor))
            throw new UnifiedDocumentWorkflowValidationException(
                "Tenant, document, evidence requirement, evidence file, row version, and actor are required.");
    }

    private static async ValueTask<EvidenceMutationContext> LockEvidenceMutationAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string tenantId,
        Guid documentId, Guid evidenceRequirementId, Guid evidenceFileId,
        long expectedRowVersion, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            SELECT e.workflow_instance_id, e.definition_node_id, e.minimum_file_count,
                   e.verification_policy_json::text, e.row_version, f.malware_scan_state
            FROM workflow_evidence_requirements e
            JOIN workflow_evidence_files f
              ON f.tenant_id = e.tenant_id
             AND f.evidence_requirement_id = e.evidence_requirement_id
            WHERE e.tenant_id = @tenant AND e.document_id = @document
              AND e.evidence_requirement_id = @evidence AND f.evidence_file_id = @file
            FOR UPDATE OF e, f
            """, connection, transaction);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("document", documentId);
        command.Parameters.AddWithValue("evidence", evidenceRequirementId);
        command.Parameters.AddWithValue("file", evidenceFileId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
            throw new UnifiedDocumentWorkflowNotFoundException(
                "The evidence file was not found on this document requirement.");
        var context = new EvidenceMutationContext(
            reader.IsDBNull(0) ? null : reader.GetGuid(0),
            reader.IsDBNull(1) ? null : reader.GetGuid(1), reader.GetInt32(2),
            reader.GetString(3), reader.GetInt64(4), reader.GetString(5));
        if (context.RowVersion != expectedRowVersion)
            throw new UnifiedDocumentWorkflowConcurrencyException(
                "The evidence requirement changed after it was loaded. Refresh and try again.");
        return context;
    }

    private static async ValueTask<EvidenceFileTotals> ReadEvidenceFileTotalsAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string tenantId,
        Guid evidenceRequirementId, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            SELECT count(*) FILTER (WHERE malware_scan_state = 'Pending')::integer,
                   count(*) FILTER (WHERE malware_scan_state = 'Passed')::integer,
                   count(*) FILTER (WHERE malware_scan_state = 'Failed')::integer,
                   count(*) FILTER (WHERE malware_scan_state = 'Unavailable')::integer,
                   count(*) FILTER (WHERE review_state = 'Accepted')::integer,
                   count(*) FILTER (WHERE review_state = 'Rejected')::integer
            FROM workflow_evidence_files
            WHERE tenant_id = @tenant AND evidence_requirement_id = @evidence
              AND review_state <> 'Superseded'
            """, connection, transaction);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("evidence", evidenceRequirementId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);
        return new(reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(2),
            reader.GetInt32(3), reader.GetInt32(4), reader.GetInt32(5));
    }

    private static async ValueTask UpdateEvidenceDecisionAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string tenantId,
        Guid evidenceRequirementId, long expectedRowVersion, WorkflowEvidenceState state,
        string? reason, string actor, CancellationToken cancellationToken)
    {
        var isDecision = state is WorkflowEvidenceState.Accepted or WorkflowEvidenceState.Rejected
            or WorkflowEvidenceState.NeedsReview;
        await using var command = new NpgsqlCommand("""
            UPDATE workflow_evidence_requirements
            SET state = @state, decision_reason = @reason,
                decided_by = CASE WHEN @decision THEN @actor ELSE NULL END,
                decided_at = CASE WHEN @decision THEN now() ELSE NULL END,
                row_version = row_version + 1, updated_at = now()
            WHERE tenant_id = @tenant AND evidence_requirement_id = @evidence
              AND row_version = @expected
            """, connection, transaction);
        command.Parameters.AddWithValue("state", state.ToString());
        AddNullableText(command, "reason", reason);
        command.Parameters.AddWithValue("decision", isDecision);
        command.Parameters.AddWithValue("actor", actor);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("evidence", evidenceRequirementId);
        command.Parameters.AddWithValue("expected", expectedRowVersion);
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new UnifiedDocumentWorkflowConcurrencyException(
                "The evidence requirement changed after it was loaded. Refresh and try again.");
    }

    private async ValueTask<int> ApplyGovernedEvidenceMappingsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        RecordWorkflowEvidenceProcessingCommand command,
        string policyJson,
        Guid? workflowInstanceId,
        CancellationToken cancellationToken)
    {
        Dictionary<string, string> mappings;
        var allowSensitiveMappings = false;
        try
        {
            using var policy = JsonDocument.Parse(policyJson);
            if (!policy.RootElement.TryGetProperty("fieldMappings", out var configured)
                || configured.ValueKind != JsonValueKind.Object) return 0;
            var configuredMappings = configured.EnumerateObject().Take(51).ToArray();
            if (configuredMappings.Length > 50) return 0;
            mappings = configuredMappings
                .Where(item => item.Value.ValueKind == JsonValueKind.String
                    && !string.IsNullOrWhiteSpace(item.Value.GetString()))
                .ToDictionary(item => item.Name, item => item.Value.GetString()!,
                    StringComparer.OrdinalIgnoreCase);
            allowSensitiveMappings = policy.RootElement.TryGetProperty(
                "allowSensitiveFieldMappings", out var allowSensitive)
                && allowSensitive.ValueKind == JsonValueKind.True;
        }
        catch (Exception exception) when (exception is JsonException or ArgumentException)
        {
            return 0;
        }
        if (mappings.Count == 0) return 0;

        Guid documentTypeId;
        await using (var type = new NpgsqlCommand("""
            SELECT document_type_id FROM documents
            WHERE tenant_id = @tenant AND document_id = @document
              AND document_type_id IS NOT NULL
            FOR UPDATE
            """, connection, transaction))
        {
            type.Parameters.AddWithValue("tenant", command.TenantId);
            type.Parameters.AddWithValue("document", command.DocumentId);
            var value = await type.ExecuteScalarAsync(cancellationToken);
            if (value is not Guid id) return 0;
            documentTypeId = id;
        }
        var definition = await new PostgreSqlDocumentTypeRepository(dataSource).FindAsync(
            command.TenantId, documentTypeId, cancellationToken);
        if (definition is null) return 0;
        var inputs = command.ProposedFields
            .Where(item => mappings.ContainsKey(item.Key))
            .Select(item => new DocumentMetadataInput(mappings[item.Key], item.Value))
            .ToArray();
        if (inputs.Length == 0 || inputs.Select(item => item.FieldKey)
                .Distinct(StringComparer.OrdinalIgnoreCase).Count() != inputs.Length) return 0;
        IReadOnlyList<ValidatedDocumentMetadataValue> validated;
        try
        {
            validated = DocumentMetadataValueValidator.Validate(definition, inputs,
                requireRequiredFields: false);
        }
        catch (DocumentMetadataValidationException) { return 0; }
        if (validated.Count != inputs.Length
            || validated.Any(item => item.ValueJson is null
                || item.UniquenessScope != DocumentFieldUniquenessScope.None)
            || !allowSensitiveMappings && validated.Any(item => item.IsSensitive)) return 0;

        await using (var exists = new NpgsqlCommand("""
            SELECT count(*)::integer FROM document_metadata_values
            WHERE tenant_id = @tenant AND document_id = @document
              AND field_id = ANY(@fields)
            """, connection, transaction))
        {
            exists.Parameters.AddWithValue("tenant", command.TenantId);
            exists.Parameters.AddWithValue("document", command.DocumentId);
            exists.Parameters.AddWithValue("fields", validated.Select(item => item.FieldId).ToArray());
            if ((int)(await exists.ExecuteScalarAsync(cancellationToken) ?? 0) != validated.Count)
                return 0;
        }

        foreach (var field in validated)
        {
            await using var update = new NpgsqlCommand("""
                UPDATE document_metadata_values
                SET value_json = @value, normalized_value_hash = NULL
                WHERE tenant_id = @tenant AND document_id = @document
                  AND field_id = @field AND lower(field_key) = lower(@key)
                """, connection, transaction);
            update.Parameters.AddWithValue("value", NpgsqlDbType.Jsonb, field.ValueJson!);
            update.Parameters.AddWithValue("tenant", command.TenantId);
            update.Parameters.AddWithValue("document", command.DocumentId);
            update.Parameters.AddWithValue("field", field.FieldId);
            update.Parameters.AddWithValue("key", field.FieldKey);
            if (await update.ExecuteNonQueryAsync(cancellationToken) != 1)
                throw new UnifiedDocumentWorkflowConcurrencyException(
                    "A governed evidence mapping target changed during processing.");
        }
        await using (var updateDocument = new NpgsqlCommand("""
            UPDATE documents SET row_version = row_version + 1, updated_at = now()
            WHERE tenant_id = @tenant AND document_id = @document
            """, connection, transaction))
        {
            updateDocument.Parameters.AddWithValue("tenant", command.TenantId);
            updateDocument.Parameters.AddWithValue("document", command.DocumentId);
            if (await updateDocument.ExecuteNonQueryAsync(cancellationToken) != 1)
                throw new UnifiedDocumentWorkflowConcurrencyException(
                    "The mapped Document changed during evidence processing.");
        }
        await InsertAuditAsync(connection, transaction, command.TenantId, command.ChangedBy,
            AuditAction.DocumentMetadataChanged, "Document", command.DocumentId,
            command.DocumentId, workflowInstanceId, command.NodeId,
            new Dictionary<string, string>
            {
                ["source"] = "EvidenceAnalysis",
                ["evidenceRequirementId"] = command.EvidenceRequirementId.ToString(),
                ["evidenceFileId"] = command.EvidenceFileId.ToString(),
                ["fieldKeys"] = string.Join(',', validated.Select(field => field.FieldKey)),
                ["sensitiveFieldCount"] = validated.Count(field => field.IsSensitive).ToString()
            }, cancellationToken);
        return validated.Count;
    }

    private static bool VerificationAutoAccept(string policyJson,
        IReadOnlyDictionary<string, string> processingResults)
    {
        try
        {
            using var policy = JsonDocument.Parse(policyJson);
            if (!policy.RootElement.TryGetProperty("autoAccept", out var value)
                || value.ValueKind != JsonValueKind.True) return false;
            var requiresAnalysis = policy.RootElement.TryGetProperty(
                "requiresAnalysis", out var analysis) && analysis.ValueKind == JsonValueKind.True;
            var requiresMapping = policy.RootElement.TryGetProperty(
                "fieldMappings", out var mappings) && mappings.ValueKind == JsonValueKind.Object
                && mappings.EnumerateObject().Any();
            return (!requiresAnalysis || processingResults.TryGetValue(
                "validation.status", out var status)
                && string.Equals(status, "Passed", StringComparison.OrdinalIgnoreCase))
                && (!requiresMapping || processingResults.TryGetValue(
                    "mapping.status", out var mappingStatus)
                    && string.Equals(mappingStatus, "Passed", StringComparison.OrdinalIgnoreCase));
        }
        catch (JsonException) { return false; }
    }

    private const string ParticipantSql = """
        SELECT p.participant_id, p.document_id, p.workflow_instance_id, p.role_code,
               p.role_name, p.participant_type, p.display_name, p.organization_name,
               p.preferred_channel, p.language_code, p.time_zone_id,
               p.verification_status, p.consent_status,
               p.communication_restrictions_json::text, p.source_type,
               p.source_reference, p.is_active, p.row_version, p.created_at, p.updated_at,
               COALESCE((SELECT jsonb_agg(jsonb_build_object(
                    'contactPointId', c.contact_point_id, 'channel', c.channel,
                    'label', c.label, 'normalizedValue', c.normalized_value,
                    'isPrimary', c.is_primary, 'verificationStatus', c.verification_status,
                    'verifiedAt', c.verified_at, 'isActive', c.is_active,
                    'rowVersion', c.row_version) ORDER BY c.channel, c.is_primary DESC, c.contact_point_id)
                 FROM workflow_participant_contact_points c
                 WHERE c.tenant_id = p.tenant_id AND c.participant_id = p.participant_id
                   AND c.is_active = true), '[]'::jsonb)::text
        FROM workflow_document_participants p
        WHERE p.tenant_id = @tenant
        """;

    private const string EvidenceSql = """
        SELECT e.evidence_requirement_id, e.document_id, e.workflow_instance_id,
               e.definition_node_id, e.requirement_code, e.label,
               e.responsible_role_code, e.responsible_participant_id,
               e.requirement_rule_json::text, e.minimum_file_count,
               e.maximum_file_count, e.accepted_media_types_json::text,
               e.maximum_file_size_bytes, e.destination_json::text,
               e.verification_policy_json::text, e.reminder_policy_json::text,
               e.correction_policy_json::text, e.state, e.due_at,
               e.decision_reason, e.decided_by, e.decided_at, e.row_version, e.created_at,
               COALESCE((SELECT jsonb_agg(jsonb_build_object(
                    'evidenceFileId', f.evidence_file_id, 'documentId', f.document_id,
                    'contentItemId', f.content_item_id, 'itemVersionId', f.item_version_id,
                    'suppliedByParticipantId', f.supplied_by_participant_id,
                    'arrivalChannel', f.arrival_channel, 'plaintextSha256', f.plaintext_sha256,
                    'malwareScanState', f.malware_scan_state,
                    'processingResults', f.processing_results_json,
                    'reviewState', f.review_state, 'reviewReason', f.review_reason,
                    'reviewedBy', f.reviewed_by, 'reviewedAt', f.reviewed_at,
                    'createdAt', f.created_at) ORDER BY f.created_at, f.evidence_file_id)
                 FROM workflow_evidence_files f
                 WHERE f.tenant_id = e.tenant_id
                   AND f.evidence_requirement_id = e.evidence_requirement_id), '[]'::jsonb)::text,
               e.updated_at
        FROM workflow_evidence_requirements e
        WHERE e.tenant_id = @tenant
        """;

    private sealed record LockedParticipant(Guid DocumentId, Guid? WorkflowInstanceId,
        string RoleCode, string RoleName, string ParticipantType, string DisplayName,
        string PreferredChannel, string VerificationStatus, string ConsentStatus,
        string SourceType, bool IsActive, long RowVersion);
    private sealed record EvidenceMutationContext(Guid? WorkflowInstanceId,
        Guid? DefinitionNodeId, int MinimumFileCount, string VerificationPolicyJson,
        long RowVersion, string MalwareScanState);
    private sealed record EvidenceFileTotals(int Pending, int Passed, int Failed,
        int Unavailable, int Accepted, int Rejected);
    private sealed record ContactJson(Guid ContactPointId, string Channel, string Label,
        string NormalizedValue, bool IsPrimary, string VerificationStatus,
        DateTimeOffset? VerifiedAt, bool IsActive, long RowVersion);
    private sealed record ContactHistorySnapshot(Guid ContactPointId, string Channel,
        string ValueHash, bool IsPrimary, string VerificationStatus, long RowVersion);
    private sealed record EvidenceFileJson(Guid EvidenceFileId, Guid DocumentId,
        Guid ContentItemId, Guid ItemVersionId, Guid? SuppliedByParticipantId,
        string ArrivalChannel, string PlaintextSha256, string MalwareScanState,
        Dictionary<string, string> ProcessingResults, string ReviewState,
        string? ReviewReason, string? ReviewedBy, DateTimeOffset? ReviewedAt,
        DateTimeOffset CreatedAt);
    private sealed record ExternalRequestPayload(
        string? TemplateKey,
        IReadOnlyList<WorkflowExternalInformationFieldDefinition>? InformationFields);
    private sealed record ExternalRequestTransition(Guid RequestId, string TenantId,
        Guid DocumentId, Guid WorkflowInstanceId, Guid NodeId, Guid ParticipantId,
        string Channel, int ReminderCount, long RowVersion);
    private sealed record CommunicationStateChange(Guid DeliveryId, string TenantId,
        Guid DocumentId, Guid WorkflowInstanceId, Guid? ExternalRequestId, string State);
    private sealed record CommunicationClaim(Guid DeliveryId, string TenantId,
        Guid DocumentId, Guid WorkflowInstanceId);
    private static bool CommunicationRestricted(string value, string channel)
    {
        try
        {
            using var document = JsonDocument.Parse(value);
            if (document.RootElement.ValueKind != JsonValueKind.Object) return true;
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (!property.Name.Equals(channel, StringComparison.OrdinalIgnoreCase)
                    && !property.Name.Equals("all", StringComparison.OrdinalIgnoreCase)) continue;
                if (property.Value.ValueKind == JsonValueKind.False) return true;
                if (property.Value.ValueKind == JsonValueKind.String
                    && property.Value.GetString()?.Trim().ToLowerInvariant() is
                        "blocked" or "denied" or "donotcontact" or "prohibited" or "disabled")
                    return true;
            }
            return false;
        }
        catch (JsonException) { return true; }
    }

    private static async ValueTask<(string Subject, string Body, string Format)?> ReadCommunicationTemplateAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string tenantId,
        string templateKey, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            SELECT subject_template, body_template, body_format
            FROM workflow_notification_templates
            WHERE tenant_id = @tenant AND template_key = @key
            """, connection, transaction);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("key", templateKey.Trim().ToLowerInvariant());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken)
            ? (reader.GetString(0), reader.GetString(1), reader.GetString(2))
            : null;
    }

    private static string RenderCommunicationTemplate(
        string template, IReadOnlyDictionary<string, string> tokens)
    {
        foreach (var token in tokens)
            template = template.Replace($"{{{token.Key}}}", token.Value,
                StringComparison.OrdinalIgnoreCase);
        return template;
    }

    private sealed record CommunicationEmailTarget(string TenantId, Guid DocumentId,
        Guid WorkflowInstanceId, Guid? ExternalRequestId, Guid ParticipantId, Guid RoomId,
        string DisplayName, string ConsentStatus, string CommunicationRestrictionsJson,
        string Channel, string? Destination, string? ProtectedCapability,
        string TemplateKey, string WorkflowName, string DocumentName,bool Invitation);
    private sealed record ProjectionClaim(Guid EventId, string TenantId, Guid DocumentId, int AttemptCount);
}
