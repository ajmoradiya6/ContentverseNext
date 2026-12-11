using Contentverse.Modules.Configuration;
using Npgsql;
using NpgsqlTypes;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlHubSpotDocumentLinkRepository(NpgsqlDataSource dataSource) : IHubSpotDocumentLinkRepository
{
    private const string Projection = """
        SELECT link_request_id, tenant_id, connection_id, document_id, source_version_id,
               record_type, record_id, record_name, workflow_instance_id, status_snapshot,
               status, note_id, document_uri, attempt, maximum_attempts, error_code,
               error_message, created_by, created_at, updated_at, completed_at
        FROM hubspot_document_links
        """;

    public async ValueTask<HubSpotDocumentLink> CreateAsync(CreateHubSpotDocumentLinkCommand value, CancellationToken ct = default)
    {
        const string sql = """
            INSERT INTO hubspot_document_links (
                link_request_id, tenant_id, connection_id, document_id, source_version_id,
                record_type, record_id, record_name, workflow_instance_id, status_snapshot,
                maximum_attempts, created_by)
            SELECT @id, @tenant, connection_id, @document, @version, @record_type, @record_id,
                   @record_name, @workflow, @snapshot, @maximum, @created_by
            FROM integration_connections
            WHERE connection_id = @connection AND tenant_id = @tenant
              AND provider_code = 'hubspot' AND status = 'Active'
            ON CONFLICT (tenant_id, connection_id, document_id, source_version_id, record_type, record_id)
            DO UPDATE SET updated_at = hubspot_document_links.updated_at
            RETURNING link_request_id
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("id", value.LinkRequestId);
        command.Parameters.AddWithValue("tenant", value.TenantId);
        command.Parameters.AddWithValue("connection", value.ConnectionId);
        command.Parameters.AddWithValue("document", value.DocumentId);
        command.Parameters.AddWithValue("version", value.SourceVersionId);
        command.Parameters.AddWithValue("record_type", value.RecordType);
        command.Parameters.AddWithValue("record_id", value.RecordId);
        command.Parameters.AddWithValue("record_name", NpgsqlDbType.Text, (object?)value.RecordName ?? DBNull.Value);
        command.Parameters.AddWithValue("workflow", NpgsqlDbType.Uuid, (object?)value.WorkflowInstanceId ?? DBNull.Value);
        command.Parameters.AddWithValue("snapshot", value.StatusSnapshot);
        command.Parameters.AddWithValue("maximum", value.MaximumAttempts);
        command.Parameters.AddWithValue("created_by", value.CreatedBy);
        var id = (Guid?)await command.ExecuteScalarAsync(ct)
            ?? throw new InvalidOperationException("The active HubSpot connection is unavailable.");
        return (await FindAsync(value.TenantId, id, ct))!;
    }

    public async ValueTask<IReadOnlyList<HubSpotDocumentLink>> ListForDocumentAsync(
        string tenantId, Guid documentId, CancellationToken ct = default)
    {
        await using var command = dataSource.CreateCommand(Projection +
            " WHERE tenant_id = @tenant AND document_id = @document ORDER BY created_at DESC");
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("document", documentId);
        var result = new List<HubSpotDocumentLink>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) result.Add(Read(reader));
        return result;
    }

    public async ValueTask<IReadOnlyList<HubSpotDocumentLink>> ListForRecordAsync(
        string tenantId, Guid connectionId, string recordType, string recordId, CancellationToken ct = default)
    {
        await using var command = dataSource.CreateCommand(Projection +
            " WHERE tenant_id = @tenant AND connection_id = @connection AND record_type = @record_type" +
            " AND record_id = @record_id AND status = 'Published' ORDER BY created_at DESC");
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("connection", connectionId);
        command.Parameters.AddWithValue("record_type", recordType);
        command.Parameters.AddWithValue("record_id", recordId);
        var result = new List<HubSpotDocumentLink>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) result.Add(Read(reader));
        return result;
    }

    public async ValueTask<HubSpotDocumentLink?> ClaimDueAsync(
        string workerId, TimeSpan leaseDuration, DateTimeOffset now, CancellationToken ct = default)
    {
        const string sql = """
            WITH candidate AS (
                SELECT link_request_id FROM hubspot_document_links
                WHERE status IN ('Pending','Failed','Publishing') AND next_attempt_at <= @now
                  AND attempt < maximum_attempts
                  AND (status <> 'Publishing' OR lease_expires_at <= @now)
                  AND (lease_expires_at IS NULL OR lease_expires_at <= @now)
                ORDER BY next_attempt_at, created_at FOR UPDATE SKIP LOCKED LIMIT 1
            )
            UPDATE hubspot_document_links value SET status = 'Publishing', attempt = value.attempt + 1,
                lease_owner = @worker, lease_expires_at = @now + @lease, updated_at = now()
            FROM candidate WHERE value.link_request_id = candidate.link_request_id
            RETURNING value.link_request_id, value.tenant_id, value.connection_id, value.document_id,
                value.source_version_id, value.record_type, value.record_id, value.record_name,
                value.workflow_instance_id, value.status_snapshot, value.status, value.note_id,
                value.document_uri, value.attempt, value.maximum_attempts, value.error_code,
                value.error_message, value.created_by, value.created_at, value.updated_at, value.completed_at
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("worker", workerId);
        command.Parameters.AddWithValue("now", now);
        command.Parameters.AddWithValue("lease", leaseDuration);
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? Read(reader) : null;
    }

    public async ValueTask<HubSpotDocumentLink?> ClaimStatusSyncDueAsync(
        string workerId, TimeSpan leaseDuration, DateTimeOffset now, CancellationToken ct = default)
    {
        const string sql = """
            WITH candidate AS (
                SELECT link_request_id FROM hubspot_document_links
                WHERE status = 'Published' AND next_status_sync_at <= @now
                  AND (lease_expires_at IS NULL OR lease_expires_at <= @now)
                ORDER BY next_status_sync_at, updated_at FOR UPDATE SKIP LOCKED LIMIT 1
            )
            UPDATE hubspot_document_links value SET lease_owner = @worker,
                lease_expires_at = @now + @lease, updated_at = now()
            FROM candidate WHERE value.link_request_id = candidate.link_request_id
            RETURNING value.link_request_id, value.tenant_id, value.connection_id, value.document_id,
                value.source_version_id, value.record_type, value.record_id, value.record_name,
                value.workflow_instance_id, value.status_snapshot, value.status, value.note_id,
                value.document_uri, value.attempt, value.maximum_attempts, value.error_code,
                value.error_message, value.created_by, value.created_at, value.updated_at, value.completed_at
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("worker", workerId);
        command.Parameters.AddWithValue("now", now);
        command.Parameters.AddWithValue("lease", leaseDuration);
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? Read(reader) : null;
    }

    public async ValueTask MarkNoteCreatedAsync(string tenantId, Guid id, string workerId,
        int expectedAttempt, string noteId, CancellationToken ct = default)
    {
        await using var command = dataSource.CreateCommand("""
            UPDATE hubspot_document_links SET note_id = COALESCE(note_id, @note), updated_at = now()
            WHERE tenant_id = @tenant AND link_request_id = @id
              AND status = 'Publishing' AND lease_owner = @worker
              AND attempt = @attempt AND lease_expires_at > now()
            """);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("worker", workerId);
        command.Parameters.AddWithValue("attempt", expectedAttempt);
        command.Parameters.AddWithValue("note", noteId);
        if (await command.ExecuteNonQueryAsync(ct) != 1)
            throw new InvalidOperationException("The HubSpot publication lease was lost.");
    }

    public async ValueTask MarkPublishedAsync(string tenantId, Guid id, string workerId,
        int expectedAttempt, string noteId, string documentUri, string statusSnapshot,
        DateTimeOffset nextSyncAt, DateTimeOffset completedAt, CancellationToken ct = default)
    {
        await using var command = dataSource.CreateCommand("""
            UPDATE hubspot_document_links SET status = 'Published', note_id = @note,
                document_uri = @uri, status_snapshot = @snapshot,
                next_status_sync_at = @next, completed_at = @completed, error_code = NULL,
                error_message = NULL, lease_owner = NULL, lease_expires_at = NULL, updated_at = now()
            WHERE tenant_id = @tenant AND link_request_id = @id
              AND status = 'Publishing' AND lease_owner = @worker
              AND attempt = @attempt AND lease_expires_at > now()
            """);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("worker", workerId);
        command.Parameters.AddWithValue("attempt", expectedAttempt);
        command.Parameters.AddWithValue("note", noteId);
        command.Parameters.AddWithValue("uri", documentUri);
        command.Parameters.AddWithValue("snapshot", Trim(statusSnapshot, 120));
        command.Parameters.AddWithValue("next", nextSyncAt);
        command.Parameters.AddWithValue("completed", completedAt);
        if (await command.ExecuteNonQueryAsync(ct) != 1)
            throw new InvalidOperationException("The HubSpot publication lease was lost.");
    }

    public async ValueTask MarkStatusSynchronizedAsync(string tenantId, Guid id, string workerId,
        string snapshot, DateTimeOffset nextSyncAt, CancellationToken ct = default)
    {
        await using var command = dataSource.CreateCommand("""
            UPDATE hubspot_document_links SET status_snapshot = @snapshot,
                next_status_sync_at = @next, lease_owner = NULL, lease_expires_at = NULL,
                error_code = NULL, error_message = NULL, updated_at = now()
            WHERE tenant_id = @tenant AND link_request_id = @id AND status = 'Published'
              AND lease_owner = @worker AND lease_expires_at > now()
            """);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("worker", workerId);
        command.Parameters.AddWithValue("snapshot", Trim(snapshot, 120));
        command.Parameters.AddWithValue("next", nextSyncAt);
        if (await command.ExecuteNonQueryAsync(ct) != 1)
            throw new InvalidOperationException("The HubSpot status-synchronization lease was lost.");
    }

    public async ValueTask ScheduleStatusSyncRetryAsync(string tenantId, Guid id, string workerId,
        DateTimeOffset nextSyncAt, CancellationToken ct = default)
    {
        await using var command = dataSource.CreateCommand("""
            UPDATE hubspot_document_links SET next_status_sync_at = @next,
                lease_owner = NULL, lease_expires_at = NULL, updated_at = now()
            WHERE tenant_id = @tenant AND link_request_id = @id AND status = 'Published'
              AND lease_owner = @worker AND lease_expires_at > now()
            """);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("worker", workerId);
        command.Parameters.AddWithValue("next", nextSyncAt);
        if (await command.ExecuteNonQueryAsync(ct) != 1)
            throw new InvalidOperationException("The HubSpot status-synchronization lease was lost.");
    }

    public async ValueTask ScheduleRetryAsync(string tenantId, Guid id, string workerId,
        int expectedAttempt, string code, string message, DateTimeOffset next, bool terminal,
        CancellationToken ct = default)
    {
        await using var command = dataSource.CreateCommand("""
            UPDATE hubspot_document_links SET status = CASE WHEN @terminal THEN 'NeedsAttention' ELSE 'Failed' END,
                error_code = @code, error_message = @message, next_attempt_at = @next,
                lease_owner = NULL, lease_expires_at = NULL, updated_at = now()
            WHERE tenant_id = @tenant AND link_request_id = @id
              AND status = 'Publishing' AND lease_owner = @worker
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
            throw new InvalidOperationException("The HubSpot publication lease was lost.");
    }

    private async ValueTask<HubSpotDocumentLink?> FindAsync(string tenantId, Guid id, CancellationToken ct)
    {
        await using var command = dataSource.CreateCommand(Projection +
            " WHERE tenant_id = @tenant AND link_request_id = @id");
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("id", id);
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? Read(reader) : null;
    }

    private static HubSpotDocumentLink Read(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetString(1), reader.GetGuid(2), reader.GetGuid(3), reader.GetGuid(4),
        reader.GetString(5), reader.GetString(6), reader.IsDBNull(7) ? null : reader.GetString(7),
        reader.IsDBNull(8) ? null : reader.GetGuid(8), reader.GetString(9),
        Enum.Parse<HubSpotDocumentLinkStatus>(reader.GetString(10)), reader.IsDBNull(11) ? null : reader.GetString(11),
        reader.IsDBNull(12) ? null : reader.GetString(12), reader.GetInt32(13), reader.GetInt32(14),
        reader.IsDBNull(15) ? null : reader.GetString(15), reader.IsDBNull(16) ? null : reader.GetString(16),
        reader.GetString(17), reader.GetFieldValue<DateTimeOffset>(18), reader.GetFieldValue<DateTimeOffset>(19),
        reader.IsDBNull(20) ? null : reader.GetFieldValue<DateTimeOffset>(20));

    private static string Trim(string value, int maximum) => value.Trim()[..Math.Min(value.Trim().Length, maximum)];
}
