using Contentverse.Modules.Configuration;
using Npgsql;
using NpgsqlTypes;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlIntegrationExecutionRepository(NpgsqlDataSource dataSource)
    : IIntegrationExecutionRepository
{
    private const string Projection = """
        SELECT execution_id, tenant_id, provider_code, source_type, source_id, trigger, status,
               attempt, maximum_attempts, discovered_count, succeeded_count, skipped_count,
               failed_count, continuation_cursor, error_code, error_message, worker_id,
               started_at, completed_at, next_retry_at, created_at
        FROM integration_executions
        """;

    public async ValueTask<IntegrationExecution> StartAsync(
        StartIntegrationExecutionCommand value, CancellationToken cancellationToken = default)
    {
        const string sql = """
            INSERT INTO integration_executions (
                execution_id, tenant_id, provider_code, source_type, source_id, trigger, status,
                attempt, maximum_attempts, worker_id, started_at)
            VALUES (@id, @tenant, @provider, @source_type, @source_id, @trigger, 'Processing',
                    @attempt, @maximum_attempts, @worker, @started_at)
            RETURNING execution_id, tenant_id, provider_code, source_type, source_id, trigger, status,
                      attempt, maximum_attempts, discovered_count, succeeded_count, skipped_count,
                      failed_count, continuation_cursor, error_code, error_message, worker_id,
                      started_at, completed_at, next_retry_at, created_at
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("id", value.ExecutionId);
        command.Parameters.AddWithValue("tenant", value.TenantId);
        command.Parameters.AddWithValue("provider", value.ProviderCode);
        command.Parameters.AddWithValue("source_type", value.SourceType);
        command.Parameters.AddWithValue("source_id", value.SourceId);
        command.Parameters.AddWithValue("trigger", value.Trigger.ToString());
        command.Parameters.AddWithValue("attempt", value.Attempt);
        command.Parameters.AddWithValue("maximum_attempts", value.MaximumAttempts);
        command.Parameters.AddWithValue("worker", value.WorkerId);
        command.Parameters.AddWithValue("started_at", value.StartedAt);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);
        return Read(reader);
    }

    public async ValueTask<bool> HasSucceededItemAsync(
        string tenantId, string providerCode, Guid sourceId, string sourceFingerprint,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT EXISTS (
                SELECT 1 FROM integration_execution_items
                WHERE tenant_id = @tenant AND provider_code = @provider AND source_id = @source_id
                  AND source_fingerprint = @fingerprint AND status IN ('Succeeded', 'Skipped'))
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("provider", providerCode);
        command.Parameters.AddWithValue("source_id", sourceId);
        command.Parameters.AddWithValue("fingerprint", sourceFingerprint);
        return await command.ExecuteScalarAsync(cancellationToken) is true;
    }

    public async ValueTask RecordItemAsync(
        RecordIntegrationExecutionItemCommand value, CancellationToken cancellationToken = default)
    {
        const string sql = """
            INSERT INTO integration_execution_items (
                item_id, execution_id, tenant_id, provider_code, source_id, source_key,
                source_fingerprint, status, capture_session_id, error_code, error_message,
                started_at, completed_at)
            VALUES (@id, @execution, @tenant, @provider, @source_id, @source_key,
                    @fingerprint, @status, @session, @error_code, @error_message,
                    @started_at, @completed_at)
            ON CONFLICT (execution_id, source_fingerprint) DO UPDATE SET
                status = EXCLUDED.status,
                capture_session_id = COALESCE(EXCLUDED.capture_session_id, integration_execution_items.capture_session_id),
                error_code = EXCLUDED.error_code,
                error_message = EXCLUDED.error_message,
                completed_at = EXCLUDED.completed_at
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("id", value.ItemId);
        command.Parameters.AddWithValue("execution", value.ExecutionId);
        command.Parameters.AddWithValue("tenant", value.TenantId);
        command.Parameters.AddWithValue("provider", value.ProviderCode);
        command.Parameters.AddWithValue("source_id", value.SourceId);
        command.Parameters.AddWithValue("source_key", value.SourceKey);
        command.Parameters.AddWithValue("fingerprint", value.SourceFingerprint);
        command.Parameters.AddWithValue("status", value.Status.ToString());
        command.Parameters.AddWithValue("session", NpgsqlDbType.Uuid, (object?)value.CaptureSessionId ?? DBNull.Value);
        command.Parameters.AddWithValue("error_code", NpgsqlDbType.Text, (object?)value.ErrorCode ?? DBNull.Value);
        command.Parameters.AddWithValue("error_message", NpgsqlDbType.Text, (object?)TrimError(value.ErrorMessage) ?? DBNull.Value);
        command.Parameters.AddWithValue("started_at", value.StartedAt);
        command.Parameters.AddWithValue("completed_at", NpgsqlDbType.TimestampTz, (object?)value.CompletedAt ?? DBNull.Value);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async ValueTask<IntegrationExecution> CompleteAsync(
        CompleteIntegrationExecutionCommand value, CancellationToken cancellationToken = default)
    {
        const string sql = """
            UPDATE integration_executions SET
                status = @status, discovered_count = @discovered, succeeded_count = @succeeded,
                skipped_count = @skipped, failed_count = @failed, continuation_cursor = @cursor,
                error_code = @error_code, error_message = @error_message,
                completed_at = @completed_at, next_retry_at = @next_retry
            WHERE execution_id = @id AND tenant_id = @tenant AND status = 'Processing'
            RETURNING execution_id, tenant_id, provider_code, source_type, source_id, trigger, status,
                      attempt, maximum_attempts, discovered_count, succeeded_count, skipped_count,
                      failed_count, continuation_cursor, error_code, error_message, worker_id,
                      started_at, completed_at, next_retry_at, created_at
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("id", value.ExecutionId);
        command.Parameters.AddWithValue("tenant", value.TenantId);
        command.Parameters.AddWithValue("status", value.Status.ToString());
        command.Parameters.AddWithValue("discovered", value.DiscoveredCount);
        command.Parameters.AddWithValue("succeeded", value.SucceededCount);
        command.Parameters.AddWithValue("skipped", value.SkippedCount);
        command.Parameters.AddWithValue("failed", value.FailedCount);
        command.Parameters.AddWithValue("cursor", NpgsqlDbType.Text, (object?)value.ContinuationCursor ?? DBNull.Value);
        command.Parameters.AddWithValue("error_code", NpgsqlDbType.Text, (object?)value.ErrorCode ?? DBNull.Value);
        command.Parameters.AddWithValue("error_message", NpgsqlDbType.Text, (object?)TrimError(value.ErrorMessage) ?? DBNull.Value);
        command.Parameters.AddWithValue("completed_at", value.CompletedAt);
        command.Parameters.AddWithValue("next_retry", NpgsqlDbType.TimestampTz, (object?)value.NextRetryAt ?? DBNull.Value);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
            throw new InvalidOperationException("Integration execution is no longer processing.");
        return Read(reader);
    }

    public async ValueTask<IReadOnlyList<IntegrationExecution>> ListAsync(
        string tenantId, int limit, CancellationToken cancellationToken = default)
    {
        var sql = Projection + " WHERE tenant_id = @tenant ORDER BY started_at DESC LIMIT @limit";
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("limit", Math.Clamp(limit, 1, 200));
        var result = new List<IntegrationExecution>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) result.Add(Read(reader));
        return result;
    }

    public async ValueTask<IReadOnlyList<IntegrationExecutionItem>> ListItemsAsync(
        string tenantId, Guid executionId, int limit, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT item_id, execution_id, tenant_id, provider_code, source_id, source_key,
                   source_fingerprint, status, capture_session_id, error_code, error_message,
                   started_at, completed_at
            FROM integration_execution_items
            WHERE tenant_id = @tenant AND execution_id = @execution
            ORDER BY started_at, source_key LIMIT @limit
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("execution", executionId);
        command.Parameters.AddWithValue("limit", Math.Clamp(limit, 1, 500));
        var result = new List<IntegrationExecutionItem>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) result.Add(new(
            reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2), reader.GetString(3), reader.GetGuid(4),
            reader.GetString(5), reader.GetString(6), Enum.Parse<IntegrationExecutionItemStatus>(reader.GetString(7)),
            NullableGuid(reader, 8), NullableString(reader, 9), NullableString(reader, 10),
            reader.GetFieldValue<DateTimeOffset>(11), NullableDate(reader, 12)));
        return result;
    }

    public async ValueTask<IntegrationExecutionHealth> GetHealthAsync(
        string tenantId, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT count(*) FILTER (WHERE status = 'Processing'),
                   count(*) FILTER (WHERE status = 'RetryScheduled'),
                   count(*) FILTER (WHERE status = 'DeadLettered'),
                   count(*) FILTER (WHERE status IN ('Succeeded', 'PartiallySucceeded') AND started_at >= now() - interval '24 hours'),
                   COALESCE(sum(failed_count) FILTER (WHERE started_at >= now() - interval '24 hours'), 0),
                   max(completed_at) FILTER (WHERE status IN ('Succeeded', 'PartiallySucceeded')),
                   max(completed_at) FILTER (WHERE status IN ('RetryScheduled', 'DeadLettered'))
            FROM integration_executions WHERE tenant_id = @tenant
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);
        return new(checked((int)reader.GetInt64(0)), checked((int)reader.GetInt64(1)),
            checked((int)reader.GetInt64(2)), checked((int)reader.GetInt64(3)),
            checked((int)reader.GetInt64(4)), NullableDate(reader, 5), NullableDate(reader, 6));
    }

    private static IntegrationExecution Read(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetGuid(4),
        Enum.Parse<IntegrationExecutionTrigger>(reader.GetString(5)),
        Enum.Parse<IntegrationExecutionStatus>(reader.GetString(6)), reader.GetInt32(7), reader.GetInt32(8),
        reader.GetInt32(9), reader.GetInt32(10), reader.GetInt32(11), reader.GetInt32(12),
        NullableString(reader, 13), NullableString(reader, 14), NullableString(reader, 15), reader.GetString(16),
        reader.GetFieldValue<DateTimeOffset>(17), NullableDate(reader, 18), NullableDate(reader, 19),
        reader.GetFieldValue<DateTimeOffset>(20));

    private static string? TrimError(string? value) => string.IsNullOrWhiteSpace(value)
        ? null : value.Trim()[..Math.Min(value.Trim().Length, 4000)];
    private static string? NullableString(NpgsqlDataReader reader, int index) => reader.IsDBNull(index) ? null : reader.GetString(index);
    private static Guid? NullableGuid(NpgsqlDataReader reader, int index) => reader.IsDBNull(index) ? null : reader.GetGuid(index);
    private static DateTimeOffset? NullableDate(NpgsqlDataReader reader, int index) => reader.IsDBNull(index) ? null : reader.GetFieldValue<DateTimeOffset>(index);
}
