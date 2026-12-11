using System.Globalization;
using System.Text;
using Contentverse.Modules.Notifications;
using Npgsql;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlUserNotificationRepository(NpgsqlDataSource dataSource) : IUserNotificationRepository
{
    public async ValueTask<UserNotificationPage> ListAsync(
        string tenantId,
        string recipientUserId,
        int limit,
        string? cursor,
        CancellationToken cancellationToken = default)
        => await ListAsync(tenantId, recipientUserId, limit, cursor, UserNotificationView.All, cancellationToken);

    public async ValueTask<UserNotificationPage> ListAsync(
        string tenantId,
        string recipientUserId,
        int limit,
        string? cursor,
        UserNotificationView view,
        CancellationToken cancellationToken = default)
    {
        limit = Math.Clamp(limit, 1, 100);
        var boundary = DecodeCursor(cursor);
        const string sql = """
            WITH resolved_recipient AS (
                SELECT users.user_id, users.email
                FROM users
                WHERE users.tenant_id = @tenant
                  AND (
                      users.user_id::text = @recipient
                      OR lower(users.email) = lower(@recipient)
                      OR EXISTS (
                          SELECT 1 FROM external_user_identities identity
                          WHERE identity.tenant_id = users.tenant_id
                            AND identity.user_id = users.user_id
                            AND identity.provider_subject = @recipient)
                  )
                ORDER BY CASE WHEN users.user_id::text = @recipient THEN 0 ELSE 1 END
                LIMIT 1
            )
            SELECT n.notification_id, e.event_type, e.entity_type, e.entity_id,
                   n.room_id, n.severity, n.title, n.message, n.action_url,
                   n.requires_action, n.read_at, n.resolved_at, n.created_at
            FROM user_notifications n
            JOIN notification_events e ON e.event_id = n.event_id AND e.tenant_id = n.tenant_id
            WHERE n.tenant_id = @tenant
              AND (
                  n.recipient_user_id = @recipient
                  OR n.recipient_canonical_user_id = (SELECT user_id FROM resolved_recipient)
                  OR n.recipient_user_id = (SELECT user_id::text FROM resolved_recipient)
                  OR lower(n.recipient_user_id) = (SELECT lower(email) FROM resolved_recipient)
              )
              AND n.dismissed_at IS NULL
              AND (
                  @view = 'All'
                  OR (@view = 'Unread' AND n.read_at IS NULL)
                  OR (@view = 'ActionRequired' AND n.requires_action = true AND n.resolved_at IS NULL)
              )
              AND (@before_created IS NULL OR (n.created_at, n.notification_id) < (@before_created, @before_id))
            ORDER BY n.created_at DESC, n.notification_id DESC
            LIMIT @take
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("recipient", recipientUserId);
        command.Parameters.AddWithValue("view", view.ToString());
        command.Parameters.AddWithValue("before_created", NpgsqlTypes.NpgsqlDbType.TimestampTz, (object?)boundary?.CreatedAt ?? DBNull.Value);
        command.Parameters.AddWithValue("before_id", NpgsqlTypes.NpgsqlDbType.Uuid, (object?)boundary?.NotificationId ?? DBNull.Value);
        command.Parameters.AddWithValue("take", limit + 1);

        var values = new List<UserNotification>(limit + 1);
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                values.Add(new UserNotification(
                    reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                    reader.IsDBNull(4) ? null : reader.GetGuid(4),
                    Enum.Parse<UserNotificationSeverity>(reader.GetString(5), true),
                    reader.GetString(6), reader.GetString(7), reader.GetString(8), reader.GetBoolean(9),
                    reader.IsDBNull(10) ? null : reader.GetFieldValue<DateTimeOffset>(10),
                    reader.IsDBNull(11) ? null : reader.GetFieldValue<DateTimeOffset>(11),
                    reader.GetFieldValue<DateTimeOffset>(12)));
            }
        }

        string? nextCursor = null;
        if (values.Count > limit)
        {
            values.RemoveAt(values.Count - 1);
            var last = values[^1];
            nextCursor = EncodeCursor(last.CreatedAt, last.NotificationId);
        }
        var counts = await GetCountsAsync(tenantId, recipientUserId, cancellationToken);
        return new UserNotificationPage(values, counts.Total, counts.Unread, counts.ActionRequired, nextCursor);
    }

    public async ValueTask<int> GetUnreadCountAsync(
        string tenantId,
        string recipientUserId,
        CancellationToken cancellationToken = default)
    {
        return (await GetCountsAsync(tenantId, recipientUserId, cancellationToken)).Unread;
    }

    private async ValueTask<NotificationCounts> GetCountsAsync(
        string tenantId,
        string recipientUserId,
        CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand("""
            WITH resolved_recipient AS (
                SELECT users.user_id, users.email
                FROM users
                WHERE users.tenant_id = @tenant
                  AND (
                      users.user_id::text = @recipient
                      OR lower(users.email) = lower(@recipient)
                      OR EXISTS (
                          SELECT 1 FROM external_user_identities identity
                          WHERE identity.tenant_id = users.tenant_id
                            AND identity.user_id = users.user_id
                            AND identity.provider_subject = @recipient)
                  )
                LIMIT 1
            )
            SELECT count(*)::integer,
                   count(*) FILTER (WHERE read_at IS NULL)::integer,
                   count(*) FILTER (WHERE requires_action = true AND resolved_at IS NULL)::integer
            FROM user_notifications
            WHERE tenant_id = @tenant
              AND (
                  recipient_user_id = @recipient
                  OR recipient_canonical_user_id = (SELECT user_id FROM resolved_recipient)
                  OR recipient_user_id = (SELECT user_id::text FROM resolved_recipient)
                  OR lower(recipient_user_id) = (SELECT lower(email) FROM resolved_recipient)
              )
              AND dismissed_at IS NULL
            """);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("recipient", recipientUserId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken)
            ? new(reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(2))
            : new(0, 0, 0);
    }

    public ValueTask<bool> MarkReadAsync(string tenantId, string recipientUserId, Guid notificationId, CancellationToken cancellationToken = default) =>
        UpdateOneAsync("read_at = COALESCE(read_at, now())", tenantId, recipientUserId, notificationId, cancellationToken);

    public async ValueTask<int> MarkAllReadAsync(string tenantId, string recipientUserId, CancellationToken cancellationToken = default)
    {
        await using var command = dataSource.CreateCommand("""
            WITH resolved_recipient AS (
                SELECT users.user_id, users.email
                FROM users
                WHERE users.tenant_id = @tenant
                  AND (
                      users.user_id::text = @recipient
                      OR lower(users.email) = lower(@recipient)
                      OR EXISTS (
                          SELECT 1 FROM external_user_identities identity
                          WHERE identity.tenant_id = users.tenant_id
                            AND identity.user_id = users.user_id
                            AND identity.provider_subject = @recipient)
                  )
                LIMIT 1
            )
            UPDATE user_notifications SET read_at = now()
            WHERE tenant_id = @tenant
              AND (
                  recipient_user_id = @recipient
                  OR recipient_canonical_user_id = (SELECT user_id FROM resolved_recipient)
                  OR recipient_user_id = (SELECT user_id::text FROM resolved_recipient)
                  OR lower(recipient_user_id) = (SELECT lower(email) FROM resolved_recipient)
              )
              AND read_at IS NULL AND dismissed_at IS NULL
            """);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("recipient", recipientUserId);
        return await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async ValueTask<int> DismissReadAsync(string tenantId, string recipientUserId, CancellationToken cancellationToken = default)
    {
        await using var command = dataSource.CreateCommand("""
            WITH resolved_recipient AS (
                SELECT users.user_id, users.email
                FROM users
                WHERE users.tenant_id = @tenant
                  AND (
                      users.user_id::text = @recipient
                      OR lower(users.email) = lower(@recipient)
                      OR EXISTS (
                          SELECT 1 FROM external_user_identities identity
                          WHERE identity.tenant_id = users.tenant_id
                            AND identity.user_id = users.user_id
                            AND identity.provider_subject = @recipient)
                  )
                LIMIT 1
            )
            UPDATE user_notifications SET dismissed_at = COALESCE(dismissed_at, now())
            WHERE tenant_id = @tenant
              AND (
                  recipient_user_id = @recipient
                  OR recipient_canonical_user_id = (SELECT user_id FROM resolved_recipient)
                  OR recipient_user_id = (SELECT user_id::text FROM resolved_recipient)
                  OR lower(recipient_user_id) = (SELECT lower(email) FROM resolved_recipient)
              )
              AND read_at IS NOT NULL AND dismissed_at IS NULL
            """);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("recipient", recipientUserId);
        return await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public ValueTask<bool> DismissAsync(string tenantId, string recipientUserId, Guid notificationId, CancellationToken cancellationToken = default) =>
        UpdateOneAsync("dismissed_at = COALESCE(dismissed_at, now()), read_at = COALESCE(read_at, now())", tenantId, recipientUserId, notificationId, cancellationToken);

    public async ValueTask<int> ResolveEntityAsync(
        string tenantId,
        string entityType,
        string entityId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
        ArgumentException.ThrowIfNullOrWhiteSpace(entityType);
        ArgumentException.ThrowIfNullOrWhiteSpace(entityId);
        await using var command = dataSource.CreateCommand("""
            UPDATE user_notifications notification
            SET resolved_at = COALESCE(notification.resolved_at, now()),
                read_at = COALESCE(notification.read_at, now())
            FROM notification_events event
            WHERE event.event_id = notification.event_id
              AND event.tenant_id = notification.tenant_id
              AND notification.tenant_id = @tenant
              AND event.entity_type = @entity_type
              AND event.entity_id = @entity_id
              AND notification.requires_action = true
              AND notification.resolved_at IS NULL
              AND notification.dismissed_at IS NULL
            """);
        command.Parameters.AddWithValue("tenant", tenantId.Trim());
        command.Parameters.AddWithValue("entity_type", entityType.Trim());
        command.Parameters.AddWithValue("entity_id", entityId.Trim());
        return await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async ValueTask<int> PurgeExpiredAsync(
        DateTimeOffset dismissedBefore,
        DateTimeOffset resolvedBefore,
        int limit,
        CancellationToken cancellationToken = default)
    {
        limit = Math.Clamp(limit, 1, 10_000);
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using var notifications = new NpgsqlCommand("""
            WITH expired AS (
                SELECT notification_id
                FROM user_notifications
                WHERE (dismissed_at IS NOT NULL AND dismissed_at < @dismissed_before)
                   OR (resolved_at IS NOT NULL AND resolved_at < @resolved_before)
                ORDER BY COALESCE(dismissed_at, resolved_at), notification_id
                LIMIT @take
                FOR UPDATE SKIP LOCKED
            )
            DELETE FROM user_notifications notification
            USING expired
            WHERE notification.notification_id = expired.notification_id
            """, connection, transaction);
        notifications.Parameters.AddWithValue("dismissed_before", dismissedBefore);
        notifications.Parameters.AddWithValue("resolved_before", resolvedBefore);
        notifications.Parameters.AddWithValue("take", limit);
        var removed = await notifications.ExecuteNonQueryAsync(cancellationToken);

        await using var events = new NpgsqlCommand("""
            WITH orphaned AS (
                SELECT event.event_id
                FROM notification_events event
                WHERE NOT EXISTS (
                    SELECT 1 FROM user_notifications notification
                    WHERE notification.event_id = event.event_id)
                ORDER BY event.occurred_at, event.event_id
                LIMIT @take
            )
            DELETE FROM notification_events event
            USING orphaned
            WHERE event.event_id = orphaned.event_id
            """, connection, transaction);
        events.Parameters.AddWithValue("take", limit);
        await events.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return removed;
    }

    private async ValueTask<bool> UpdateOneAsync(
        string assignment,
        string tenantId,
        string recipientUserId,
        Guid notificationId,
        CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand($"""
            WITH resolved_recipient AS (
                SELECT users.user_id, users.email
                FROM users
                WHERE users.tenant_id = @tenant
                  AND (
                      users.user_id::text = @recipient
                      OR lower(users.email) = lower(@recipient)
                      OR EXISTS (
                          SELECT 1 FROM external_user_identities identity
                          WHERE identity.tenant_id = users.tenant_id
                            AND identity.user_id = users.user_id
                            AND identity.provider_subject = @recipient)
                  )
                LIMIT 1
            )
            UPDATE user_notifications SET {assignment}
            WHERE tenant_id = @tenant
              AND (
                  recipient_user_id = @recipient
                  OR recipient_canonical_user_id = (SELECT user_id FROM resolved_recipient)
                  OR recipient_user_id = (SELECT user_id::text FROM resolved_recipient)
                  OR lower(recipient_user_id) = (SELECT lower(email) FROM resolved_recipient)
              )
              AND notification_id = @id
            """);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("recipient", recipientUserId);
        command.Parameters.AddWithValue("id", notificationId);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    private static string EncodeCursor(DateTimeOffset createdAt, Guid notificationId) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes($"{createdAt:O}|{notificationId:D}"));

    private static CursorBoundary? DecodeCursor(string? cursor)
    {
        if (string.IsNullOrWhiteSpace(cursor)) return null;
        try
        {
            var parts = Encoding.UTF8.GetString(Convert.FromBase64String(cursor)).Split('|');
            if (parts.Length != 2
                || !DateTimeOffset.TryParseExact(parts[0], "O", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var createdAt)
                || !Guid.TryParse(parts[1], out var notificationId))
                throw new FormatException();
            return new(createdAt, notificationId);
        }
        catch (FormatException)
        {
            throw new ArgumentException("The notification cursor is invalid.");
        }
    }

    private sealed record CursorBoundary(DateTimeOffset CreatedAt, Guid NotificationId);
    private sealed record NotificationCounts(int Total, int Unread, int ActionRequired);
}
