using System.Text.Json;
using Contentverse.Modules.Notifications;
using Npgsql;
using NpgsqlTypes;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlUserNotificationPublisher(NpgsqlDataSource dataSource) : IUserNotificationPublisher
{
    public async ValueTask PublishAsync(
        PublishUserNotificationCommand command,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await PublishAsync(connection, transaction, command, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    internal static async ValueTask PublishAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        PublishUserNotificationCommand value,
        CancellationToken cancellationToken)
    {
        Validate(value);
        var canonicalRecipientId = await ResolveCanonicalRecipientAsync(
            connection, transaction, value.TenantId.Trim(), value.RecipientUserId.Trim(), cancellationToken);
        var eventId = Guid.NewGuid();
        await using (var eventCommand = new NpgsqlCommand("""
            INSERT INTO notification_events (
                event_id, tenant_id, event_type, actor_user_id, entity_type,
                entity_id, payload_json, deduplication_key)
            VALUES (@event, @tenant, @type, @actor, @entity_type,
                    @entity_id, @payload, @dedupe)
            ON CONFLICT (tenant_id, deduplication_key) DO UPDATE
            SET deduplication_key = notification_events.deduplication_key
            RETURNING event_id
            """, connection, transaction))
        {
            eventCommand.Parameters.AddWithValue("event", eventId);
            eventCommand.Parameters.AddWithValue("tenant", value.TenantId.Trim());
            eventCommand.Parameters.AddWithValue("type", value.EventType.Trim());
            eventCommand.Parameters.AddWithValue("actor", NpgsqlDbType.Text,
                (object?)value.ActorUserId?.Trim() ?? DBNull.Value);
            eventCommand.Parameters.AddWithValue("entity_type", value.EntityType.Trim());
            eventCommand.Parameters.AddWithValue("entity_id", value.EntityId.Trim());
            eventCommand.Parameters.AddWithValue("payload", NpgsqlDbType.Jsonb,
                JsonSerializer.Serialize(value.Payload ?? new Dictionary<string, string>()));
            eventCommand.Parameters.AddWithValue("dedupe", value.DeduplicationKey.Trim());
            eventId = (Guid)(await eventCommand.ExecuteScalarAsync(cancellationToken) ?? eventId);
        }

        await using var notification = new NpgsqlCommand("""
            INSERT INTO user_notifications (
                notification_id, event_id, tenant_id, recipient_user_id,
                recipient_canonical_user_id, room_id,
                severity, title, message, action_url, requires_action)
            VALUES (@id, @event, @tenant, @recipient, @canonical_recipient, @room, @severity,
                    left(@title, 240), left(@message, 1000), @url, @requires_action)
            ON CONFLICT DO NOTHING
            """, connection, transaction);
        notification.Parameters.AddWithValue("id", Guid.NewGuid());
        notification.Parameters.AddWithValue("event", eventId);
        notification.Parameters.AddWithValue("tenant", value.TenantId.Trim());
        notification.Parameters.AddWithValue("recipient", value.RecipientUserId.Trim());
        notification.Parameters.AddWithValue("canonical_recipient", NpgsqlDbType.Uuid,
            (object?)canonicalRecipientId ?? DBNull.Value);
        notification.Parameters.AddWithValue("room", NpgsqlDbType.Uuid, (object?)value.RoomId ?? DBNull.Value);
        notification.Parameters.AddWithValue("severity", value.Severity.ToString());
        notification.Parameters.AddWithValue("title", value.Title.Trim());
        notification.Parameters.AddWithValue("message", value.Message.Trim());
        notification.Parameters.AddWithValue("url", value.ActionUrl.Trim());
        notification.Parameters.AddWithValue("requires_action", value.RequiresAction);
        await notification.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async ValueTask<Guid?> ResolveCanonicalRecipientAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        string recipientIdentifier,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            SELECT users.user_id
            FROM users
            LEFT JOIN external_user_identities identity
              ON identity.tenant_id = users.tenant_id
             AND identity.user_id = users.user_id
            WHERE users.tenant_id = @tenant
              AND (
                  users.user_id::text = @recipient
                  OR identity.provider_subject = @recipient
                  OR lower(users.email) = lower(@recipient)
              )
            ORDER BY CASE
                WHEN users.user_id::text = @recipient THEN 0
                WHEN identity.provider_subject = @recipient THEN 1
                ELSE 2
            END
            LIMIT 1
            """, connection, transaction);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("recipient", recipientIdentifier);
        return await command.ExecuteScalarAsync(cancellationToken) is Guid userId ? userId : null;
    }

    private static void Validate(PublishUserNotificationCommand value)
    {
        if (string.IsNullOrWhiteSpace(value.TenantId)
            || string.IsNullOrWhiteSpace(value.RecipientUserId)
            || string.IsNullOrWhiteSpace(value.EventType)
            || string.IsNullOrWhiteSpace(value.EntityType)
            || string.IsNullOrWhiteSpace(value.EntityId)
            || string.IsNullOrWhiteSpace(value.Title)
            || string.IsNullOrWhiteSpace(value.ActionUrl)
            || string.IsNullOrWhiteSpace(value.DeduplicationKey))
            throw new ArgumentException("A user notification is missing required routing information.");
        if (!value.ActionUrl.StartsWith('/') || value.ActionUrl.StartsWith("//", StringComparison.Ordinal))
            throw new ArgumentException("A user notification action must be an application-relative URL.");
    }
}
