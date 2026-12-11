using Contentverse.Modules.Capture;
using Npgsql;
using NpgsqlTypes;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlCaptureAiJobRepository(NpgsqlDataSource dataSource) : ICaptureAiJobRepository
{
    public async ValueTask<Guid?> FindLatestJobIdAsync(
        string tenantId, Guid sessionId, int candidateOrdinal, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT job_id FROM document_processing_jobs
            WHERE tenant_id = @tenant_id AND job_type = 'CaptureAiInference'
              AND metadata_json ->> 'captureSessionId' = @session_id
              AND metadata_json ->> 'candidateOrdinal' = @candidate_ordinal
              AND metadata_json ->> 'aiCapability' IN ('ExtractMetadata', 'ClassifyDocument')
            ORDER BY created_at DESC, job_id DESC LIMIT 1
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("session_id", sessionId.ToString());
        command.Parameters.AddWithValue("candidate_ordinal", candidateOrdinal.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var result = await command.ExecuteScalarAsync(cancellationToken);
        return result is Guid jobId ? jobId : null;
    }

    public async ValueTask<CaptureAiJob?> FindAsync(
        string tenantId, Guid jobId, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT j.job_id, j.tenant_id, j.metadata_json ->> 'captureSessionId',
                   j.metadata_json ->> 'aiCapability', j.status,
                   j.metadata_json ->> 'pageOrdinals', COALESCE(r.model_id, ''),
                   r.result_json::text, j.error_code, j.error_message,
                   COALESCE(r.candidate_ordinal, NULLIF(j.metadata_json ->> 'candidateOrdinal', '')::integer, 1),
                   COALESCE(r.review_status, 'Pending'), r.reviewed_by, r.review_json::text, r.reviewed_at,
                   j.created_at, j.completed_at
            FROM document_processing_jobs j
            LEFT JOIN capture_ai_results r ON r.job_id = j.job_id AND r.tenant_id = j.tenant_id
            WHERE j.tenant_id = @tenant_id AND j.job_id = @job_id
              AND j.job_type = 'CaptureAiInference'
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("job_id", jobId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        if (!Guid.TryParse(reader.GetString(2), out var sessionId) ||
            !Enum.TryParse<CaptureAiCapability>(reader.GetString(3), true, out var capability))
            throw new InvalidDataException("Stored capture AI job metadata is invalid.");
        return new CaptureAiJob(
            reader.GetGuid(0), reader.GetString(1), sessionId, reader.GetInt32(10), capability, reader.GetString(4),
            CaptureAiJobMetadata.ParsePageOrdinals(reader.IsDBNull(5) ? null : reader.GetString(5)),
            reader.GetString(6), reader.IsDBNull(7) ? null : reader.GetString(7),
            reader.IsDBNull(8) ? null : reader.GetString(8),
            reader.IsDBNull(9) ? null : reader.GetString(9), reader.GetString(11),
            reader.IsDBNull(12) ? null : reader.GetString(12),
            reader.IsDBNull(13) ? null : reader.GetString(13),
            reader.IsDBNull(14) ? null : reader.GetFieldValue<DateTimeOffset>(14),
            reader.GetFieldValue<DateTimeOffset>(15),
            reader.IsDBNull(16) ? null : reader.GetFieldValue<DateTimeOffset>(16));
    }

    public async ValueTask SaveResultAsync(
        SaveCaptureAiResultCommand command, CancellationToken cancellationToken = default)
    {
        const string sql = """
            WITH owned AS (
                SELECT 1 FROM document_processing_jobs
                WHERE tenant_id = @tenant_id AND job_id = @job_id
                  AND status = 'Processing' AND lease_id = @lease_id
                  AND attempts = @attempt AND lease_expires_at > now()
            )
            INSERT INTO capture_ai_results (
                job_id, tenant_id, session_id, candidate_ordinal, capability, model_id, page_ordinals, result_json, completed_at)
            SELECT @job_id, @tenant_id, @session_id, @candidate_ordinal, @capability,
                   @model_id, @page_ordinals, @result_json, @completed_at
            FROM owned
            ON CONFLICT (job_id) DO UPDATE SET
                model_id = EXCLUDED.model_id,
                page_ordinals = EXCLUDED.page_ordinals,
                result_json = EXCLUDED.result_json,
                completed_at = EXCLUDED.completed_at
            """;
        await using var db = dataSource.CreateCommand(sql);
        db.Parameters.AddWithValue("job_id", command.JobId);
        db.Parameters.AddWithValue("tenant_id", command.TenantId);
        db.Parameters.AddWithValue("lease_id", command.LeaseId);
        db.Parameters.AddWithValue("attempt", command.Attempt);
        db.Parameters.AddWithValue("session_id", command.SessionId);
        db.Parameters.AddWithValue("candidate_ordinal", command.CandidateOrdinal);
        db.Parameters.AddWithValue("capability", command.Capability.ToString());
        db.Parameters.AddWithValue("model_id", command.ModelId);
        db.Parameters.AddWithValue("page_ordinals", command.PageOrdinals.ToArray());
        db.Parameters.AddWithValue("result_json", NpgsqlDbType.Jsonb, command.ResultJson);
        db.Parameters.AddWithValue("completed_at", command.CompletedAt);
        if (await db.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new InvalidOperationException("The capture-AI processing lease was lost.");
    }

    public async ValueTask<bool> ReviewAsync(
        ReviewCaptureAiResultCommand command, CancellationToken cancellationToken = default)
    {
        const string sql = """
            UPDATE capture_ai_results
            SET review_status = @review_status, reviewed_by = @reviewed_by,
                review_json = @review_json, reviewed_at = @reviewed_at
            WHERE tenant_id = @tenant_id AND job_id = @job_id AND review_status = 'Pending'
            """;
        await using var db = dataSource.CreateCommand(sql);
        db.Parameters.AddWithValue("tenant_id", command.TenantId);
        db.Parameters.AddWithValue("job_id", command.JobId);
        db.Parameters.AddWithValue("review_status", command.ReviewStatus);
        db.Parameters.AddWithValue("reviewed_by", command.ReviewedBy);
        db.Parameters.AddWithValue("review_json", NpgsqlDbType.Jsonb, command.ReviewJson);
        db.Parameters.AddWithValue("reviewed_at", command.ReviewedAt);
        return await db.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    public async ValueTask<bool> CancelQueuedAsync(
        string tenantId, Guid jobId, CancellationToken cancellationToken = default)
    {
        const string sql = """
            UPDATE document_processing_jobs
            SET status = 'Failed', error_code = 'Cancelled', error_message = 'Cancelled by the requesting user.',
                completed_at = now(), lease_expires_at = NULL, lease_id = NULL, updated_at = now()
            WHERE tenant_id = @tenant_id AND job_id = @job_id AND job_type = 'CaptureAiInference'
              AND status = 'Queued'
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("job_id", jobId);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }
}
