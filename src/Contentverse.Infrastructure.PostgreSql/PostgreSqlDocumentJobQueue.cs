using System.Text.Json;
using Contentverse.Contracts.Jobs;
using Contentverse.Contracts.Queues;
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
                'Queued',
                @created_at
            )
            """;

        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("job_id", job.JobId);
        command.Parameters.AddWithValue("tenant_id", job.TenantId);
        command.Parameters.AddWithValue("requested_by_user_id", job.RequestedByUserId);
        command.Parameters.AddWithValue("job_type", job.JobType.ToString());
        command.Parameters.AddWithValue("source_object_key", job.SourceObjectKey);
        command.Parameters.AddWithValue("target_object_key", (object?)job.TargetObjectKey ?? DBNull.Value);
        command.Parameters.AddWithValue("metadata_json", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(job.Metadata));
        command.Parameters.AddWithValue("created_at", job.CreatedAt);

        await command.ExecuteNonQueryAsync(cancellationToken);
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
                attempts = attempts + 1,
                updated_at = now()
            WHERE job_id = (
                SELECT job_id
                FROM document_processing_jobs
                WHERE (status = 'Queued' OR (status = 'Processing' AND lease_expires_at < now()))
                  AND job_type = ANY(@job_types)
                ORDER BY created_at
                FOR UPDATE SKIP LOCKED
                LIMIT 1
            )
            RETURNING job_id, tenant_id, requested_by_user_id, job_type, source_object_key, target_object_key, metadata_json, created_at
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
            reader.GetFieldValue<DateTimeOffset>(7));
    }

    public async ValueTask CompleteAsync(DocumentProcessingResult result, CancellationToken cancellationToken = default)
    {
        const string sql = """
            UPDATE document_processing_jobs
            SET status = CASE WHEN @succeeded THEN 'Succeeded' ELSE 'Failed' END,
                target_object_key = COALESCE(@output_object_key, target_object_key),
                completed_at = @completed_at,
                error_code = @error_code,
                error_message = @error_message,
                lease_expires_at = NULL,
                updated_at = now()
            WHERE job_id = @job_id AND tenant_id = @tenant_id AND status = 'Processing'
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("job_id", result.JobId);
        command.Parameters.AddWithValue("tenant_id", result.TenantId);
        command.Parameters.AddWithValue("succeeded", result.Succeeded);
        command.Parameters.AddWithValue("output_object_key", (object?)result.OutputObjectKey ?? DBNull.Value);
        command.Parameters.AddWithValue("completed_at", result.CompletedAt);
        command.Parameters.AddWithValue("error_code", (object?)result.ErrorCode ?? DBNull.Value);
        command.Parameters.AddWithValue("error_message", (object?)result.ErrorMessage ?? DBNull.Value);
        var affected = await command.ExecuteNonQueryAsync(cancellationToken);
        if (affected != 1) throw new InvalidOperationException("Processing job could not be completed because its lease is no longer active.");
    }
}
