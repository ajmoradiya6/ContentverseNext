using System.Text.Json;
using Contentverse.Modules.Audit;
using Npgsql;
using NpgsqlTypes;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlAuditTrail(NpgsqlDataSource dataSource) : IAuditTrail, IAuditTrailReader
{
    public async ValueTask AppendAsync(
        AuditEvent auditEvent,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            INSERT INTO audit_events (
                audit_event_id,
                tenant_id,
                user_id,
                action,
                entity_type,
                entity_id,
                succeeded,
                failure_reason,
                metadata_json,
                occurred_at
            )
            VALUES (
                @audit_event_id,
                @tenant_id,
                @user_id,
                @action,
                @entity_type,
                @entity_id,
                @succeeded,
                @failure_reason,
                @metadata_json,
                @occurred_at
            )
            """;

        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("audit_event_id", auditEvent.AuditEventId);
        command.Parameters.AddWithValue("tenant_id", auditEvent.TenantId);
        command.Parameters.AddWithValue("user_id", (object?)auditEvent.UserId ?? DBNull.Value);
        command.Parameters.AddWithValue("action", auditEvent.Action);
        command.Parameters.AddWithValue("entity_type", auditEvent.EntityType);
        command.Parameters.AddWithValue("entity_id", (object?)auditEvent.EntityId ?? DBNull.Value);
        command.Parameters.AddWithValue("succeeded", auditEvent.Succeeded);
        command.Parameters.AddWithValue("failure_reason", (object?)auditEvent.FailureReason ?? DBNull.Value);
        command.Parameters.AddWithValue(
            "metadata_json",
            NpgsqlDbType.Jsonb,
            JsonSerializer.Serialize(auditEvent.Metadata));
        command.Parameters.AddWithValue("occurred_at", auditEvent.OccurredAt);

        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async ValueTask<IReadOnlyList<AuditEventRecord>> ListAsync(
        string tenantId,
        int limit,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT audit_event_id, user_id, action, entity_type, entity_id, succeeded,
                   failure_reason, metadata_json, occurred_at
            FROM audit_events
            WHERE tenant_id = @tenant_id
            ORDER BY occurred_at DESC, audit_event_id DESC
            LIMIT @limit
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("limit", Math.Clamp(limit, 1, 500));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var events = new List<AuditEventRecord>();
        while (await reader.ReadAsync(cancellationToken))
        {
            var metadata = JsonSerializer.Deserialize<Dictionary<string, string>>(reader.GetString(7)) ?? [];
            events.Add(new AuditEventRecord(
                reader.GetGuid(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.GetString(2),
                reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetString(4), reader.GetBoolean(5),
                reader.IsDBNull(6) ? null : reader.GetString(6), metadata,
                reader.GetFieldValue<DateTimeOffset>(8)));
        }
        return events;
    }
}
