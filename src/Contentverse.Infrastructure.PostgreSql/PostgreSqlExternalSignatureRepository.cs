using System.Text.Json;
using Contentverse.Modules.Audit;
using Contentverse.Modules.Configuration;
using Npgsql;
using NpgsqlTypes;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlExternalSignatureRepository(NpgsqlDataSource dataSource) : IExternalSignatureRepository
{
    private const string Projection = """
        SELECT envelope_request_id, tenant_id, connection_id, provider_code, document_id,
               source_version_id, source_artifact_id, workflow_instance_id, work_item_id,
               subject, message, recipients_json, status, external_envelope_id, signed_version_id,
               attempt, maximum_attempts, error_code, error_message, created_by, created_at, updated_at,
               completed_at, lease_id, lease_expires_at
        FROM external_signature_envelopes
        """;

    public async ValueTask<ExternalSignatureEnvelope> CreateAsync(
        CreateExternalSignatureEnvelopeCommand value, CancellationToken cancellationToken = default)
    {
        const string sql = """
            INSERT INTO external_signature_envelopes (
                envelope_request_id, tenant_id, connection_id, provider_code, document_id,
                source_version_id, source_artifact_id, workflow_instance_id, work_item_id,
                subject, message, recipients_json, maximum_attempts, created_by)
            SELECT @id, @tenant, connection_id, provider_code, @document, @version, @artifact,
                   @workflow, @work_item, @subject, @message, @recipients, @maximum, @created_by
            FROM integration_connections configured_connection
            WHERE configured_connection.connection_id = @connection
              AND configured_connection.tenant_id = @tenant
              AND configured_connection.provider_code IN ('docusign','adobe-sign')
              AND configured_connection.status = 'Active'
              AND EXISTS (
                  SELECT 1
                  FROM document_versions version
                  JOIN document_artifacts artifact
                    ON artifact.tenant_id = version.tenant_id
                   AND artifact.document_id = version.document_id
                   AND artifact.version_id = version.version_id
                  WHERE version.tenant_id = @tenant
                    AND version.document_id = @document
                    AND version.version_id = @version
                    AND artifact.artifact_id = @artifact
                    AND artifact.artifact_type = 'Original'
                    AND lower(artifact.media_type) = 'application/pdf')
              AND (@workflow IS NULL OR EXISTS (
                  SELECT 1 FROM workflow_instances instance
                  WHERE instance.tenant_id = @tenant
                    AND instance.document_id = @document
                    AND instance.workflow_instance_id = @workflow))
              AND (@work_item IS NULL OR (@workflow IS NOT NULL AND EXISTS (
                  SELECT 1 FROM workflow_work_items item
                  WHERE item.tenant_id = @tenant
                    AND item.document_id = @document
                    AND item.workflow_instance_id = @workflow
                    AND item.work_item_id = @work_item)))
            RETURNING envelope_request_id, provider_code
            """;
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("id", value.EnvelopeRequestId);
        command.Parameters.AddWithValue("tenant", value.TenantId);
        command.Parameters.AddWithValue("connection", value.ConnectionId);
        command.Parameters.AddWithValue("document", value.DocumentId);
        command.Parameters.AddWithValue("version", value.SourceVersionId);
        command.Parameters.AddWithValue("artifact", value.SourceArtifactId);
        command.Parameters.AddWithValue("workflow", NpgsqlDbType.Uuid, (object?)value.WorkflowInstanceId ?? DBNull.Value);
        command.Parameters.AddWithValue("work_item", NpgsqlDbType.Uuid, (object?)value.WorkItemId ?? DBNull.Value);
        command.Parameters.AddWithValue("subject", value.Subject.Trim());
        command.Parameters.AddWithValue("message", NpgsqlDbType.Text, (object?)value.Message?.Trim() ?? DBNull.Value);
        command.Parameters.AddWithValue("recipients", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(value.Recipients));
        command.Parameters.AddWithValue("maximum", value.MaximumAttempts);
        command.Parameters.AddWithValue("created_by", value.CreatedBy);
        string providerCode;
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            if (!await reader.ReadAsync(cancellationToken))
                throw new InvalidOperationException(
                    "The active external-signature connection or same-Document signing context is unavailable.");
            providerCode = reader.GetString(1);
        }
        await using (var audit = new NpgsqlCommand("""
            INSERT INTO audit_events (audit_event_id, tenant_id, user_id, action,
                entity_type, entity_id, succeeded, metadata_json, occurred_at)
            VALUES (@audit_id, @tenant, @actor, @action, 'Document', @document_id,
                true, @metadata, now())
            """, connection, transaction))
        {
            var metadata = new Dictionary<string, string>
            {
                ["envelopeRequestId"] = value.EnvelopeRequestId.ToString(),
                ["provider"] = providerCode,
                ["sourceVersionId"] = value.SourceVersionId.ToString(),
                ["sourceArtifactId"] = value.SourceArtifactId.ToString(),
                ["recipientCount"] = value.Recipients.Count.ToString()
            };
            if (value.WorkflowInstanceId is Guid workflowInstanceId)
                metadata["workflowInstanceId"] = workflowInstanceId.ToString();
            if (value.WorkItemId is Guid workItemId)
                metadata["workItemId"] = workItemId.ToString();
            audit.Parameters.AddWithValue("audit_id", Guid.NewGuid());
            audit.Parameters.AddWithValue("tenant", value.TenantId);
            audit.Parameters.AddWithValue("actor", value.CreatedBy);
            audit.Parameters.AddWithValue("action", AuditAction.ExternalSignatureRequested);
            audit.Parameters.AddWithValue("document_id", value.DocumentId.ToString());
            audit.Parameters.AddWithValue("metadata", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(metadata));
            await audit.ExecuteNonQueryAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        return (await FindAsync(value.TenantId, value.EnvelopeRequestId, cancellationToken))!;
    }

    public async ValueTask<IReadOnlyList<ExternalSignatureEnvelope>> ListForDocumentAsync(
        string tenantId, Guid documentId, CancellationToken cancellationToken = default)
    {
        await using var command = dataSource.CreateCommand(Projection +
            " WHERE tenant_id = @tenant AND document_id = @document ORDER BY created_at DESC");
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("document", documentId);
        var values = new List<ExternalSignatureEnvelope>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) values.Add(Read(reader));
        return values;
    }

    public async ValueTask<ExternalSignatureEnvelope?> FindAsync(
        string tenantId, Guid envelopeRequestId, CancellationToken cancellationToken = default)
    {
        await using var command = dataSource.CreateCommand(Projection +
            " WHERE tenant_id = @tenant AND envelope_request_id = @id");
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("id", envelopeRequestId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? Read(reader) : null;
    }

    public async ValueTask<ExternalSignatureEnvelope?> ClaimDueAsync(
        string providerCode, string workerId, TimeSpan leaseDuration, DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            WITH candidate AS (
                SELECT envelope_request_id FROM external_signature_envelopes
                WHERE provider_code = @provider AND next_attempt_at <= @now
                  AND status IN ('Pending','Sent','Delivered','Completed','Failed')
                  AND signed_version_id IS NULL AND attempt < maximum_attempts
                  AND (lease_expires_at IS NULL OR lease_expires_at <= @now)
                ORDER BY next_attempt_at, created_at FOR UPDATE SKIP LOCKED LIMIT 1
            )
            UPDATE external_signature_envelopes value SET
                status = CASE WHEN value.status IN ('Pending','Failed') AND value.external_envelope_id IS NULL
                    THEN 'Sending' ELSE value.status END,
                attempt = CASE WHEN value.status IN ('Pending','Failed') THEN value.attempt + 1 ELSE value.attempt END,
                lease_owner = @worker,
                lease_id = gen_random_uuid(), lease_expires_at = @now + @lease, updated_at = now()
            FROM candidate WHERE value.envelope_request_id = candidate.envelope_request_id
            RETURNING value.envelope_request_id, value.tenant_id, value.connection_id, value.provider_code,
                value.document_id, value.source_version_id, value.source_artifact_id,
                value.workflow_instance_id, value.work_item_id, value.subject, value.message,
                value.recipients_json, value.status, value.external_envelope_id, value.signed_version_id,
                value.attempt, value.maximum_attempts, value.error_code, value.error_message,
                value.created_by, value.created_at, value.updated_at, value.completed_at,
                value.lease_id, value.lease_expires_at
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("provider", providerCode);
        command.Parameters.AddWithValue("worker", workerId);
        command.Parameters.AddWithValue("now", now);
        command.Parameters.AddWithValue("lease", leaseDuration);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? Read(reader) : null;
    }

    public async ValueTask MarkSentAsync(Guid id, string workerId, Guid leaseId, int expectedAttempt,
        string externalId, DateTimeOffset nextCheckAt, CancellationToken cancellationToken = default)
    {
        ValidateLease(workerId, leaseId, expectedAttempt);
        await using var command = dataSource.CreateCommand("""
            WITH changed AS (
                UPDATE external_signature_envelopes
                SET status = 'Sent', external_envelope_id = @external,
                    next_attempt_at = @next, lease_owner = NULL, lease_id = NULL,
                    lease_expires_at = NULL,
                    error_code = NULL, error_message = NULL, updated_at = now()
                WHERE envelope_request_id = @id AND external_envelope_id IS NULL
                  AND lease_owner = @worker AND lease_id = @lease_id
                  AND attempt = @attempt AND lease_expires_at >= now()
                RETURNING tenant_id, document_id, created_by, provider_code,
                          envelope_request_id, external_envelope_id, source_version_id,
                          workflow_instance_id, work_item_id)
            INSERT INTO audit_events (audit_event_id, tenant_id, user_id, action,
                entity_type, entity_id, succeeded, metadata_json, occurred_at)
            SELECT @audit_id, tenant_id, created_by, @action, 'Document',
                document_id::text, true,
                jsonb_build_object('documentId', document_id::text,
                    'envelopeRequestId', envelope_request_id::text,
                    'provider', provider_code,
                    'externalEnvelopeId', external_envelope_id,
                    'sourceVersionId', source_version_id::text,
                    'workflowInstanceId', workflow_instance_id::text,
                    'workItemId', work_item_id::text), now()
            FROM changed
            """);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("worker", workerId);
        command.Parameters.AddWithValue("lease_id", leaseId);
        command.Parameters.AddWithValue("attempt", expectedAttempt);
        command.Parameters.AddWithValue("external", externalId);
        command.Parameters.AddWithValue("next", nextCheckAt);
        command.Parameters.AddWithValue("audit_id", Guid.NewGuid());
        command.Parameters.AddWithValue("action", AuditAction.ExternalSignatureSent);
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new InvalidOperationException("External signature lease is no longer owned by this worker.");
    }

    public async ValueTask MarkRemoteStatusAsync(Guid connectionId, string externalId,
        ExternalSignatureStatus status, string? detail, DateTimeOffset occurredAt,
        string? workerId, Guid? leaseId, int? expectedAttempt,
        CancellationToken cancellationToken = default)
    {
        if ((workerId is null) != (leaseId is null) || (workerId is null) != (expectedAttempt is null))
            throw new ArgumentException("Signature lease owner, ID, and attempt must be supplied together.");
        if (workerId is not null) ValidateLease(workerId, leaseId!.Value, expectedAttempt!.Value);
        await using var command = dataSource.CreateCommand("""
            WITH candidate AS MATERIALIZED (
                SELECT envelope_request_id, status AS previous_status
                FROM external_signature_envelopes
                WHERE connection_id = @connection AND external_envelope_id = @external
                  AND signed_version_id IS NULL
                  AND error_code IS DISTINCT FROM 'WorkflowRepeatStopped'
                  AND error_code IS DISTINCT FROM 'WorkflowRepeatResultUnknown'
                  AND (@worker IS NULL OR (lease_owner = @worker AND lease_id = @lease_id
                    AND attempt = @attempt
                    AND lease_expires_at >= now()))
                FOR UPDATE),
            changed AS (
                UPDATE external_signature_envelopes value SET
                    status = CASE
                        WHEN value.status IN ('Completed','Declined','Voided') THEN value.status
                        WHEN value.status = 'Delivered' AND @status = 'Sent' THEN value.status
                        ELSE @status END,
                    status_detail = @detail,
                    next_attempt_at = CASE WHEN value.status = 'Completed' OR @status = 'Completed'
                        THEN now() ELSE @occurred + interval '5 minutes' END,
                    updated_at = GREATEST(value.updated_at, @occurred),
                    completed_at = CASE WHEN @status = 'Completed'
                        THEN COALESCE(value.completed_at, @occurred) ELSE value.completed_at END,
                    lease_owner = CASE WHEN value.status <> 'Completed'
                        AND @status IN ('Declined','Voided') THEN NULL ELSE value.lease_owner END,
                    lease_id = CASE WHEN value.status <> 'Completed'
                        AND @status IN ('Declined','Voided') THEN NULL ELSE value.lease_id END,
                    lease_expires_at = CASE WHEN value.status <> 'Completed'
                        AND @status IN ('Declined','Voided') THEN NULL ELSE value.lease_expires_at END
                FROM candidate
                WHERE value.envelope_request_id = candidate.envelope_request_id
                RETURNING value.tenant_id, value.document_id, value.created_by,
                    value.provider_code, value.envelope_request_id,
                    value.external_envelope_id, value.source_version_id,
                    value.workflow_instance_id, value.work_item_id,
                    candidate.previous_status, value.status)
            , audited AS (
            INSERT INTO audit_events (audit_event_id, tenant_id, user_id, action,
                entity_type, entity_id, succeeded, metadata_json, occurred_at)
            SELECT @audit_id, tenant_id, created_by, @action, 'Document',
                document_id::text, true,
                jsonb_build_object('documentId', document_id::text,
                    'envelopeRequestId', envelope_request_id::text,
                    'provider', provider_code,
                    'externalEnvelopeId', external_envelope_id,
                    'sourceVersionId', source_version_id::text,
                    'workflowInstanceId', workflow_instance_id::text,
                    'workItemId', work_item_id::text,
                    'previousStatus', previous_status,
                    'status', status), @occurred
            FROM changed
            WHERE previous_status IS DISTINCT FROM status
            RETURNING audit_event_id)
            SELECT count(*) FROM changed
            """);
        command.Parameters.AddWithValue("connection", connectionId);
        command.Parameters.AddWithValue("external", externalId);
        command.Parameters.AddWithValue("worker", NpgsqlDbType.Text, (object?)workerId ?? DBNull.Value);
        command.Parameters.AddWithValue("lease_id", NpgsqlDbType.Uuid, (object?)leaseId ?? DBNull.Value);
        command.Parameters.AddWithValue("attempt", NpgsqlDbType.Integer, (object?)expectedAttempt ?? DBNull.Value);
        command.Parameters.AddWithValue("status", status.ToString());
        command.Parameters.AddWithValue("detail", NpgsqlDbType.Text, (object?)Trim(detail) ?? DBNull.Value);
        command.Parameters.AddWithValue("occurred", occurredAt);
        command.Parameters.AddWithValue("audit_id", Guid.NewGuid());
        command.Parameters.AddWithValue("action", AuditAction.ExternalSignatureStatusChanged);
        var changed = Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken) ?? 0);
        if (workerId is not null && changed == 0)
            throw new InvalidOperationException("External signature lease is no longer owned by this worker.");
    }

    public async ValueTask MarkReturnedAsync(Guid id, string workerId, Guid leaseId, int expectedAttempt,
        Guid versionId, DateTimeOffset completedAt, CancellationToken cancellationToken = default)
    {
        ValidateLease(workerId, leaseId, expectedAttempt);
        await using var command = dataSource.CreateCommand("""
            WITH changed AS (
                UPDATE external_signature_envelopes
                SET status = 'Completed', signed_version_id = @version,
                    completed_at = @completed, lease_owner = NULL, lease_id = NULL,
                    lease_expires_at = NULL,
                    error_code = NULL, error_message = NULL, updated_at = now()
                WHERE envelope_request_id = @id AND signed_version_id IS NULL
                  AND lease_owner = @worker AND lease_id = @lease_id
                  AND attempt = @attempt AND lease_expires_at >= now()
                RETURNING tenant_id, document_id, created_by, provider_code,
                          envelope_request_id, external_envelope_id, signed_version_id,
                          source_version_id, workflow_instance_id, work_item_id)
            INSERT INTO audit_events (audit_event_id, tenant_id, user_id, action,
                entity_type, entity_id, succeeded, metadata_json, occurred_at)
            SELECT @audit_id, tenant_id, created_by, @action, 'Document',
                document_id::text, true,
                jsonb_build_object('documentId', document_id::text,
                    'envelopeRequestId', envelope_request_id::text,
                    'provider', provider_code,
                    'externalEnvelopeId', external_envelope_id,
                    'signedVersionId', signed_version_id::text,
                    'sourceVersionId', source_version_id::text,
                    'workflowInstanceId', workflow_instance_id::text,
                    'workItemId', work_item_id::text), now()
            FROM changed
            """);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("worker", workerId);
        command.Parameters.AddWithValue("lease_id", leaseId);
        command.Parameters.AddWithValue("attempt", expectedAttempt);
        command.Parameters.AddWithValue("version", versionId);
        command.Parameters.AddWithValue("completed", completedAt);
        command.Parameters.AddWithValue("audit_id", Guid.NewGuid());
        command.Parameters.AddWithValue("action", AuditAction.ExternalSignatureReturned);
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new InvalidOperationException("External signature lease is no longer owned by this worker.");
    }

    public async ValueTask ScheduleRetryAsync(Guid id, string workerId, Guid leaseId, int expectedAttempt,
        string code, string message,
        DateTimeOffset next, bool terminal, CancellationToken cancellationToken = default)
    {
        ValidateLease(workerId, leaseId, expectedAttempt);
        await using var command = dataSource.CreateCommand("""
            WITH changed AS (
                UPDATE external_signature_envelopes
                SET status = CASE WHEN @terminal THEN 'NeedsAttention' ELSE 'Failed' END,
                    error_code = @code, error_message = @message, next_attempt_at = @next,
                    lease_owner = NULL, lease_id = NULL, lease_expires_at = NULL, updated_at = now()
                WHERE envelope_request_id = @id AND lease_owner = @worker AND lease_id = @lease_id
                  AND attempt = @attempt AND lease_expires_at >= now()
                RETURNING tenant_id, document_id, created_by, provider_code,
                          envelope_request_id, external_envelope_id, status, error_code,
                          source_version_id, workflow_instance_id, work_item_id)
            INSERT INTO audit_events (audit_event_id, tenant_id, user_id, action,
                entity_type, entity_id, succeeded, failure_reason, metadata_json, occurred_at)
            SELECT @audit_id, tenant_id, created_by, @action, 'Document',
                document_id::text, false, NULL,
                jsonb_build_object('documentId', document_id::text,
                    'envelopeRequestId', envelope_request_id::text,
                    'provider', provider_code,
                    'externalEnvelopeId', external_envelope_id,
                    'errorCode', error_code,
                    'sourceVersionId', source_version_id::text,
                    'workflowInstanceId', workflow_instance_id::text,
                    'workItemId', work_item_id::text,
                    'terminal', @terminal,
                    'status', status), now()
            FROM changed
            """);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("worker", workerId);
        command.Parameters.AddWithValue("lease_id", leaseId);
        command.Parameters.AddWithValue("attempt", expectedAttempt);
        command.Parameters.AddWithValue("code", Trim(code, 120)!);
        command.Parameters.AddWithValue("message", Trim(message)!);
        command.Parameters.AddWithValue("next", next);
        command.Parameters.AddWithValue("terminal", terminal);
        command.Parameters.AddWithValue("audit_id", Guid.NewGuid());
        command.Parameters.AddWithValue("action", AuditAction.ExternalSignatureFailed);
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new InvalidOperationException("External signature lease is no longer owned by this worker.");
    }

    private static ExternalSignatureEnvelope Read(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetString(1), reader.GetGuid(2), reader.GetString(3), reader.GetGuid(4),
        reader.GetGuid(5), reader.GetGuid(6), reader.IsDBNull(7) ? null : reader.GetGuid(7),
        reader.IsDBNull(8) ? null : reader.GetGuid(8), reader.GetString(9),
        reader.IsDBNull(10) ? null : reader.GetString(10),
        JsonSerializer.Deserialize<ExternalSignatureRecipient[]>(reader.GetString(11)) ?? [],
        Enum.Parse<ExternalSignatureStatus>(reader.GetString(12)), reader.IsDBNull(13) ? null : reader.GetString(13),
        reader.IsDBNull(14) ? null : reader.GetGuid(14), reader.GetInt32(15), reader.GetInt32(16),
        reader.IsDBNull(17) ? null : reader.GetString(17), reader.IsDBNull(18) ? null : reader.GetString(18),
        reader.GetString(19), reader.GetFieldValue<DateTimeOffset>(20), reader.GetFieldValue<DateTimeOffset>(21),
        reader.IsDBNull(22) ? null : reader.GetFieldValue<DateTimeOffset>(22),
        reader.IsDBNull(23) ? null : reader.GetGuid(23),
        reader.IsDBNull(24) ? null : reader.GetFieldValue<DateTimeOffset>(24));

    private static string? Trim(string? value, int maximum = 4000) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim()[..Math.Min(value.Trim().Length, maximum)];

    private static void ValidateLease(string workerId, Guid leaseId, int expectedAttempt)
    {
        if (string.IsNullOrWhiteSpace(workerId) || workerId.Length > 200 || expectedAttempt < 1)
            throw new ArgumentException("A bounded signature worker ID and positive expected attempt are required.");
        if (leaseId == Guid.Empty) throw new ArgumentException("A signature lease ID is required.");
    }
}
