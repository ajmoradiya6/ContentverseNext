using Contentverse.Modules.Repository;
using Npgsql;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlDocumentCollaborationRepository(NpgsqlDataSource dataSource)
    : IDocumentCollaborationRepository
{
    private const string LeaseColumns =
        " lease_id, document_id, session_id, holder_user_id, holder_display_name, " +
        "base_document_version_id, workflow_instance_id, workflow_work_item_id, " +
        "acquired_at, last_heartbeat_at, expires_at ";

    public async ValueTask<bool> UpsertViewerSessionAsync(
        string tenantId, Guid documentId, Guid sessionId, string userId, string displayName,
        DateTimeOffset at, DateTimeOffset expiresAt, CancellationToken cancellationToken = default)
    {
        const string sql = """
            INSERT INTO document_view_sessions (
                tenant_id, document_id, session_id, user_id, display_name,
                opened_at, last_heartbeat_at, expires_at)
            VALUES (@tenant_id, @document_id, @session_id, @user_id, @display_name,
                @at, @at, @expires_at)
            ON CONFLICT (tenant_id, document_id, session_id) DO UPDATE
            SET display_name = EXCLUDED.display_name,
                last_heartbeat_at = EXCLUDED.last_heartbeat_at,
                expires_at = EXCLUDED.expires_at
            WHERE document_view_sessions.user_id = EXCLUDED.user_id
            RETURNING session_id
            """;
        await using var command = dataSource.CreateCommand(sql);
        AddSessionParameters(command, tenantId, documentId, sessionId, userId);
        command.Parameters.AddWithValue("display_name", displayName);
        command.Parameters.AddWithValue("at", at);
        command.Parameters.AddWithValue("expires_at", expiresAt);
        return await command.ExecuteScalarAsync(cancellationToken) is Guid;
    }

    public async ValueTask<bool> ReleaseViewerSessionAsync(
        string tenantId, Guid documentId, Guid sessionId, string userId,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            DELETE FROM document_view_sessions
            WHERE tenant_id = @tenant_id AND document_id = @document_id
              AND session_id = @session_id AND user_id = @user_id
            """;
        await using var command = dataSource.CreateCommand(sql);
        AddSessionParameters(command, tenantId, documentId, sessionId, userId);
        return await command.ExecuteNonQueryAsync(cancellationToken) > 0;
    }

    public async ValueTask<DocumentCollaborationStatus> GetStatusAsync(
        string tenantId, Guid documentId, DateTimeOffset at,
        CancellationToken cancellationToken = default)
    {
        await ExpireStaleAsync(tenantId, documentId, at, cancellationToken);

        const string viewersSql = """
            SELECT session_id, user_id, display_name, last_heartbeat_at, expires_at
            FROM document_view_sessions
            WHERE tenant_id = @tenant_id AND document_id = @document_id AND expires_at > @at
            ORDER BY opened_at, session_id
            """;
        var viewers = new List<DocumentViewerSession>();
        await using (var command = dataSource.CreateCommand(viewersSql))
        {
            command.Parameters.AddWithValue("tenant_id", tenantId);
            command.Parameters.AddWithValue("document_id", documentId);
            command.Parameters.AddWithValue("at", at);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
                viewers.Add(new(reader.GetGuid(0), reader.GetString(1), reader.GetString(2),
                    reader.GetFieldValue<DateTimeOffset>(3), reader.GetFieldValue<DateTimeOffset>(4)));
        }

        var lease = await FindActiveLeaseAsync(tenantId, documentId, at, cancellationToken);
        return new(viewers, lease);
    }

    public async ValueTask<EditLeaseAcquisition> TryAcquireEditLeaseAsync(
        string tenantId, Guid documentId, Guid sessionId, string userId, string displayName,
        Guid baseDocumentVersionId, Guid? workflowInstanceId, Guid? workflowWorkItemId,
        DateTimeOffset at, DateTimeOffset expiresAt, CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        const string lockSql = """
            SELECT 1 FROM documents
            WHERE tenant_id = @tenant_id AND document_id = @document_id
            FOR UPDATE
            """;
        await using (var command = new NpgsqlCommand(lockSql, connection, transaction))
        {
            command.Parameters.AddWithValue("tenant_id", tenantId);
            command.Parameters.AddWithValue("document_id", documentId);
            if (await command.ExecuteScalarAsync(cancellationToken) is null)
                throw new InvalidOperationException("DocumentNotFound");
        }

        await ExpireLeaseAsync(connection, transaction, tenantId, documentId, at, cancellationToken);
        var active = await FindActiveLeaseAsync(connection, transaction, tenantId, documentId, at, cancellationToken);
        if (active is not null)
        {
            if (active.SessionId != sessionId || !string.Equals(active.HolderUserId, userId, StringComparison.Ordinal))
            {
                await transaction.CommitAsync(cancellationToken);
                return new(EditLeaseAcquisitionOutcome.HeldByAnotherSession, active);
            }

            const string renewSql = """
                UPDATE document_edit_leases
                SET holder_display_name = @display_name, last_heartbeat_at = @at, expires_at = @expires_at
                WHERE lease_id = @lease_id
                RETURNING
                """ + LeaseColumns;
            await using var renew = new NpgsqlCommand(renewSql, connection, transaction);
            renew.Parameters.AddWithValue("lease_id", active.LeaseId);
            renew.Parameters.AddWithValue("display_name", displayName);
            renew.Parameters.AddWithValue("at", at);
            renew.Parameters.AddWithValue("expires_at", expiresAt);
            await using var reader = await renew.ExecuteReaderAsync(cancellationToken);
            await reader.ReadAsync(cancellationToken);
            var renewed = ReadLease(reader);
            await reader.DisposeAsync();
            await transaction.CommitAsync(cancellationToken);
            return new(EditLeaseAcquisitionOutcome.Renewed, renewed);
        }

        var leaseId = Guid.NewGuid();
        const string insertSql = """
            INSERT INTO document_edit_leases (
                lease_id, tenant_id, document_id, session_id, holder_user_id, holder_display_name,
                base_document_version_id, workflow_instance_id, workflow_work_item_id,
                acquired_at, last_heartbeat_at, expires_at)
            VALUES (@lease_id, @tenant_id, @document_id, @session_id, @user_id, @display_name,
                @base_version_id, @workflow_instance_id, @workflow_work_item_id, @at, @at, @expires_at)
            RETURNING
            """ + LeaseColumns;
        await using (var insert = new NpgsqlCommand(insertSql, connection, transaction))
        {
            AddSessionParameters(insert, tenantId, documentId, sessionId, userId);
            insert.Parameters.AddWithValue("lease_id", leaseId);
            insert.Parameters.AddWithValue("display_name", displayName);
            insert.Parameters.AddWithValue("base_version_id", baseDocumentVersionId);
            insert.Parameters.AddWithValue("workflow_instance_id", (object?)workflowInstanceId ?? DBNull.Value);
            insert.Parameters.AddWithValue("workflow_work_item_id", (object?)workflowWorkItemId ?? DBNull.Value);
            insert.Parameters.AddWithValue("at", at);
            insert.Parameters.AddWithValue("expires_at", expiresAt);
            await using var reader = await insert.ExecuteReaderAsync(cancellationToken);
            await reader.ReadAsync(cancellationToken);
            active = ReadLease(reader);
        }

        await transaction.CommitAsync(cancellationToken);
        return new(EditLeaseAcquisitionOutcome.Acquired, active);
    }

    public async ValueTask<DocumentEditLease?> HeartbeatEditLeaseAsync(
        string tenantId, Guid documentId, Guid leaseId, Guid sessionId, string userId,
        DateTimeOffset at, DateTimeOffset expiresAt, CancellationToken cancellationToken = default)
    {
        const string sql = """
            UPDATE document_edit_leases
            SET last_heartbeat_at = @at, expires_at = @expires_at
            WHERE tenant_id = @tenant_id AND document_id = @document_id AND lease_id = @lease_id
              AND session_id = @session_id AND holder_user_id = @user_id
              AND released_at IS NULL AND expires_at > @at
            RETURNING
            """ + LeaseColumns;
        await using var command = dataSource.CreateCommand(sql);
        AddSessionParameters(command, tenantId, documentId, sessionId, userId);
        command.Parameters.AddWithValue("lease_id", leaseId);
        command.Parameters.AddWithValue("at", at);
        command.Parameters.AddWithValue("expires_at", expiresAt);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadLease(reader) : null;
    }

    public async ValueTask<DocumentEditLease?> FindOwnedActiveEditLeaseAsync(
        string tenantId, Guid documentId, Guid leaseId, Guid sessionId, string userId,
        DateTimeOffset at, CancellationToken cancellationToken = default)
    {
        var sql = "SELECT " + LeaseColumns + """
             FROM document_edit_leases
             WHERE tenant_id = @tenant_id AND document_id = @document_id AND lease_id = @lease_id
               AND session_id = @session_id AND holder_user_id = @user_id
               AND released_at IS NULL AND expires_at > @at
             """;
        await using var command = dataSource.CreateCommand(sql);
        AddSessionParameters(command, tenantId, documentId, sessionId, userId);
        command.Parameters.AddWithValue("lease_id", leaseId);
        command.Parameters.AddWithValue("at", at);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadLease(reader) : null;
    }

    public async ValueTask<bool> ReleaseEditLeaseAsync(
        string tenantId, Guid documentId, Guid leaseId, Guid sessionId, string userId,
        string reason, DateTimeOffset at, CancellationToken cancellationToken = default)
    {
        const string sql = """
            UPDATE document_edit_leases
            SET released_at = @at, release_reason = @reason
            WHERE tenant_id = @tenant_id AND document_id = @document_id AND lease_id = @lease_id
              AND session_id = @session_id AND holder_user_id = @user_id AND released_at IS NULL
            """;
        await using var command = dataSource.CreateCommand(sql);
        AddSessionParameters(command, tenantId, documentId, sessionId, userId);
        command.Parameters.AddWithValue("lease_id", leaseId);
        command.Parameters.AddWithValue("reason", reason);
        command.Parameters.AddWithValue("at", at);
        return await command.ExecuteNonQueryAsync(cancellationToken) > 0;
    }

    public async ValueTask<DocumentEditLease?> ForceReleaseActiveEditLeaseAsync(
        string tenantId, Guid documentId, string reason, DateTimeOffset at,
        CancellationToken cancellationToken = default)
    {
        var sql = """
            UPDATE document_edit_leases
            SET released_at = @at, release_reason = @reason
            WHERE lease_id = (
                SELECT lease_id FROM document_edit_leases
                WHERE tenant_id = @tenant_id AND document_id = @document_id
                  AND released_at IS NULL
                ORDER BY acquired_at DESC
                LIMIT 1 FOR UPDATE)
            RETURNING
            """ + LeaseColumns;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("document_id", documentId);
        command.Parameters.AddWithValue("reason", reason);
        command.Parameters.AddWithValue("at", at);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadLease(reader) : null;
    }

    public async ValueTask<DocumentCollaborationRecoveryResult> RecoverStaleAsync(
        string tenantId, Guid documentId, DateTimeOffset at,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        int viewers;
        await using (var command = new NpgsqlCommand("""
            DELETE FROM document_view_sessions
            WHERE tenant_id = @tenant_id AND document_id = @document_id AND expires_at <= @at
            """, connection, transaction))
        {
            command.Parameters.AddWithValue("tenant_id", tenantId);
            command.Parameters.AddWithValue("document_id", documentId);
            command.Parameters.AddWithValue("at", at);
            viewers = await command.ExecuteNonQueryAsync(cancellationToken);
        }
        int leases;
        await using (var command = new NpgsqlCommand("""
            UPDATE document_edit_leases
            SET released_at = expires_at, release_reason = 'AdministratorRecovery'
            WHERE tenant_id = @tenant_id AND document_id = @document_id
              AND released_at IS NULL AND expires_at <= @at
            """, connection, transaction))
        {
            command.Parameters.AddWithValue("tenant_id", tenantId);
            command.Parameters.AddWithValue("document_id", documentId);
            command.Parameters.AddWithValue("at", at);
            leases = await command.ExecuteNonQueryAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        return new(viewers, leases);
    }

    private async ValueTask ExpireStaleAsync(string tenantId, Guid documentId, DateTimeOffset at,
        CancellationToken cancellationToken)
    {
        const string sql = """
            DELETE FROM document_view_sessions
            WHERE tenant_id = @tenant_id AND document_id = @document_id AND expires_at <= @at;
            UPDATE document_edit_leases
            SET released_at = expires_at, release_reason = 'LeaseExpired'
            WHERE tenant_id = @tenant_id AND document_id = @document_id
              AND released_at IS NULL AND expires_at <= @at;
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("document_id", documentId);
        command.Parameters.AddWithValue("at", at);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async ValueTask ExpireLeaseAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        string tenantId, Guid documentId, DateTimeOffset at, CancellationToken cancellationToken)
    {
        const string sql = """
            UPDATE document_edit_leases
            SET released_at = expires_at, release_reason = 'LeaseExpired'
            WHERE tenant_id = @tenant_id AND document_id = @document_id
              AND released_at IS NULL AND expires_at <= @at
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("document_id", documentId);
        command.Parameters.AddWithValue("at", at);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private async ValueTask<DocumentEditLease?> FindActiveLeaseAsync(string tenantId, Guid documentId,
        DateTimeOffset at, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        return await FindActiveLeaseAsync(connection, null, tenantId, documentId, at, cancellationToken);
    }

    private static async ValueTask<DocumentEditLease?> FindActiveLeaseAsync(NpgsqlConnection connection,
        NpgsqlTransaction? transaction, string tenantId, Guid documentId, DateTimeOffset at,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT lease_id, document_id, session_id, holder_user_id, holder_display_name,
                   base_document_version_id, workflow_instance_id, workflow_work_item_id,
                   acquired_at, last_heartbeat_at, expires_at
            FROM document_edit_leases
            WHERE tenant_id = @tenant_id AND document_id = @document_id
              AND released_at IS NULL AND expires_at > @at
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("document_id", documentId);
        command.Parameters.AddWithValue("at", at);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadLease(reader) : null;
    }

    private static DocumentEditLease ReadLease(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetString(3), reader.GetString(4),
        reader.GetGuid(5), reader.IsDBNull(6) ? null : reader.GetGuid(6),
        reader.IsDBNull(7) ? null : reader.GetGuid(7), reader.GetFieldValue<DateTimeOffset>(8),
        reader.GetFieldValue<DateTimeOffset>(9), reader.GetFieldValue<DateTimeOffset>(10));

    private static void AddSessionParameters(NpgsqlCommand command, string tenantId, Guid documentId,
        Guid sessionId, string userId)
    {
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("document_id", documentId);
        command.Parameters.AddWithValue("session_id", sessionId);
        command.Parameters.AddWithValue("user_id", userId);
    }
}
