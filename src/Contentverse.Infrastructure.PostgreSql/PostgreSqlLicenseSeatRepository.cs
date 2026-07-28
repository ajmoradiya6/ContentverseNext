using Contentverse.Modules.Licensing;
using Npgsql;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlLicenseSeatRepository(NpgsqlDataSource dataSource) : ILicenseSeatRepository
{
    public async ValueTask<LicenseSeatPool?> FindActivePoolAsync(
        string tenantId,
        string poolCode,
        DateTimeOffset at,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT seat_pool_id, tenant_id, pool_code, plan_code, seat_type, capacity,
                   lease_duration_seconds, source, starts_at, expires_at
            FROM license_seat_pools
            WHERE tenant_id = @tenant_id
              AND pool_code = @pool_code
              AND status = 'Active'
              AND starts_at <= @at
              AND (expires_at IS NULL OR expires_at > @at)
            """;

        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("pool_code", poolCode);
        command.Parameters.AddWithValue("at", at);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;

        return new LicenseSeatPool(
            reader.GetGuid(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            Enum.Parse<LicenseSeatType>(reader.GetString(4), ignoreCase: true),
            reader.GetInt32(5),
            TimeSpan.FromSeconds(reader.GetInt32(6)),
            reader.GetString(7),
            reader.GetFieldValue<DateTimeOffset>(8),
            await reader.IsDBNullAsync(9, cancellationToken)
                ? null
                : reader.GetFieldValue<DateTimeOffset>(9));
    }

    public async ValueTask<bool> HasActiveNamedAssignmentAsync(
        string tenantId,
        Guid seatPoolId,
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT EXISTS (
                SELECT 1
                FROM named_seat_assignments
                WHERE tenant_id = @tenant_id
                  AND seat_pool_id = @seat_pool_id
                  AND user_id = @user_id
                  AND released_at IS NULL
            )
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("seat_pool_id", seatPoolId);
        command.Parameters.AddWithValue("user_id", userId);
        return (bool)(await command.ExecuteScalarAsync(cancellationToken) ?? false);
    }

    public async ValueTask<ConcurrentSeatAcquisition> TryAcquireConcurrentSeatAsync(
        LicenseSeatPool pool,
        Guid userId,
        string sessionId,
        string? nodeId,
        DateTimeOffset at,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        const string lockSql = """
            SELECT capacity, lease_duration_seconds
            FROM license_seat_pools
            WHERE tenant_id = @tenant_id
              AND seat_pool_id = @seat_pool_id
              AND seat_type = 'Concurrent'
              AND status = 'Active'
              AND starts_at <= @at
              AND (expires_at IS NULL OR expires_at > @at)
            FOR UPDATE
            """;
        await using var lockCommand = new NpgsqlCommand(lockSql, connection, transaction);
        lockCommand.Parameters.AddWithValue("tenant_id", pool.TenantId);
        lockCommand.Parameters.AddWithValue("seat_pool_id", pool.SeatPoolId);
        lockCommand.Parameters.AddWithValue("at", at);
        await using var poolReader = await lockCommand.ExecuteReaderAsync(cancellationToken);
        if (!await poolReader.ReadAsync(cancellationToken))
        {
            await poolReader.DisposeAsync();
            await transaction.RollbackAsync(cancellationToken);
            return new ConcurrentSeatAcquisition(false, "SeatPoolUnavailable", null, null);
        }

        var capacity = poolReader.GetInt32(0);
        var leaseDuration = TimeSpan.FromSeconds(poolReader.GetInt32(1));
        await poolReader.DisposeAsync();

        const string expireSql = """
            UPDATE concurrent_seat_leases
            SET released_at = expires_at,
                release_reason = 'LeaseExpired'
            WHERE tenant_id = @tenant_id
              AND seat_pool_id = @seat_pool_id
              AND released_at IS NULL
              AND expires_at <= @at
            """;
        await using (var expireCommand = new NpgsqlCommand(expireSql, connection, transaction))
        {
            expireCommand.Parameters.AddWithValue("tenant_id", pool.TenantId);
            expireCommand.Parameters.AddWithValue("seat_pool_id", pool.SeatPoolId);
            expireCommand.Parameters.AddWithValue("at", at);
            await expireCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        var expiresAt = at.Add(leaseDuration);
        const string renewSql = """
            UPDATE concurrent_seat_leases
            SET last_heartbeat_at = @at,
                expires_at = @expires_at,
                node_id = @node_id
            WHERE tenant_id = @tenant_id
              AND seat_pool_id = @seat_pool_id
              AND user_id = @user_id
              AND session_id = @session_id
              AND released_at IS NULL
              AND expires_at > @at
            RETURNING lease_id
            """;
        await using (var renewCommand = new NpgsqlCommand(renewSql, connection, transaction))
        {
            AddLeaseIdentityParameters(renewCommand, pool, userId, sessionId);
            renewCommand.Parameters.AddWithValue("at", at);
            renewCommand.Parameters.AddWithValue("expires_at", expiresAt);
            renewCommand.Parameters.AddWithValue("node_id", (object?)nodeId ?? DBNull.Value);
            var existingLease = await renewCommand.ExecuteScalarAsync(cancellationToken);
            if (existingLease is Guid leaseId)
            {
                await transaction.CommitAsync(cancellationToken);
                return new ConcurrentSeatAcquisition(true, "ConcurrentLeaseRenewed", leaseId, expiresAt);
            }
        }

        const string countSql = """
            SELECT count(*)
            FROM concurrent_seat_leases
            WHERE tenant_id = @tenant_id
              AND seat_pool_id = @seat_pool_id
              AND released_at IS NULL
              AND expires_at > @at
            """;
        await using (var countCommand = new NpgsqlCommand(countSql, connection, transaction))
        {
            countCommand.Parameters.AddWithValue("tenant_id", pool.TenantId);
            countCommand.Parameters.AddWithValue("seat_pool_id", pool.SeatPoolId);
            countCommand.Parameters.AddWithValue("at", at);
            var activeCount = (long)(await countCommand.ExecuteScalarAsync(cancellationToken) ?? 0L);
            if (activeCount >= capacity)
            {
                await transaction.CommitAsync(cancellationToken);
                return new ConcurrentSeatAcquisition(false, "ConcurrentSeatLimitReached", null, null);
            }
        }

        var newLeaseId = Guid.NewGuid();
        const string insertSql = """
            INSERT INTO concurrent_seat_leases (
                lease_id, tenant_id, seat_pool_id, user_id, session_id, node_id,
                acquired_at, last_heartbeat_at, expires_at)
            VALUES (
                @lease_id, @tenant_id, @seat_pool_id, @user_id, @session_id, @node_id,
                @at, @at, @expires_at)
            """;
        await using (var insertCommand = new NpgsqlCommand(insertSql, connection, transaction))
        {
            AddLeaseIdentityParameters(insertCommand, pool, userId, sessionId);
            insertCommand.Parameters.AddWithValue("lease_id", newLeaseId);
            insertCommand.Parameters.AddWithValue("node_id", (object?)nodeId ?? DBNull.Value);
            insertCommand.Parameters.AddWithValue("at", at);
            insertCommand.Parameters.AddWithValue("expires_at", expiresAt);
            await insertCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return new ConcurrentSeatAcquisition(true, "ConcurrentSeatAcquired", newLeaseId, expiresAt);
    }

    public async ValueTask<DateTimeOffset?> HeartbeatConcurrentSeatAsync(
        string tenantId,
        Guid leaseId,
        Guid userId,
        string sessionId,
        DateTimeOffset at,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            UPDATE concurrent_seat_leases AS lease
            SET last_heartbeat_at = @at,
                expires_at = @at + (pool.lease_duration_seconds * interval '1 second')
            FROM license_seat_pools AS pool
            WHERE lease.tenant_id = @tenant_id
              AND lease.lease_id = @lease_id
              AND lease.user_id = @user_id
              AND lease.session_id = @session_id
              AND lease.released_at IS NULL
              AND lease.expires_at > @at
              AND pool.tenant_id = lease.tenant_id
              AND pool.seat_pool_id = lease.seat_pool_id
              AND pool.seat_type = 'Concurrent'
              AND pool.status = 'Active'
              AND pool.starts_at <= @at
              AND (pool.expires_at IS NULL OR pool.expires_at > @at)
            RETURNING lease.expires_at
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("lease_id", leaseId);
        command.Parameters.AddWithValue("user_id", userId);
        command.Parameters.AddWithValue("session_id", sessionId);
        command.Parameters.AddWithValue("at", at);
        var result = await command.ExecuteScalarAsync(cancellationToken);
        return result is DateTimeOffset expiresAt ? expiresAt : null;
    }

    public async ValueTask<bool> ReleaseConcurrentSeatAsync(
        string tenantId,
        Guid leaseId,
        Guid userId,
        string sessionId,
        DateTimeOffset at,
        string reason,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            UPDATE concurrent_seat_leases
            SET released_at = @at,
                release_reason = @reason
            WHERE tenant_id = @tenant_id
              AND lease_id = @lease_id
              AND user_id = @user_id
              AND session_id = @session_id
              AND released_at IS NULL
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("lease_id", leaseId);
        command.Parameters.AddWithValue("user_id", userId);
        command.Parameters.AddWithValue("session_id", sessionId);
        command.Parameters.AddWithValue("at", at);
        command.Parameters.AddWithValue("reason", reason);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    private static void AddLeaseIdentityParameters(
        NpgsqlCommand command,
        LicenseSeatPool pool,
        Guid userId,
        string sessionId)
    {
        command.Parameters.AddWithValue("tenant_id", pool.TenantId);
        command.Parameters.AddWithValue("seat_pool_id", pool.SeatPoolId);
        command.Parameters.AddWithValue("user_id", userId);
        command.Parameters.AddWithValue("session_id", sessionId);
    }
}
