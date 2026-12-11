using Contentverse.Modules.Workflows;
using Contentverse.Modules.Audit;
using Npgsql;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlWorkflowGenerationJobQueue(NpgsqlDataSource dataSource)
    : IWorkflowGenerationJobQueue
{
    public async ValueTask<IReadOnlyList<WorkflowGenerationJobLease>> ClaimAsync(
        string workerId, int take, TimeSpan lease,
        CancellationToken cancellationToken = default)
    {
        if(string.IsNullOrWhiteSpace(workerId)||workerId.Length>200||workerId!=workerId.Trim()||workerId.Any(char.IsControl)||take is <1 or >100
            || lease < TimeSpan.FromSeconds(30) || lease > TimeSpan.FromMinutes(30))
            throw new ArgumentException("Workflow generation claim settings are invalid.");
        await using (var reconcile = dataSource.CreateCommand("""
            WITH terminal AS (
                UPDATE workflow_generation_jobs job
                SET status = 'NeedsResolution',
                    last_error_code = CASE
                        WHEN job.attempt_count >= job.maximum_attempts
                            THEN 'GenerationAttemptsExhausted'
                        ELSE 'GenerationDependencyUnavailable' END,
                    completed_at=now(),locked_by=NULL,locked_at=NULL,lease_expires_at=NULL
                WHERE ((job.status IN ('Pending','RetryScheduled')
                            AND job.available_at <= now())
                        OR (job.status='Processing' AND job.lease_expires_at<=now()))
                  AND (job.attempt_count >= job.maximum_attempts
                    OR NOT EXISTS (SELECT 1 FROM documents document
                        WHERE document.tenant_id = job.tenant_id
                          AND document.document_id = job.document_id)
                    OR NOT EXISTS (SELECT 1 FROM form_templates template
                        WHERE template.tenant_id = job.tenant_id
                          AND template.template_id = job.template_id))
                RETURNING job.tenant_id, job.document_id,
                    job.workflow_instance_id, job.node_id,
                    job.workflow_generation_job_id, job.last_error_code,
                    job.attempt_count, job.maximum_attempts)
            INSERT INTO audit_events (
                audit_event_id, tenant_id, user_id, action, entity_type,
                entity_id, succeeded, failure_reason, metadata_json, occurred_at)
            SELECT gen_random_uuid(), tenant_id, @worker, @action,
                'WorkflowGenerationJob',
                CAST(workflow_generation_job_id AS text), false,
                last_error_code, jsonb_build_object(
                    'documentId', CAST(document_id AS text),
                    'workflowInstanceId', CAST(workflow_instance_id AS text),
                    'nodeId', CAST(node_id AS text),
                    'status', 'NeedsResolution',
                    'attemptCount', attempt_count,
                    'maximumAttempts', maximum_attempts), now()
            FROM terminal
            """))
        {
            reconcile.Parameters.AddWithValue("worker", workerId.Trim());
            reconcile.Parameters.AddWithValue("action", AuditAction.WorkflowGenerationFailed);
            await reconcile.ExecuteNonQueryAsync(cancellationToken);
        }
        await using var command = dataSource.CreateCommand("""
            WITH candidates AS (
                SELECT tenant_id, workflow_generation_job_id FROM workflow_generation_jobs
                WHERE ((status IN ('Pending','RetryScheduled') AND available_at <= now())
                   OR (status='Processing' AND lease_expires_at<=now()))
                  AND attempt_count < maximum_attempts
                ORDER BY available_at, created_at LIMIT @take FOR UPDATE SKIP LOCKED),
            claimed AS (
                UPDATE workflow_generation_jobs job
                SET status='Processing',locked_by=@worker,locked_at=now(),lease_expires_at=now()+@lease,
                    attempt_count = attempt_count + 1, last_error_code = NULL
                FROM candidates
                WHERE job.tenant_id = candidates.tenant_id
                  AND job.workflow_generation_job_id = candidates.workflow_generation_job_id
                RETURNING job.*)
            SELECT claimed.workflow_generation_job_id, claimed.tenant_id,
                   claimed.document_id, document.room_id, document.name,
                   template.template_id, claimed.output_name,
                   template.definition_json::text, template.definition_hash,
                   COALESCE((SELECT jsonb_object_agg(metadata.field_key, metadata.value_json)
                       FROM document_metadata_values metadata
                       WHERE metadata.tenant_id = claimed.tenant_id
                         AND metadata.document_id = claimed.document_id), '{}'::jsonb)::text,
                   template.pdf_template_object_id, storage.storage_id, storage.object_key,
                   storage.encryption_key_id, template.pdf_original_file_name,
                   storage.plaintext_size_bytes, storage.plaintext_sha256,
                   claimed.created_at,claimed.attempt_count,claimed.maximum_attempts,claimed.lease_expires_at
            FROM claimed
            JOIN documents document ON document.tenant_id = claimed.tenant_id
             AND document.document_id = claimed.document_id
            JOIN form_templates template ON template.tenant_id = claimed.tenant_id
             AND template.template_id = claimed.template_id
            LEFT JOIN storage_objects storage ON storage.tenant_id = template.tenant_id
             AND storage.object_id = template.pdf_template_object_id
             AND storage.status = 'Available'
            ORDER BY claimed.created_at
            """);
        command.Parameters.AddWithValue("worker", workerId.Trim());
        command.Parameters.AddWithValue("take", take);
        command.Parameters.AddWithValue("lease", lease);
        var values = new List<WorkflowGenerationJobLease>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            values.Add(new(reader.GetGuid(0), reader.GetString(1), reader.GetGuid(2),
                reader.GetGuid(3), reader.GetString(4), reader.GetGuid(5), reader.GetString(6),
                reader.GetString(7), reader.GetString(8), reader.GetString(9),
                reader.IsDBNull(10) ? null : reader.GetGuid(10),
                reader.IsDBNull(11) ? null : reader.GetString(11),
                reader.IsDBNull(12) ? null : reader.GetString(12),
                reader.IsDBNull(13) ? null : reader.GetString(13),
                reader.IsDBNull(14) ? null : reader.GetString(14),
                reader.IsDBNull(15) ? null : reader.GetInt64(15),
                reader.IsDBNull(16) ? null : reader.GetString(16),
                reader.GetFieldValue<DateTimeOffset>(17), reader.GetInt32(18),
                 reader.GetInt32(19),reader.GetFieldValue<DateTimeOffset>(20)));
        return values;
    }

    public async ValueTask CompleteAsync(string tenantId,Guid jobId,string workerId,int expectedAttempt,
        Guid generatedContentItemId,Guid generatedItemVersionId,
        CancellationToken cancellationToken = default)
    {
        if(string.IsNullOrWhiteSpace(tenantId)||tenantId.Length>200||tenantId!=tenantId.Trim()||tenantId.Any(char.IsControl)||
           jobId==Guid.Empty||generatedContentItemId==Guid.Empty||generatedItemVersionId==Guid.Empty||expectedAttempt<1||
           string.IsNullOrWhiteSpace(workerId)||workerId.Length>200||workerId!=workerId.Trim()||workerId.Any(char.IsControl))
            throw new ArgumentException("Workflow generation completion is invalid.");
        await using var command = dataSource.CreateCommand("""
            WITH updated AS (
                UPDATE workflow_generation_jobs job SET status = 'Succeeded',
                    generated_content_item_id = version.content_item_id,
                    generated_item_version_id = version.item_version_id,
                    completed_at=now(),locked_by=NULL,locked_at=NULL,lease_expires_at=NULL
                FROM document_content_item_versions version
                WHERE job.tenant_id = @tenant
                  AND job.workflow_generation_job_id = @id AND job.status = 'Processing'
                  AND job.locked_by=@worker AND job.attempt_count=@attempt AND job.lease_expires_at>=now()
                  AND version.tenant_id = job.tenant_id
                  AND version.document_id = job.document_id
                  AND version.content_item_id = @content
                  AND version.item_version_id = @item_version
                RETURNING job.tenant_id, job.document_id,
                    job.workflow_instance_id, job.node_id)
            INSERT INTO audit_events (
                audit_event_id, tenant_id, user_id, action, entity_type,
                entity_id, succeeded, metadata_json, occurred_at)
            SELECT gen_random_uuid(), tenant_id, @worker, @action,
                'WorkflowGenerationJob', CAST(@id AS text), true,
                jsonb_build_object(
                    'documentId', CAST(document_id AS text),
                    'workflowInstanceId', CAST(workflow_instance_id AS text),
                    'nodeId', CAST(node_id AS text),
                    'contentItemId', CAST(@content AS text),
                    'itemVersionId', CAST(@item_version AS text)), now()
            FROM updated
            """);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("id", jobId);
        command.Parameters.AddWithValue("worker", workerId);
        command.Parameters.AddWithValue("attempt",expectedAttempt);
        command.Parameters.AddWithValue("content", generatedContentItemId);
        command.Parameters.AddWithValue("item_version", generatedItemVersionId);
        command.Parameters.AddWithValue("action", AuditAction.WorkflowGenerationSucceeded);
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new InvalidOperationException(
                "Workflow generation lease is no longer owned or its generated immutable version is unavailable.");
    }

    public async ValueTask FailAsync(string tenantId,Guid jobId,string workerId,int expectedAttempt,string errorCode,
        CancellationToken cancellationToken = default)
    {
        if(string.IsNullOrWhiteSpace(tenantId)||tenantId.Length>200||tenantId!=tenantId.Trim()||tenantId.Any(char.IsControl)||
           jobId==Guid.Empty||expectedAttempt<1||string.IsNullOrWhiteSpace(workerId)||workerId.Length>200||
           workerId!=workerId.Trim()||workerId.Any(char.IsControl)||string.IsNullOrWhiteSpace(errorCode)||
           errorCode.Length>120||errorCode.Any(char.IsControl))
            throw new ArgumentException("A bounded generation error code is required.");
        await using var command = dataSource.CreateCommand("""
            WITH updated AS (
                UPDATE workflow_generation_jobs
                SET status = CASE WHEN attempt_count >= maximum_attempts
                        THEN 'NeedsResolution' ELSE 'RetryScheduled' END,
                    available_at = CASE WHEN attempt_count >= maximum_attempts THEN available_at
                        ELSE now() + make_interval(secs =>
                            LEAST(3600, (power(2, LEAST(attempt_count, 9)) * 5)::integer)) END,
                    last_error_code = @error,
                    completed_at = CASE WHEN attempt_count >= maximum_attempts THEN now() ELSE NULL END,
                    locked_by=NULL,locked_at=NULL,lease_expires_at=NULL
                WHERE tenant_id = @tenant
                  AND workflow_generation_job_id = @id AND status = 'Processing'
                  AND locked_by=@worker AND attempt_count=@attempt AND lease_expires_at>=now()
                RETURNING tenant_id, document_id, workflow_instance_id,
                    node_id, status, attempt_count, maximum_attempts)
            INSERT INTO audit_events (
                audit_event_id, tenant_id, user_id, action, entity_type,
                entity_id, succeeded, failure_reason, metadata_json, occurred_at)
            SELECT gen_random_uuid(), tenant_id, @worker, @action,
                'WorkflowGenerationJob', CAST(@id AS text), false, @error,
                jsonb_build_object(
                    'documentId', CAST(document_id AS text),
                    'workflowInstanceId', CAST(workflow_instance_id AS text),
                    'nodeId', CAST(node_id AS text), 'status', status,
                    'attemptCount', attempt_count,
                    'maximumAttempts', maximum_attempts), now()
            FROM updated
            """);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("id", jobId);
        command.Parameters.AddWithValue("worker", workerId);
        command.Parameters.AddWithValue("attempt",expectedAttempt);
        command.Parameters.AddWithValue("error", errorCode.Trim());
        command.Parameters.AddWithValue("action", AuditAction.WorkflowGenerationFailed);
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new InvalidOperationException("Workflow generation lease is no longer owned.");
    }
}
