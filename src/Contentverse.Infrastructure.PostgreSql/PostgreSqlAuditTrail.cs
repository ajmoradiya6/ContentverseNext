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

    public async ValueTask<IReadOnlyList<AuditEventRecord>> ListForDocumentAsync(
        string tenantId,
        Guid documentId,
        int limit,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT audit_event_id, user_id, action, entity_type, entity_id, succeeded,
                   failure_reason, metadata_json, occurred_at
            FROM audit_events
            WHERE tenant_id = @tenant_id
              AND (
                    (entity_type = 'Document' AND entity_id = @document_id)
                    OR metadata_json ->> 'documentId' = @document_id
                  )
            ORDER BY occurred_at DESC, audit_event_id DESC
            LIMIT @limit
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("document_id", documentId.ToString());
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

    public async ValueTask<IReadOnlyList<AuditEventRecord>> ListAfterAsync(
        string tenantId, DateTimeOffset occurredAfter, Guid auditEventIdAfter,
        IReadOnlyCollection<string> actions, int limit, CancellationToken cancellationToken = default)
    {
        if (actions.Count == 0) return [];
        const string sql = """
            SELECT audit_event_id, user_id, action, entity_type, entity_id, succeeded,
                   failure_reason, metadata_json, occurred_at
            FROM audit_events
            WHERE tenant_id = @tenant_id AND succeeded = true AND action = ANY(@actions)
              AND (occurred_at > @occurred_after OR (occurred_at = @occurred_after AND audit_event_id > @event_after))
            ORDER BY occurred_at, audit_event_id
            LIMIT @limit
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("occurred_after", occurredAfter);
        command.Parameters.AddWithValue("event_after", auditEventIdAfter);
        command.Parameters.AddWithValue("actions", actions.ToArray());
        command.Parameters.AddWithValue("limit", Math.Clamp(limit, 1, 500));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var events = new List<AuditEventRecord>();
        while (await reader.ReadAsync(cancellationToken))
        {
            var metadata = JsonSerializer.Deserialize<Dictionary<string, string>>(reader.GetString(7)) ?? [];
            events.Add(new(reader.GetGuid(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.GetString(2),
                reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetString(4), reader.GetBoolean(5),
                reader.IsDBNull(6) ? null : reader.GetString(6), metadata,
                reader.GetFieldValue<DateTimeOffset>(8)));
        }
        return events;
    }

    public async ValueTask<RepositoryPermissionAuditPage> ListRepositoryPermissionHistoryAsync(
        string tenantId, string? action, string? userId, DateTimeOffset? occurredFrom,
        DateTimeOffset? occurredTo, int skip, int take, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT event.audit_event_id, event.user_id,
                   COALESCE(NULLIF(account.display_name, ''), NULLIF(event.user_id, ''), 'System'),
                   event.action, event.entity_type, event.entity_id, event.succeeded,
                   event.failure_reason, event.metadata_json, event.occurred_at,
                   COUNT(*) OVER()::integer
            FROM audit_events event
            LEFT JOIN users account
              ON account.tenant_id = event.tenant_id
             AND account.user_id::text = event.user_id
            WHERE event.tenant_id = @tenant_id
              AND event.action = ANY(@permission_actions)
              AND (@action IS NULL OR event.action = @action)
              AND (@user_id IS NULL OR event.user_id = @user_id)
              AND (@occurred_from IS NULL OR event.occurred_at >= @occurred_from)
              AND (@occurred_to IS NULL OR event.occurred_at < @occurred_to)
            ORDER BY event.occurred_at DESC, event.audit_event_id DESC
            OFFSET @skip LIMIT @take
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("permission_actions", new[]
        {
            AuditAction.RepositoryRoleSaved, AuditAction.RepositoryGroupSaved,
            AuditAction.RepositoryAccessChanged, AuditAction.RepositoryAccessInherited,
            AuditAction.RepositoryPermissionReportExported, AuditAction.RepositoryAccessRequested,
            AuditAction.RepositoryAccessRequestDecided, AuditAction.RepositoryAccessGrantReviewed,
            AuditAction.RepositoryGovernancePolicySaved, AuditAction.RepositoryApprovalDelegationSaved,
            AuditAction.RepositoryApprovalDelegationInherited, AuditAction.RepositoryAccessCertificationCreated,
            AuditAction.RepositoryAccessCertificationItemDecided, AuditAction.RepositoryAccessCertificationReportExported,
            AuditAction.RepositoryAccessCertificationTemplateSaved, AuditAction.RepositoryAccessCertificationBulkAttested,
            AuditAction.RepositoryAccessCertificationCancelled, AuditAction.RepositoryAccessCertificationReviewersSaved,
            AuditAction.RepositoryAccessRiskScanned, AuditAction.RepositoryAccessRiskTriaged,
            AuditAction.RepositoryAccessRiskRemediated, AuditAction.RepositoryPermissionSimulated
        });
        command.Parameters.Add("action", NpgsqlDbType.Text).Value = (object?)NullIfWhiteSpace(action) ?? DBNull.Value;
        command.Parameters.Add("user_id", NpgsqlDbType.Text).Value = (object?)NullIfWhiteSpace(userId) ?? DBNull.Value;
        command.Parameters.Add("occurred_from", NpgsqlDbType.TimestampTz).Value = (object?)occurredFrom ?? DBNull.Value;
        command.Parameters.Add("occurred_to", NpgsqlDbType.TimestampTz).Value = (object?)occurredTo ?? DBNull.Value;
        var safeSkip = Math.Max(skip, 0);
        var safeTake = Math.Clamp(take, 1, 5000);
        command.Parameters.AddWithValue("skip", safeSkip);
        command.Parameters.AddWithValue("take", safeTake);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var events = new List<RepositoryPermissionAuditRecord>();
        var total = 0;
        while (await reader.ReadAsync(cancellationToken))
        {
            total = reader.GetInt32(10);
            var metadata = JsonSerializer.Deserialize<Dictionary<string, string>>(reader.GetString(8)) ?? [];
            events.Add(new(reader.GetGuid(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.GetString(2),
                reader.GetString(3), reader.GetString(4), reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.GetBoolean(6), reader.IsDBNull(7) ? null : reader.GetString(7), metadata,
                reader.GetFieldValue<DateTimeOffset>(9)));
        }
        return new(events, total, safeSkip, safeTake);
    }

    private static string? NullIfWhiteSpace(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
