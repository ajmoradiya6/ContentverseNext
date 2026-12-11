using Contentverse.Modules.Configuration;
using Npgsql;
using NpgsqlTypes;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlSapDocumentLinkRepository(NpgsqlDataSource dataSource) : ISapDocumentLinkRepository
{
    private const string Projection = """
        SELECT link_request_id, tenant_id, connection_id, document_id, source_version_id,
               source_artifact_id, logical_object_type, sap_object_type, object_key, object_label,
               workflow_instance_id, status_snapshot, status, attachment_id, external_uri,
               attempt, maximum_attempts, error_code, error_message, created_by, created_at, updated_at, completed_at
        FROM sap_document_links
        """;

    public async ValueTask<SapDocumentLink> CreateAsync(CreateSapDocumentLinkCommand value, CancellationToken ct = default)
    {
        const string sql = """
            INSERT INTO sap_document_links (
                link_request_id, tenant_id, connection_id, document_id, source_version_id,
                source_artifact_id, logical_object_type, sap_object_type, object_key, object_label,
                workflow_instance_id, status_snapshot, maximum_attempts, created_by)
            SELECT @id, @tenant, connection_id, @document, @version, @artifact, @logical_type,
                   @sap_type, @object_key, @label, @workflow, @snapshot, @maximum, @created_by
            FROM integration_connections WHERE connection_id = @connection AND tenant_id = @tenant
              AND provider_code = 'sap' AND status = 'Active'
            ON CONFLICT (tenant_id, connection_id, document_id, source_version_id, sap_object_type, object_key)
            DO UPDATE SET updated_at = sap_document_links.updated_at RETURNING link_request_id
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("id", value.LinkRequestId);
        command.Parameters.AddWithValue("tenant", value.TenantId);
        command.Parameters.AddWithValue("connection", value.ConnectionId);
        command.Parameters.AddWithValue("document", value.DocumentId);
        command.Parameters.AddWithValue("version", value.SourceVersionId);
        command.Parameters.AddWithValue("artifact", value.SourceArtifactId);
        command.Parameters.AddWithValue("logical_type", value.LogicalObjectType);
        command.Parameters.AddWithValue("sap_type", value.SapObjectType);
        command.Parameters.AddWithValue("object_key", value.ObjectKey);
        command.Parameters.AddWithValue("label", NpgsqlDbType.Text, (object?)value.ObjectLabel ?? DBNull.Value);
        command.Parameters.AddWithValue("workflow", NpgsqlDbType.Uuid, (object?)value.WorkflowInstanceId ?? DBNull.Value);
        command.Parameters.AddWithValue("snapshot", value.StatusSnapshot);
        command.Parameters.AddWithValue("maximum", value.MaximumAttempts);
        command.Parameters.AddWithValue("created_by", value.CreatedBy);
        var id = (Guid?)await command.ExecuteScalarAsync(ct) ?? throw new InvalidOperationException("The active SAP connection is unavailable.");
        return (await FindAsync(value.TenantId, id, ct))!;
    }

    public async ValueTask<IReadOnlyList<SapDocumentLink>> ListForDocumentAsync(string tenantId, Guid documentId, CancellationToken ct = default)
    {
        await using var command = dataSource.CreateCommand(Projection + " WHERE tenant_id = @tenant AND document_id = @document ORDER BY created_at DESC");
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("document", documentId);
        var result = new List<SapDocumentLink>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) result.Add(Read(reader));
        return result;
    }

    public async ValueTask<SapDocumentLink?> ClaimDueAsync(string workerId, TimeSpan leaseDuration, DateTimeOffset now, CancellationToken ct = default)
    {
        const string sql = """
            WITH candidate AS (
                SELECT link_request_id FROM sap_document_links
                WHERE status IN ('Pending','Failed','Publishing') AND next_attempt_at <= @now
                  AND attempt < maximum_attempts
                  AND (status <> 'Publishing' OR lease_expires_at <= @now)
                  AND (lease_expires_at IS NULL OR lease_expires_at <= @now)
                ORDER BY next_attempt_at, created_at FOR UPDATE SKIP LOCKED LIMIT 1
            )
            UPDATE sap_document_links value SET status = 'Publishing', attempt = value.attempt + 1,
                lease_owner = @worker, lease_expires_at = @now + @lease, updated_at = now()
            FROM candidate WHERE value.link_request_id = candidate.link_request_id
            RETURNING value.link_request_id, value.tenant_id, value.connection_id, value.document_id,
                value.source_version_id, value.source_artifact_id, value.logical_object_type,
                value.sap_object_type, value.object_key, value.object_label, value.workflow_instance_id,
                value.status_snapshot, value.status, value.attachment_id, value.external_uri,
                value.attempt, value.maximum_attempts, value.error_code, value.error_message,
                value.created_by, value.created_at, value.updated_at, value.completed_at
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("worker", workerId);
        command.Parameters.AddWithValue("now", now);
        command.Parameters.AddWithValue("lease", leaseDuration);
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? Read(reader) : null;
    }

    public async ValueTask MarkPublishedAsync(string tenantId, Guid id, string workerId, int expectedAttempt,
        string attachmentId, string? externalUri, DateTimeOffset completedAt, CancellationToken ct = default)
    {
        await using var command = dataSource.CreateCommand("""
            UPDATE sap_document_links SET status = 'Published', attachment_id = @attachment,
                external_uri = @uri, completed_at = @completed, error_code = NULL, error_message = NULL,
                lease_owner = NULL, lease_expires_at = NULL, updated_at = now()
            WHERE tenant_id = @tenant AND link_request_id = @id
              AND status = 'Publishing' AND lease_owner = @worker
              AND attempt = @attempt AND lease_expires_at > now()
            """);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("worker", workerId);
        command.Parameters.AddWithValue("attempt", expectedAttempt);
        command.Parameters.AddWithValue("attachment", Trim(attachmentId, 500)!);
        command.Parameters.AddWithValue("uri", NpgsqlDbType.Text, (object?)Trim(externalUri, 2000) ?? DBNull.Value);
        command.Parameters.AddWithValue("completed", completedAt);
        if (await command.ExecuteNonQueryAsync(ct) != 1)
            throw new InvalidOperationException("The SAP publication lease was lost.");
    }

    public async ValueTask ScheduleRetryAsync(string tenantId, Guid id, string workerId, int expectedAttempt,
        string code, string message, DateTimeOffset next, bool terminal, CancellationToken ct = default)
    {
        await using var command = dataSource.CreateCommand("""
            UPDATE sap_document_links SET status = CASE WHEN @terminal THEN 'NeedsAttention' ELSE 'Failed' END,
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
        command.Parameters.AddWithValue("code", Trim(code, 120)!);
        command.Parameters.AddWithValue("message", Trim(message, 4000)!);
        command.Parameters.AddWithValue("next", next);
        command.Parameters.AddWithValue("terminal", terminal);
        if (await command.ExecuteNonQueryAsync(ct) != 1)
            throw new InvalidOperationException("The SAP publication lease was lost.");
    }

    private async ValueTask<SapDocumentLink?> FindAsync(string tenantId, Guid id, CancellationToken ct)
    {
        await using var command = dataSource.CreateCommand(Projection + " WHERE tenant_id = @tenant AND link_request_id = @id");
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("id", id);
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? Read(reader) : null;
    }

    private static SapDocumentLink Read(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetString(1), reader.GetGuid(2), reader.GetGuid(3), reader.GetGuid(4), reader.GetGuid(5),
        reader.GetString(6), reader.GetString(7), reader.GetString(8), reader.IsDBNull(9) ? null : reader.GetString(9),
        reader.IsDBNull(10) ? null : reader.GetGuid(10), reader.GetString(11), Enum.Parse<SapDocumentLinkStatus>(reader.GetString(12)),
        reader.IsDBNull(13) ? null : reader.GetString(13), reader.IsDBNull(14) ? null : reader.GetString(14),
        reader.GetInt32(15), reader.GetInt32(16), reader.IsDBNull(17) ? null : reader.GetString(17),
        reader.IsDBNull(18) ? null : reader.GetString(18), reader.GetString(19), reader.GetFieldValue<DateTimeOffset>(20),
        reader.GetFieldValue<DateTimeOffset>(21), reader.IsDBNull(22) ? null : reader.GetFieldValue<DateTimeOffset>(22));
    private static string? Trim(string? value, int maximum) => string.IsNullOrWhiteSpace(value) ? null : value.Trim()[..Math.Min(value.Trim().Length, maximum)];
}
