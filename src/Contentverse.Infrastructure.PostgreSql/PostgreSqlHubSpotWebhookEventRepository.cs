using Contentverse.Modules.Configuration;
using Npgsql;
using NpgsqlTypes;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlHubSpotWebhookEventRepository(NpgsqlDataSource dataSource) : IHubSpotWebhookEventRepository
{
    public async ValueTask<bool> EnqueueAsync(CreateHubSpotWebhookEventCommand value, CancellationToken ct = default)
    {
        await using var command = dataSource.CreateCommand("""
            INSERT INTO hubspot_webhook_events (
                webhook_event_id, tenant_id, connection_id, external_event_id, subscription_type,
                record_type, record_id, property_name, property_value, occurred_at, payload_json,
                maximum_attempts)
            VALUES (@id, @tenant, @connection, @external, @subscription, @record_type,
                @record_id, @property_name, @property_value, @occurred, @payload, @maximum)
            ON CONFLICT (connection_id, external_event_id) DO NOTHING
            """);
        command.Parameters.AddWithValue("id", value.WebhookEventId);
        command.Parameters.AddWithValue("tenant", value.TenantId);
        command.Parameters.AddWithValue("connection", value.ConnectionId);
        command.Parameters.AddWithValue("external", value.ExternalEventId);
        command.Parameters.AddWithValue("subscription", value.SubscriptionType);
        command.Parameters.AddWithValue("record_type", value.RecordType);
        command.Parameters.AddWithValue("record_id", value.RecordId);
        command.Parameters.AddWithValue("property_name", NpgsqlDbType.Text, (object?)value.PropertyName ?? DBNull.Value);
        command.Parameters.AddWithValue("property_value", NpgsqlDbType.Text, (object?)value.PropertyValue ?? DBNull.Value);
        command.Parameters.AddWithValue("occurred", value.OccurredAt);
        command.Parameters.AddWithValue("payload", NpgsqlDbType.Jsonb, value.PayloadJson);
        command.Parameters.AddWithValue("maximum", value.MaximumAttempts);
        return await command.ExecuteNonQueryAsync(ct) == 1;
    }

    public async ValueTask<HubSpotWebhookEvent?> ClaimDueAsync(string workerId, TimeSpan leaseDuration,
        DateTimeOffset now, CancellationToken ct = default)
    {
        await using var command = dataSource.CreateCommand("""
            WITH candidate AS (
                SELECT webhook_event_id FROM hubspot_webhook_events
                WHERE status IN ('Pending','Failed','Processing') AND next_attempt_at <= @now
                  AND attempt < maximum_attempts
                  AND (status <> 'Processing' OR lease_expires_at <= @now)
                  AND (lease_expires_at IS NULL OR lease_expires_at <= @now)
                ORDER BY next_attempt_at, occurred_at FOR UPDATE SKIP LOCKED LIMIT 1
            )
            UPDATE hubspot_webhook_events value SET status = 'Processing', attempt = value.attempt + 1,
                lease_owner = @worker, lease_expires_at = @now + @lease, updated_at = now()
            FROM candidate WHERE value.webhook_event_id = candidate.webhook_event_id
            RETURNING value.webhook_event_id, value.tenant_id, value.connection_id, value.external_event_id,
                value.subscription_type, value.record_type, value.record_id, value.property_name,
                value.property_value, value.occurred_at, value.status, value.attempt, value.maximum_attempts,
                value.error_code, value.error_message, value.created_at, value.updated_at, value.completed_at
            """);
        command.Parameters.AddWithValue("worker", workerId);
        command.Parameters.AddWithValue("now", now);
        command.Parameters.AddWithValue("lease", leaseDuration);
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? Read(reader) : null;
    }

    public async ValueTask MarkCompletedAsync(string tenantId, Guid id, string workerId, int expectedAttempt,
        DateTimeOffset completedAt, CancellationToken ct = default)
    {
        await using var command = dataSource.CreateCommand("""
            UPDATE hubspot_webhook_events SET status = 'Completed', completed_at = @completed,
                lease_owner = NULL, lease_expires_at = NULL, error_code = NULL, error_message = NULL,
                updated_at = now()
            WHERE tenant_id = @tenant AND webhook_event_id = @id
              AND status = 'Processing' AND lease_owner = @worker
              AND attempt = @attempt AND lease_expires_at > now()
            """);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("worker", workerId);
        command.Parameters.AddWithValue("attempt", expectedAttempt);
        command.Parameters.AddWithValue("completed", completedAt);
        if (await command.ExecuteNonQueryAsync(ct) != 1)
            throw new InvalidOperationException("The HubSpot webhook processing lease was lost.");
    }

    public async ValueTask ScheduleRetryAsync(string tenantId, Guid id, string workerId, int expectedAttempt,
        string code, string message, DateTimeOffset next, bool terminal, CancellationToken ct = default)
    {
        await using var command = dataSource.CreateCommand("""
            UPDATE hubspot_webhook_events SET status = CASE WHEN @terminal THEN 'NeedsAttention' ELSE 'Failed' END,
                error_code = @code, error_message = @message, next_attempt_at = @next,
                lease_owner = NULL, lease_expires_at = NULL, updated_at = now()
            WHERE tenant_id = @tenant AND webhook_event_id = @id
              AND status = 'Processing' AND lease_owner = @worker
              AND attempt = @attempt AND lease_expires_at > now()
            """);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("worker", workerId);
        command.Parameters.AddWithValue("attempt", expectedAttempt);
        command.Parameters.AddWithValue("code", Trim(code, 120));
        command.Parameters.AddWithValue("message", Trim(message, 4000));
        command.Parameters.AddWithValue("next", next);
        command.Parameters.AddWithValue("terminal", terminal);
        if (await command.ExecuteNonQueryAsync(ct) != 1)
            throw new InvalidOperationException("The HubSpot webhook processing lease was lost.");
    }

    private static HubSpotWebhookEvent Read(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetString(1), reader.GetGuid(2), reader.GetString(3), reader.GetString(4),
        reader.GetString(5), reader.GetString(6), reader.IsDBNull(7) ? null : reader.GetString(7),
        reader.IsDBNull(8) ? null : reader.GetString(8), reader.GetFieldValue<DateTimeOffset>(9),
        Enum.Parse<HubSpotWebhookEventStatus>(reader.GetString(10)), reader.GetInt32(11), reader.GetInt32(12),
        reader.IsDBNull(13) ? null : reader.GetString(13), reader.IsDBNull(14) ? null : reader.GetString(14),
        reader.GetFieldValue<DateTimeOffset>(15), reader.GetFieldValue<DateTimeOffset>(16),
        reader.IsDBNull(17) ? null : reader.GetFieldValue<DateTimeOffset>(17));

    private static string Trim(string value, int maximum) => value.Trim()[..Math.Min(value.Trim().Length, maximum)];
}
