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
        const string sql = """
            UPDATE email_notification_jobs
            SET status = 'Processing', attempts = attempts + 1, locked_at = now(), locked_by = @worker_id
            WHERE notification_id = (
                SELECT notification_id FROM email_notification_jobs
                WHERE ((status IN ('Queued', 'RetryScheduled') AND available_at <= now())
                    OR (status = 'Processing' AND locked_at < now() - @lease_duration))
                ORDER BY available_at, created_at
                FOR UPDATE SKIP LOCKED LIMIT 1)
            RETURNING notification_id, tenant_id, room_id, requested_by_user_id, correlation_id,
                      to_addresses_json::text, cc_addresses_json::text, bcc_addresses_json::text,
                      subject, body, body_format, status, attempts, max_attempts, created_at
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
            reader.GetFieldValue<DateTimeOffset>(14));
    }

    public async ValueTask MarkSucceededAsync(Guid notificationId, string workerId, CancellationToken cancellationToken = default)
    {
        const string sql = """
            UPDATE email_notification_jobs SET status = 'Succeeded', sent_at = now(), locked_at = NULL,
                locked_by = NULL, last_error_code = NULL, last_error_message = NULL
            WHERE notification_id = @id AND status = 'Processing' AND locked_by = @worker_id
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("id", notificationId);
        command.Parameters.AddWithValue("worker_id", workerId);
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new InvalidOperationException("Notification lease is no longer owned by this worker.");
    }

    public async ValueTask<EmailNotificationReceipt> MarkFailedAsync(
        Guid notificationId, string workerId, EmailDeliveryResult result, TimeSpan retryDelay,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            UPDATE email_notification_jobs
            SET status = CASE WHEN @is_transient AND attempts < max_attempts THEN 'RetryScheduled' ELSE 'DeadLettered' END,
                available_at = CASE WHEN @is_transient AND attempts < max_attempts THEN now() + @retry_delay ELSE available_at END,
                locked_at = NULL, locked_by = NULL, last_error_code = @error_code, last_error_message = @error_message
            WHERE notification_id = @id AND status = 'Processing' AND locked_by = @worker_id
            RETURNING notification_id, tenant_id, status, attempts, max_attempts, last_error_code, created_at, sent_at
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("id", notificationId);
        command.Parameters.AddWithValue("worker_id", workerId);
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
}
