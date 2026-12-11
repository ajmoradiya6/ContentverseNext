using System.Text.Json;
using Contentverse.Modules.Notifications;
using Npgsql;
using NpgsqlTypes;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlEmailNotificationQueue(NpgsqlDataSource dataSource) : IEmailNotificationQueue
{
    public async ValueTask<EmailNotificationReceipt> EnqueueAsync(
        QueueEmailNotificationCommand value, CancellationToken cancellationToken = default)
    {
        if (value.To.Count == 0) throw new ArgumentException("At least one recipient is required.");
        if (string.IsNullOrWhiteSpace(value.Subject)) throw new ArgumentException("Email subject is required.");
        if (value.MaxAttempts is < 1 or > 20) throw new ArgumentOutOfRangeException(nameof(value.MaxAttempts));

        const string sql = """
            INSERT INTO email_notification_jobs (
                notification_id, tenant_id, room_id, requested_by_user_id, idempotency_key,
                correlation_id, to_addresses_json, cc_addresses_json, bcc_addresses_json,
                subject, body, body_format, max_attempts, created_at)
            SELECT @notification_id, @tenant_id, @room_id, @requested_by, @idempotency_key,
                   @correlation_id, @to_json, @cc_json, @bcc_json,
                   @subject, @body, @body_format, @max_attempts, @created_at
            WHERE @room_id IS NULL OR EXISTS (
                SELECT 1 FROM rooms WHERE room_id = @room_id AND tenant_id = @tenant_id)
            ON CONFLICT (tenant_id, idempotency_key) WHERE idempotency_key IS NOT NULL DO NOTHING
            RETURNING notification_id, tenant_id, status, attempts, max_attempts, last_error_code, created_at, sent_at
            """;
        await using var command = dataSource.CreateCommand(sql);
        AddEnqueueParameters(command, value);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (await reader.ReadAsync(cancellationToken)) return ReadReceipt(reader);
        await reader.DisposeAsync();

        if (value.IdempotencyKey is null)
            throw new ArgumentException("Room does not belong to the request tenant.");

        const string existingSql = """
            SELECT notification_id, tenant_id, status, attempts, max_attempts, last_error_code, created_at, sent_at
            FROM email_notification_jobs WHERE tenant_id = @tenant_id AND idempotency_key = @idempotency_key
            """;
        await using var existing = dataSource.CreateCommand(existingSql);
        existing.Parameters.AddWithValue("tenant_id", value.TenantId);
        existing.Parameters.AddWithValue("idempotency_key", value.IdempotencyKey);
        await using var existingReader = await existing.ExecuteReaderAsync(cancellationToken);
        if (!await existingReader.ReadAsync(cancellationToken))
            throw new ArgumentException("Room does not belong to the request tenant.");
        return ReadReceipt(existingReader);
    }

    public async ValueTask<EmailNotificationJob?> DequeueAsync(
        string workerId, TimeSpan leaseDuration, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(workerId) || workerId.Length > 200
            || leaseDuration <= TimeSpan.Zero || leaseDuration > TimeSpan.FromHours(1))
            throw new ArgumentException("A bounded worker ID and lease from greater than zero through one hour are required.");
        const string sql = """
            UPDATE email_notification_jobs
            SET status = 'Processing', attempts = attempts + 1, locked_at = now(),
                locked_by = @worker_id, lease_expires_at = now() + @lease_duration
            WHERE notification_id = (
                SELECT notification_id FROM email_notification_jobs
                WHERE ((status IN ('Queued', 'RetryScheduled') AND available_at <= now())
                    OR (status = 'Processing' AND lease_expires_at < now()))
                ORDER BY available_at, created_at
                FOR UPDATE SKIP LOCKED LIMIT 1)
            RETURNING notification_id, tenant_id, room_id, requested_by_user_id, correlation_id,
                      to_addresses_json::text, cc_addresses_json::text, bcc_addresses_json::text,
                      subject, body, body_format, status, attempts, max_attempts, created_at,
                      lease_expires_at
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("worker_id", workerId);
        command.Parameters.AddWithValue("lease_duration", leaseDuration);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        return new EmailNotificationJob(
            reader.GetGuid(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetGuid(2),
            reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetString(4),
            ReadAddresses(reader.GetString(5)), ReadAddresses(reader.GetString(6)), ReadAddresses(reader.GetString(7)),
            reader.GetString(8), reader.GetString(9), Enum.Parse<EmailBodyFormat>(reader.GetString(10), true),
            Enum.Parse<EmailNotificationStatus>(reader.GetString(11), true), reader.GetInt32(12), reader.GetInt32(13),
            reader.GetFieldValue<DateTimeOffset>(14), reader.GetFieldValue<DateTimeOffset>(15));
    }

    public async ValueTask MarkSucceededAsync(string tenantId, Guid notificationId, string workerId,
        int expectedAttempt, CancellationToken cancellationToken = default)
    {
        ValidateCompletion(tenantId, workerId, expectedAttempt);
        const string sql = """
            UPDATE email_notification_jobs SET status = 'Succeeded', sent_at = now(), locked_at = NULL,
                locked_by = NULL, lease_expires_at = NULL,
                to_addresses_json = '["redacted@invalid"]'::jsonb,
                cc_addresses_json = '[]'::jsonb,
                bcc_addresses_json = '[]'::jsonb,
                subject = 'Notification delivered', body = 'Notification delivered.',
                last_error_code = NULL, last_error_message = NULL
            WHERE tenant_id = @tenant_id AND notification_id = @id
              AND status = 'Processing' AND locked_by = @worker_id
              AND attempts = @expected_attempt AND lease_expires_at >= now()
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId.Trim());
        command.Parameters.AddWithValue("id", notificationId);
        command.Parameters.AddWithValue("worker_id", workerId);
        command.Parameters.AddWithValue("expected_attempt", expectedAttempt);
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new InvalidOperationException("Notification lease is no longer owned by this worker.");
    }

    public async ValueTask<EmailNotificationReceipt> MarkFailedAsync(
        string tenantId, Guid notificationId, string workerId, int expectedAttempt,
        EmailDeliveryResult result, TimeSpan retryDelay,
        CancellationToken cancellationToken = default)
    {
        ValidateCompletion(tenantId, workerId, expectedAttempt);
        if (retryDelay < TimeSpan.Zero || retryDelay > TimeSpan.FromDays(1))
            throw new ArgumentOutOfRangeException(nameof(retryDelay));
        const string sql = """
            UPDATE email_notification_jobs
            SET status = CASE WHEN @is_transient AND attempts < max_attempts THEN 'RetryScheduled' ELSE 'DeadLettered' END,
                available_at = CASE WHEN @is_transient AND attempts < max_attempts THEN now() + @retry_delay ELSE available_at END,
                locked_at = NULL, locked_by = NULL, lease_expires_at = NULL,
                last_error_code = @error_code, last_error_message = @error_message
            WHERE tenant_id = @tenant_id AND notification_id = @id
              AND status = 'Processing' AND locked_by = @worker_id
              AND attempts = @expected_attempt AND lease_expires_at >= now()
            RETURNING notification_id, tenant_id, status, attempts, max_attempts, last_error_code, created_at, sent_at
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId.Trim());
        command.Parameters.AddWithValue("id", notificationId);
        command.Parameters.AddWithValue("worker_id", workerId);
        command.Parameters.AddWithValue("expected_attempt", expectedAttempt);
        command.Parameters.AddWithValue("is_transient", result.IsTransient);
        command.Parameters.AddWithValue("retry_delay", retryDelay);
        command.Parameters.AddWithValue("error_code", (object?)result.ErrorCode ?? DBNull.Value);
        command.Parameters.AddWithValue("error_message", (object?)Truncate(result.ErrorMessage, 2000) ?? DBNull.Value);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
            throw new InvalidOperationException("Notification lease is no longer owned by this worker.");
        return ReadReceipt(reader);
    }

    public async ValueTask<EmailNotificationReceipt?> FindAsync(
        string tenantId, Guid notificationId, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT notification_id, tenant_id, status, attempts, max_attempts, last_error_code, created_at, sent_at
            FROM email_notification_jobs WHERE tenant_id = @tenant_id AND notification_id = @id
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("id", notificationId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadReceipt(reader) : null;
    }

    public async ValueTask<NotificationDeliveryHealth> GetHealthAsync(
        string tenantId,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            WITH in_app AS (
                SELECT count(*) FILTER (WHERE created_at >= now() - interval '24 hours')::integer AS generated,
                       count(*) FILTER (WHERE read_at IS NULL AND dismissed_at IS NULL)::integer AS unread,
                       count(*) FILTER (WHERE requires_action = true AND resolved_at IS NULL AND dismissed_at IS NULL)::integer AS action_required
                FROM user_notifications
                WHERE tenant_id = @tenant
            ), email AS (
                SELECT count(*) FILTER (WHERE status = 'Queued')::integer AS queued,
                       count(*) FILTER (WHERE status = 'Processing')::integer AS processing,
                       count(*) FILTER (WHERE status = 'RetryScheduled')::integer AS retry_scheduled,
                       count(*) FILTER (WHERE status = 'DeadLettered')::integer AS dead_lettered,
                       count(*) FILTER (WHERE status = 'Succeeded' AND sent_at >= now() - interval '24 hours')::integer AS delivered,
                       min(created_at) FILTER (WHERE status IN ('Queued', 'Processing', 'RetryScheduled')) AS oldest_pending,
                       max(sent_at) FILTER (WHERE status = 'Succeeded') AS last_delivered,
                       max(created_at) FILTER (WHERE status = 'DeadLettered') AS last_failed
                FROM email_notification_jobs
                WHERE tenant_id = @tenant
            ), last_failure AS (
                SELECT last_error_code
                FROM email_notification_jobs
                WHERE tenant_id = @tenant AND status = 'DeadLettered'
                ORDER BY created_at DESC
                LIMIT 1
            )
            SELECT in_app.generated, in_app.unread, in_app.action_required,
                   email.queued, email.processing, email.retry_scheduled, email.dead_lettered,
                   email.delivered, email.oldest_pending, email.last_delivered, email.last_failed,
                   last_failure.last_error_code
            FROM in_app CROSS JOIN email LEFT JOIN last_failure ON true
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
            return new(0, 0, 0, 0, 0, 0, 0, 0, null, null, null, null);
        return new(
            reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(2), reader.GetInt32(3),
            reader.GetInt32(4), reader.GetInt32(5), reader.GetInt32(6), reader.GetInt32(7),
            reader.IsDBNull(8) ? null : reader.GetFieldValue<DateTimeOffset>(8),
            reader.IsDBNull(9) ? null : reader.GetFieldValue<DateTimeOffset>(9),
            reader.IsDBNull(10) ? null : reader.GetFieldValue<DateTimeOffset>(10),
            reader.IsDBNull(11) ? null : reader.GetString(11));
    }

    private static void AddEnqueueParameters(NpgsqlCommand command, QueueEmailNotificationCommand value)
    {
        command.Parameters.AddWithValue("notification_id", value.NotificationId);
        command.Parameters.AddWithValue("tenant_id", value.TenantId);
        command.Parameters.AddWithValue("room_id", NpgsqlDbType.Uuid, (object?)value.RoomId ?? DBNull.Value);
        command.Parameters.AddWithValue("requested_by", value.RequestedByUserId);
        command.Parameters.AddWithValue("idempotency_key", NpgsqlDbType.Text, (object?)value.IdempotencyKey ?? DBNull.Value);
        command.Parameters.AddWithValue("correlation_id", NpgsqlDbType.Text, (object?)value.CorrelationId ?? DBNull.Value);
        command.Parameters.AddWithValue("to_json", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(value.To));
        command.Parameters.AddWithValue("cc_json", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(value.Cc));
        command.Parameters.AddWithValue("bcc_json", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(value.Bcc));
        command.Parameters.AddWithValue("subject", value.Subject.Trim());
        command.Parameters.AddWithValue("body", value.Body);
        command.Parameters.AddWithValue("body_format", value.BodyFormat.ToString());
        command.Parameters.AddWithValue("max_attempts", value.MaxAttempts);
        command.Parameters.AddWithValue("created_at", value.CreatedAt);
    }

    private static IReadOnlyList<string> ReadAddresses(string json) =>
        JsonSerializer.Deserialize<string[]>(json) ?? [];

    private static EmailNotificationReceipt ReadReceipt(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetString(1), Enum.Parse<EmailNotificationStatus>(reader.GetString(2), true),
        reader.GetInt32(3), reader.GetInt32(4), reader.IsDBNull(5) ? null : reader.GetString(5),
        reader.GetFieldValue<DateTimeOffset>(6), reader.IsDBNull(7) ? null : reader.GetFieldValue<DateTimeOffset>(7));

    private static string? Truncate(string? value, int length) =>
        value is null || value.Length <= length ? value : value[..length];

    private static void ValidateCompletion(string tenantId, string workerId, int expectedAttempt)
    {
        if (string.IsNullOrWhiteSpace(tenantId) || tenantId.Length > 200
            || string.IsNullOrWhiteSpace(workerId) || workerId.Length > 200
            || expectedAttempt < 1)
            throw new ArgumentException("Tenant, bounded worker ID, and a positive expected attempt are required.");
    }
}
