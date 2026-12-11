using System.Text.Json;
using Contentverse.Contracts.Jobs;
using Contentverse.Contracts.Queues;
using Contentverse.Modules.Audit;
using Contentverse.Modules.Notifications;
using Npgsql;
using NpgsqlTypes;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlDocumentJobQueue(NpgsqlDataSource dataSource) : IDocumentJobQueue
{
    public async ValueTask EnqueueAsync(
        DocumentProcessingJob job,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            INSERT INTO document_processing_jobs (
                job_id,
                tenant_id,
                requested_by_user_id,
                job_type,
                source_object_key,
                target_object_key,
                metadata_json,
                priority,
                status,
                created_at
            )
            VALUES (
                @job_id,
                @tenant_id,
                @requested_by_user_id,
                @job_type,
                @source_object_key,
                @target_object_key,
                @metadata_json,
                @priority,
                'Queued',
                @created_at
            )
            ON CONFLICT (job_id) DO UPDATE
            SET priority = LEAST(document_processing_jobs.priority, EXCLUDED.priority),
                status = CASE WHEN document_processing_jobs.status IN ('Failed', 'DeadLettered') THEN 'Queued' ELSE document_processing_jobs.status END,
                attempts = CASE WHEN document_processing_jobs.status IN ('Failed', 'DeadLettered') THEN 0 ELSE document_processing_jobs.attempts END,
                started_at = CASE WHEN document_processing_jobs.status IN ('Failed', 'DeadLettered') THEN NULL ELSE document_processing_jobs.started_at END,
                completed_at = CASE WHEN document_processing_jobs.status IN ('Failed', 'DeadLettered') THEN NULL ELSE document_processing_jobs.completed_at END,
                error_code = CASE WHEN document_processing_jobs.status IN ('Failed', 'DeadLettered') THEN NULL ELSE document_processing_jobs.error_code END,
                error_message = CASE WHEN document_processing_jobs.status IN ('Failed', 'DeadLettered') THEN NULL ELSE document_processing_jobs.error_message END,
                lease_expires_at = CASE WHEN document_processing_jobs.status IN ('Failed', 'DeadLettered') THEN NULL ELSE document_processing_jobs.lease_expires_at END,
                lease_id = CASE WHEN document_processing_jobs.status IN ('Failed', 'DeadLettered') THEN NULL ELSE document_processing_jobs.lease_id END,
                updated_at = now()
            """;

        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("job_id", job.JobId);
        command.Parameters.AddWithValue("tenant_id", job.TenantId);
        command.Parameters.AddWithValue("requested_by_user_id", job.RequestedByUserId);
        command.Parameters.AddWithValue("job_type", job.JobType.ToString());
        command.Parameters.AddWithValue("source_object_key", job.SourceObjectKey);
        command.Parameters.AddWithValue("target_object_key", (object?)job.TargetObjectKey ?? DBNull.Value);
        command.Parameters.AddWithValue("metadata_json", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(job.Metadata));
        command.Parameters.AddWithValue("priority", job.Priority);
        command.Parameters.AddWithValue("created_at", job.CreatedAt);

        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async ValueTask EnqueueFromJobAsync(
        DocumentProcessingJob job, DocumentProcessingWriteClaim processingClaim,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(processingClaim.JobType) ||
            string.IsNullOrWhiteSpace(processingClaim.MetadataKey) ||
            string.IsNullOrWhiteSpace(processingClaim.MetadataValue))
            throw new ArgumentException("The owning document-processing claim is invalid.");
        const string sql = """
            WITH owned AS MATERIALIZED (
                SELECT 1
                FROM document_processing_jobs
                WHERE tenant_id = @tenant_id AND job_id = @parent_job_id AND status = 'Processing'
                  AND lease_id = @parent_lease_id AND attempts = @parent_attempt
                  AND lease_expires_at > now() AND job_type = @parent_job_type
                  AND metadata_json ->> @parent_metadata_key = @parent_metadata_value
                FOR UPDATE
            )
            INSERT INTO document_processing_jobs (
                job_id, tenant_id, requested_by_user_id, job_type, source_object_key,
                target_object_key, metadata_json, priority, status, created_at)
            SELECT @job_id, @tenant_id, @requested_by_user_id, @job_type, @source_object_key,
                   @target_object_key, @metadata_json, @priority, 'Queued', @created_at
            FROM owned
            ON CONFLICT (job_id) DO UPDATE
            SET priority = LEAST(document_processing_jobs.priority, EXCLUDED.priority),
                status = CASE WHEN document_processing_jobs.status IN ('Failed', 'DeadLettered')
                    THEN 'Queued' ELSE document_processing_jobs.status END,
                attempts = CASE WHEN document_processing_jobs.status IN ('Failed', 'DeadLettered')
                    THEN 0 ELSE document_processing_jobs.attempts END,
                started_at = CASE WHEN document_processing_jobs.status IN ('Failed', 'DeadLettered')
                    THEN NULL ELSE document_processing_jobs.started_at END,
                completed_at = CASE WHEN document_processing_jobs.status IN ('Failed', 'DeadLettered')
                    THEN NULL ELSE document_processing_jobs.completed_at END,
                error_code = CASE WHEN document_processing_jobs.status IN ('Failed', 'DeadLettered')
                    THEN NULL ELSE document_processing_jobs.error_code END,
                error_message = CASE WHEN document_processing_jobs.status IN ('Failed', 'DeadLettered')
                    THEN NULL ELSE document_processing_jobs.error_message END,
                lease_expires_at = CASE WHEN document_processing_jobs.status IN ('Failed', 'DeadLettered')
                    THEN NULL ELSE document_processing_jobs.lease_expires_at END,
                lease_id = CASE WHEN document_processing_jobs.status IN ('Failed', 'DeadLettered')
                    THEN NULL ELSE document_processing_jobs.lease_id END,
                updated_at = now()
            """;
        await using var command = dataSource.CreateCommand(sql);
        AddJobParameters(command, job);
        command.Parameters.AddWithValue("parent_job_id", processingClaim.JobId);
        command.Parameters.AddWithValue("parent_lease_id", processingClaim.LeaseId);
        command.Parameters.AddWithValue("parent_attempt", processingClaim.Attempt);
        command.Parameters.AddWithValue("parent_job_type", processingClaim.JobType);
        command.Parameters.AddWithValue("parent_metadata_key", processingClaim.MetadataKey);
        command.Parameters.AddWithValue("parent_metadata_value", processingClaim.MetadataValue);
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new InvalidOperationException("The parent document-processing lease is no longer owned by this attempt.");
    }

    public async ValueTask<DocumentProcessingJob?> DequeueAsync(
        IReadOnlySet<DocumentJobType> supportedJobTypes,
        CancellationToken cancellationToken = default)
    {
        if (supportedJobTypes.Count == 0)
        {
            return null;
        }

        const string sql = """
            UPDATE document_processing_jobs
            SET status = 'Processing',
                started_at = now(),
                lease_expires_at = now() + interval '5 minutes',
                lease_id = gen_random_uuid(),
                attempts = attempts + 1,
                updated_at = now()
            WHERE job_id = (
                SELECT job_id
                FROM document_processing_jobs
                WHERE (status = 'Queued' OR (status = 'Processing' AND lease_expires_at < now()))
                  AND attempts < 3
                  AND job_type = ANY(@job_types)
                ORDER BY priority, created_at
                FOR UPDATE SKIP LOCKED
                LIMIT 1
            )
            RETURNING job_id, tenant_id, requested_by_user_id, job_type, source_object_key, target_object_key,
                      metadata_json, created_at, priority, attempts, lease_id
            """;

        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("job_types", supportedJobTypes.Select(jobType => jobType.ToString()).ToArray());

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);

        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        var metadata = JsonSerializer.Deserialize<Dictionary<string, string>>(reader.GetString(6))
            ?? new Dictionary<string, string>();

        return new DocumentProcessingJob(
            reader.GetGuid(0),
            reader.GetString(1),
            reader.GetString(2),
            Enum.Parse<DocumentJobType>(reader.GetString(3), ignoreCase: true),
            reader.GetString(4),
            await reader.IsDBNullAsync(5, cancellationToken) ? null : reader.GetString(5),
            metadata,
            reader.GetFieldValue<DateTimeOffset>(7),
            reader.GetInt32(8),
            reader.GetInt32(9),
            reader.GetGuid(10));
    }

    public async ValueTask<bool> RenewLeaseAsync(
        string tenantId, Guid jobId, Guid leaseId, int attempt,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            UPDATE document_processing_jobs
            SET lease_expires_at = GREATEST(lease_expires_at, now() + interval '5 minutes'),
                updated_at = now()
            WHERE tenant_id = @tenant_id AND job_id = @job_id AND status = 'Processing'
              AND lease_id = @lease_id AND attempts = @attempt AND lease_expires_at > now()
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("job_id", jobId);
        command.Parameters.AddWithValue("lease_id", leaseId);
        command.Parameters.AddWithValue("attempt", attempt);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    public async ValueTask CompleteAsync(DocumentProcessingResult result, CancellationToken cancellationToken = default)
    {
        if (result.LeaseId is null || result.Attempt < 1)
            throw new InvalidOperationException("Document-processing completion requires its claimed lease identity and attempt.");
        const string sql = """
            UPDATE document_processing_jobs
            SET status = CASE
                    WHEN @succeeded THEN 'Succeeded'
                    WHEN attempts < 3 THEN 'Queued'
                    ELSE 'DeadLettered'
                END,
                target_object_key = COALESCE(@output_object_key, target_object_key),
                completed_at = CASE WHEN @succeeded OR attempts >= 3 THEN @completed_at ELSE NULL END,
                error_code = @error_code,
                error_message = @error_message,
                lease_expires_at = NULL,
                lease_id = NULL,
                updated_at = now()
            WHERE job_id = @job_id AND tenant_id = @tenant_id AND status = 'Processing'
              AND lease_id = @lease_id AND attempts = @attempt AND lease_expires_at > now()
            RETURNING requested_by_user_id, job_type, metadata_json, status
            """;
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("job_id", result.JobId);
        command.Parameters.AddWithValue("tenant_id", result.TenantId);
        command.Parameters.AddWithValue("lease_id", result.LeaseId.Value);
        command.Parameters.AddWithValue("attempt", result.Attempt);
        command.Parameters.AddWithValue("succeeded", result.Succeeded);
        command.Parameters.AddWithValue("output_object_key", (object?)result.OutputObjectKey ?? DBNull.Value);
        command.Parameters.AddWithValue("completed_at", result.CompletedAt);
        command.Parameters.AddWithValue("error_code", (object?)result.ErrorCode ?? DBNull.Value);
        command.Parameters.AddWithValue("error_message", (object?)result.ErrorMessage ?? DBNull.Value);
        string requestedBy;
        DocumentJobType jobType;
        IReadOnlyDictionary<string, string> metadata;
        string status;
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            if (!await reader.ReadAsync(cancellationToken))
                throw new InvalidOperationException("Processing job could not be completed because its lease is no longer active.");
            requestedBy = reader.GetString(0);
            jobType = Enum.Parse<DocumentJobType>(reader.GetString(1), true);
            metadata = JsonSerializer.Deserialize<Dictionary<string, string>>(reader.GetString(2))
                ?? new Dictionary<string, string>();
            status = reader.GetString(3);
        }

        if (status == "DeadLettered" && jobType != DocumentJobType.GenerateThumbnail)
        {
            var documentId = MetadataGuid(metadata, "documentId");
            var sessionId = MetadataGuid(metadata, "captureSessionId");
            var roomId = MetadataGuid(metadata, "roomId");
            var actionUrl = documentId is Guid document
                ? $"/viewer/{document}"
                : sessionId is Guid session
                    ? $"/capture?filter=Failed&session={session}"
                    : "/processing-jobs?status=failed";
            var message = string.IsNullOrWhiteSpace(result.ErrorMessage)
                ? $"{JobLabel(jobType)} failed after three processing attempts."
                : $"{JobLabel(jobType)} failed after three processing attempts. {result.ErrorMessage.Trim()}";
            await PostgreSqlUserNotificationPublisher.PublishAsync(
                connection, transaction, new(
                    result.TenantId, requestedBy, roomId, "DocumentProcessingFailed",
                    "DocumentProcessingJob", result.JobId.ToString(), UserNotificationSeverity.Urgent,
                    "Document processing needs your attention", message, actionUrl, true,
                    $"DocumentProcessingFailed:{result.JobId}:{requestedBy}",
                    Payload: new Dictionary<string, string>
                    {
                        ["jobType"] = jobType.ToString(),
                        ["errorCode"] = result.ErrorCode ?? string.Empty
                    }), cancellationToken);
        }
        await using (var audit = new NpgsqlCommand("""
            INSERT INTO audit_events (
                audit_event_id, tenant_id, user_id, action, entity_type, entity_id,
                succeeded, failure_reason, metadata_json, occurred_at)
            VALUES (
                @audit_event_id, @tenant_id, @user_id, @action, 'DocumentProcessingJob', @entity_id,
                @succeeded, @failure_reason, @metadata_json, @occurred_at)
            """, connection, transaction))
        {
            audit.Parameters.AddWithValue("audit_event_id", Guid.NewGuid());
            audit.Parameters.AddWithValue("tenant_id", result.TenantId);
            audit.Parameters.AddWithValue("user_id", requestedBy);
            audit.Parameters.AddWithValue("action", AuditAction.DocumentJobCompleted);
            audit.Parameters.AddWithValue("entity_id", result.JobId.ToString());
            audit.Parameters.AddWithValue("succeeded", result.Succeeded);
            audit.Parameters.AddWithValue("failure_reason", (object?)result.ErrorMessage ?? DBNull.Value);
            audit.Parameters.AddWithValue("metadata_json", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(
                new Dictionary<string, string>
                {
                    ["jobType"] = result.JobType.ToString(),
                    ["errorCode"] = result.ErrorCode ?? string.Empty,
                    ["queueStatus"] = status
                }));
            audit.Parameters.AddWithValue("occurred_at", result.CompletedAt);
            await audit.ExecuteNonQueryAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
    }

    private static Guid? MetadataGuid(IReadOnlyDictionary<string, string> metadata, string key) =>
        metadata.TryGetValue(key, out var value) && Guid.TryParse(value, out var id) ? id : null;

    private static void AddJobParameters(NpgsqlCommand command, DocumentProcessingJob job)
    {
        command.Parameters.AddWithValue("job_id", job.JobId);
        command.Parameters.AddWithValue("tenant_id", job.TenantId);
        command.Parameters.AddWithValue("requested_by_user_id", job.RequestedByUserId);
        command.Parameters.AddWithValue("job_type", job.JobType.ToString());
        command.Parameters.AddWithValue("source_object_key", job.SourceObjectKey);
        command.Parameters.AddWithValue("target_object_key", (object?)job.TargetObjectKey ?? DBNull.Value);
        command.Parameters.AddWithValue("metadata_json", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(job.Metadata));
        command.Parameters.AddWithValue("priority", job.Priority);
        command.Parameters.AddWithValue("created_at", job.CreatedAt);
    }

    private static string JobLabel(DocumentJobType jobType) => jobType switch
    {
        DocumentJobType.RunOcr => "OCR",
        DocumentJobType.ExtractText => "Text extraction",
        DocumentJobType.ConvertOfficeDocument => "Office conversion",
        DocumentJobType.RenderPdf => "PDF rendering",
        DocumentJobType.RenderPreview => "Preview generation",
        DocumentJobType.BuildDocumentSemanticIndex => "AI search indexing",
        DocumentJobType.IndexDocument => "Document indexing",
        DocumentJobType.BatchScanImport => "Capture import",
        _ => "Document processing"
    };
}
