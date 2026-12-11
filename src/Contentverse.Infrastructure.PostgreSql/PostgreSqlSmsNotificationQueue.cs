using Contentverse.Modules.Notifications;
using Npgsql;
using NpgsqlTypes;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlSmsNotificationQueue(NpgsqlDataSource dataSource) : ISmsNotificationQueue
{
    public async ValueTask EnqueueAsync(QueueSmsNotificationCommand value, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(value.To) || string.IsNullOrWhiteSpace(value.Body)
            || value.Body.Length > 1600 || value.MaxAttempts is < 1 or > 20)
            throw new ArgumentException("A bounded SMS destination, body, and retry policy are required.");
        await using var command = dataSource.CreateCommand("""
            INSERT INTO workflow_sms_notification_jobs (
                notification_id, tenant_id, room_id, requested_by_user_id,
                idempotency_key, correlation_id, to_phone, body, max_attempts, created_at)
            VALUES (@id, @tenant, @room, @actor, @idempotency, @correlation,
                @to, @body, @maximum, @created)
            ON CONFLICT (tenant_id, idempotency_key) DO NOTHING
            """);
        command.Parameters.AddWithValue("id", value.NotificationId);
        command.Parameters.AddWithValue("tenant", value.TenantId);
        command.Parameters.AddWithValue("room", NpgsqlDbType.Uuid,
            (object?)value.RoomId ?? DBNull.Value);
        command.Parameters.AddWithValue("actor", value.RequestedByUserId);
        command.Parameters.AddWithValue("idempotency", value.IdempotencyKey);
        command.Parameters.AddWithValue("correlation", NpgsqlDbType.Text,
            (object?)value.CorrelationId ?? DBNull.Value);
        command.Parameters.AddWithValue("to", value.To);
        command.Parameters.AddWithValue("body", value.Body);
        command.Parameters.AddWithValue("maximum", value.MaxAttempts);
        command.Parameters.AddWithValue("created", value.CreatedAt);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async ValueTask<SmsNotificationJob?> DequeueAsync(
        string workerId, TimeSpan leaseDuration, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(workerId) || workerId.Length > 200
            || leaseDuration <= TimeSpan.Zero || leaseDuration > TimeSpan.FromHours(1))
            throw new ArgumentException("A bounded worker ID and lease from greater than zero through one hour are required.");
        await using var command = dataSource.CreateCommand("""
            UPDATE workflow_sms_notification_jobs
            SET status = 'Processing', attempts = attempts + 1,
                locked_at = now(), locked_by = @worker,
                lease_expires_at = now() + @lease
            WHERE notification_id = (
                SELECT notification_id FROM workflow_sms_notification_jobs
                WHERE (status IN ('Queued', 'RetryScheduled') AND available_at <= now())
                   OR (status = 'Processing' AND lease_expires_at < now())
                ORDER BY available_at, created_at FOR UPDATE SKIP LOCKED LIMIT 1)
            RETURNING notification_id, tenant_id, room_id, requested_by_user_id,
                correlation_id, to_phone, body, attempts, max_attempts, created_at,
                lease_expires_at
            """);
        command.Parameters.AddWithValue("worker", workerId);
        command.Parameters.AddWithValue("lease", leaseDuration);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        return new(reader.GetGuid(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetGuid(2),
            reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetString(4), reader.GetString(5),
            reader.GetString(6), reader.GetInt32(7), reader.GetInt32(8), reader.GetFieldValue<DateTimeOffset>(9),
            reader.GetFieldValue<DateTimeOffset>(10));
    }

    public async ValueTask MarkSucceededAsync(string tenantId, Guid notificationId, string workerId,
        int expectedAttempt, string? providerMessageId, CancellationToken cancellationToken = default)
    {
        ValidateCompletion(tenantId, workerId, expectedAttempt);
        if (providerMessageId?.Length > 200) throw new ArgumentOutOfRangeException(nameof(providerMessageId));
        await using var command = dataSource.CreateCommand("""
            UPDATE workflow_sms_notification_jobs
            SET status = 'Succeeded', sent_at = now(), provider_message_id = @provider,
                to_phone = 'redacted', body = 'Notification delivered.',
                locked_at = NULL, locked_by = NULL, lease_expires_at = NULL,
                last_error_code = NULL, last_error_message = NULL
            WHERE tenant_id = @tenant AND notification_id = @id
              AND status = 'Processing' AND locked_by = @worker
              AND attempts = @attempt AND lease_expires_at >= now()
            """);
        command.Parameters.AddWithValue("tenant", tenantId.Trim());
        command.Parameters.AddWithValue("id", notificationId);
        command.Parameters.AddWithValue("worker", workerId);
        command.Parameters.AddWithValue("attempt", expectedAttempt);
        command.Parameters.AddWithValue("provider", NpgsqlDbType.Text,
            (object?)providerMessageId ?? DBNull.Value);
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new InvalidOperationException("SMS notification lease is no longer owned by this worker.");
    }

    public async ValueTask MarkFailedAsync(string tenantId, Guid notificationId, string workerId,
        int expectedAttempt, SmsDeliveryResult result, TimeSpan retryDelay,
        CancellationToken cancellationToken = default)
    {
        ValidateCompletion(tenantId, workerId, expectedAttempt);
        if (retryDelay < TimeSpan.Zero || retryDelay > TimeSpan.FromDays(1))
            throw new ArgumentOutOfRangeException(nameof(retryDelay));
        await using var command = dataSource.CreateCommand("""
            UPDATE workflow_sms_notification_jobs
            SET status = CASE WHEN @transient AND attempts < max_attempts
                    THEN 'RetryScheduled' ELSE 'DeadLettered' END,
                available_at = CASE WHEN @transient AND attempts < max_attempts
                    THEN now() + @delay ELSE available_at END,
                locked_at = NULL, locked_by = NULL, lease_expires_at = NULL, last_error_code = @code,
                last_error_message = left(@message, 2000)
            WHERE tenant_id = @tenant AND notification_id = @id
              AND status = 'Processing' AND locked_by = @worker
              AND attempts = @attempt AND lease_expires_at >= now()
            """);
        command.Parameters.AddWithValue("tenant", tenantId.Trim());
        command.Parameters.AddWithValue("id", notificationId);
        command.Parameters.AddWithValue("worker", workerId);
        command.Parameters.AddWithValue("attempt", expectedAttempt);
        command.Parameters.AddWithValue("transient", result.IsTransient);
        command.Parameters.AddWithValue("delay", retryDelay);
        command.Parameters.AddWithValue("code", NpgsqlDbType.Text,
            (object?)result.ErrorCode ?? DBNull.Value);
        command.Parameters.AddWithValue("message", NpgsqlDbType.Text,
            (object?)result.ErrorMessage ?? DBNull.Value);
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new InvalidOperationException("SMS notification lease is no longer owned by this worker.");
    }

    private static void ValidateCompletion(string tenantId, string workerId, int expectedAttempt)
    {
        if (string.IsNullOrWhiteSpace(tenantId) || tenantId.Length > 200
            || string.IsNullOrWhiteSpace(workerId) || workerId.Length > 200
            || expectedAttempt < 1)
            throw new ArgumentException("Tenant, bounded worker ID, and a positive expected attempt are required.");
    }
}
