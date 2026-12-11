using Contentverse.Contracts.Queues;
using Npgsql;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlThumbnailOperationsRepository(NpgsqlDataSource dataSource)
    : IThumbnailOperationsRepository
{
    public async ValueTask<ThumbnailOperationsHealth> GetHealthAsync(
        string tenantId, string profile, CancellationToken cancellationToken = default)
    {
        const string totalsSql = """
            WITH eligible AS (
                SELECT civ.item_version_id
                FROM document_content_items ci
                JOIN documents d ON d.tenant_id = ci.tenant_id AND d.document_id = ci.document_id
                JOIN document_content_item_versions civ
                  ON civ.tenant_id = ci.tenant_id AND civ.item_version_id = ci.current_item_version_id
                WHERE ci.tenant_id = @tenant_id AND ci.status = 'Active' AND d.status <> 'Archived'
            ), stored AS (
                SELECT count(*) AS count, COALESCE(sum(o.ciphertext_size_bytes), 0) AS bytes
                FROM document_content_thumbnail_artifacts t
                JOIN eligible e ON e.item_version_id = t.item_version_id
                JOIN document_artifacts a ON a.tenant_id = t.tenant_id AND a.artifact_id = t.artifact_id
                JOIN storage_objects o ON o.tenant_id = a.tenant_id AND o.object_id = a.object_id
                WHERE t.tenant_id = @tenant_id AND t.profile = @profile AND o.status = 'Available'
            ), jobs AS (
                SELECT
                    count(*) FILTER (WHERE status = 'Queued') AS queued,
                    count(*) FILTER (WHERE status = 'Processing') AS processing,
                    count(*) FILTER (WHERE status = 'Queued' AND attempts > 0) AS retrying,
                    count(*) FILTER (WHERE status = 'DeadLettered') AS dead_lettered
                FROM document_processing_jobs
                WHERE tenant_id = @tenant_id AND job_type = 'GenerateThumbnail'
                  AND metadata_json ->> 'profile' = @profile
            )
            SELECT (SELECT count(*) FROM eligible), stored.count,
                   GREATEST((SELECT count(*) FROM eligible) - stored.count, 0),
                   jobs.queued, jobs.processing, jobs.retrying, jobs.dead_lettered, stored.bytes
            FROM stored, jobs
            """;
        await using var totals = dataSource.CreateCommand(totalsSql);
        totals.Parameters.AddWithValue("tenant_id", tenantId);
        totals.Parameters.AddWithValue("profile", profile);
        await using var reader = await totals.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);
        var values = Enumerable.Range(0, 8).Select(reader.GetInt64).ToArray();
        await reader.DisposeAsync();

        const string failuresSql = """
            SELECT job_id, COALESCE(metadata_json ->> 'fileName', 'Unknown file'), attempts,
                   error_code, error_message, updated_at
            FROM document_processing_jobs
            WHERE tenant_id = @tenant_id AND job_type = 'GenerateThumbnail'
              AND metadata_json ->> 'profile' = @profile AND status = 'DeadLettered'
            ORDER BY updated_at DESC LIMIT 10
            """;
        await using var failures = dataSource.CreateCommand(failuresSql);
        failures.Parameters.AddWithValue("tenant_id", tenantId);
        failures.Parameters.AddWithValue("profile", profile);
        var recent = new List<ThumbnailJobFailure>();
        await using var failureReader = await failures.ExecuteReaderAsync(cancellationToken);
        while (await failureReader.ReadAsync(cancellationToken))
            recent.Add(new(failureReader.GetGuid(0), failureReader.GetString(1), failureReader.GetInt32(2),
                failureReader.IsDBNull(3) ? null : failureReader.GetString(3),
                failureReader.IsDBNull(4) ? null : failureReader.GetString(4),
                failureReader.GetFieldValue<DateTimeOffset>(5)));
        return new(values[0], values[1], values[2], values[3], values[4], values[5], values[6],
            values[7], DateTimeOffset.UtcNow, recent);
    }

    public async ValueTask<IReadOnlyList<ThumbnailBackfillCandidate>> ListBackfillCandidatesAsync(
        string tenantId, string profile, int limit, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT civ.document_id, civ.content_item_id, civ.item_version_id, civ.document_version_id,
                   civ.artifact_id, o.object_key, civ.name, civ.media_type, civ.created_at
            FROM document_content_items ci
            JOIN documents d ON d.tenant_id = ci.tenant_id AND d.document_id = ci.document_id
            JOIN document_content_item_versions civ
              ON civ.tenant_id = ci.tenant_id AND civ.item_version_id = ci.current_item_version_id
            JOIN document_artifacts a ON a.tenant_id = civ.tenant_id AND a.artifact_id = civ.artifact_id
            JOIN storage_objects o ON o.tenant_id = a.tenant_id AND o.object_id = a.object_id
            LEFT JOIN document_content_thumbnail_artifacts t
              ON t.tenant_id = civ.tenant_id AND t.item_version_id = civ.item_version_id AND t.profile = @profile
            WHERE ci.tenant_id = @tenant_id AND ci.status = 'Active' AND d.status <> 'Archived'
              AND o.status = 'Available' AND t.item_version_id IS NULL
            ORDER BY civ.created_at, civ.item_version_id
            LIMIT @limit
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("profile", profile);
        command.Parameters.AddWithValue("limit", limit);
        var result = new List<ThumbnailBackfillCandidate>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            result.Add(new(reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetGuid(3),
                reader.GetGuid(4), reader.GetString(5), reader.GetString(6), reader.GetString(7),
                reader.GetFieldValue<DateTimeOffset>(8)));
        return result;
    }
}
