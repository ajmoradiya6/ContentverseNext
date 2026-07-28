using Contentverse.Modules.Configuration;
using Npgsql;
using NpgsqlTypes;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlRoomRepository(NpgsqlDataSource dataSource) : IRoomRepository
{
    public async ValueTask<IReadOnlyList<RoomRecord>> ListAsync(string tenantId, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT room_id, tenant_id, deployment_id, room_code, display_name, description, data_isolation_mode,
                   database_provider, database_host, database_port, database_name,
                   connection_secret_reference, status, created_at, updated_at
            FROM rooms WHERE tenant_id = @tenant_id ORDER BY display_name
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var rooms = new List<RoomRecord>();
        while (await reader.ReadAsync(cancellationToken)) rooms.Add(Read(reader));
        return rooms;
    }

    public async ValueTask<RoomRecord?> FindAsync(string tenantId, Guid roomId, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT room_id, tenant_id, deployment_id, room_code, display_name, description, data_isolation_mode,
                   database_provider, database_host, database_port, database_name,
                   connection_secret_reference, status, created_at, updated_at
            FROM rooms WHERE tenant_id = @tenant_id AND room_id = @room_id
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("room_id", roomId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? Read(reader) : null;
    }

    public async ValueTask<RoomRecord> SaveAsync(SaveRoomCommand value, CancellationToken cancellationToken = default)
    {
        Validate(value);
        var roomId = value.RoomId ?? Guid.NewGuid();
        const string sql = """
            INSERT INTO rooms (
                room_id, tenant_id, deployment_id, room_code, display_name, description, data_isolation_mode,
                database_provider, database_host, database_port, database_name,
                connection_secret_reference, status)
            SELECT @room_id, @tenant_id, @deployment_id, @room_code, @display_name, @description, @data_isolation_mode,
                   @database_provider, @database_host, @database_port, @database_name,
                   @connection_secret_reference, @status
            WHERE EXISTS (SELECT 1 FROM deployments WHERE deployment_id = @deployment_id AND tenant_id = @tenant_id)
              AND (@connection_secret_reference IS NULL OR EXISTS (
                    SELECT 1 FROM secret_references WHERE secret_reference = @connection_secret_reference AND tenant_id = @tenant_id))
            ON CONFLICT (room_id) DO UPDATE SET
                deployment_id = EXCLUDED.deployment_id, room_code = EXCLUDED.room_code,
                display_name = EXCLUDED.display_name, description = EXCLUDED.description, data_isolation_mode = EXCLUDED.data_isolation_mode,
                database_provider = EXCLUDED.database_provider, database_host = EXCLUDED.database_host,
                database_port = EXCLUDED.database_port, database_name = EXCLUDED.database_name,
                connection_secret_reference = EXCLUDED.connection_secret_reference,
                status = EXCLUDED.status, updated_at = now()
            WHERE rooms.tenant_id = EXCLUDED.tenant_id
            RETURNING room_id, tenant_id, deployment_id, room_code, display_name, description, data_isolation_mode,
                      database_provider, database_host, database_port, database_name,
                      connection_secret_reference, status, created_at, updated_at
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("room_id", roomId);
        command.Parameters.AddWithValue("tenant_id", value.TenantId);
        command.Parameters.AddWithValue("deployment_id", value.DeploymentId);
        command.Parameters.AddWithValue("room_code", value.RoomCode.Trim());
        command.Parameters.AddWithValue("display_name", value.DisplayName.Trim());
        command.Parameters.AddWithValue("description", NpgsqlDbType.Text, (object?)value.Description?.Trim() ?? DBNull.Value);
        command.Parameters.AddWithValue("data_isolation_mode", value.DataIsolationMode.ToString());
        command.Parameters.AddWithValue("database_provider", NpgsqlDbType.Text, (object?)value.DatabaseProvider ?? DBNull.Value);
        command.Parameters.AddWithValue("database_host", NpgsqlDbType.Text, (object?)value.DatabaseHost ?? DBNull.Value);
        command.Parameters.AddWithValue("database_port", NpgsqlDbType.Integer, (object?)value.DatabasePort ?? DBNull.Value);
        command.Parameters.AddWithValue("database_name", NpgsqlDbType.Text, (object?)value.DatabaseName ?? DBNull.Value);
        command.Parameters.AddWithValue("connection_secret_reference", NpgsqlDbType.Text, (object?)value.ConnectionSecretReference ?? DBNull.Value);
        command.Parameters.AddWithValue("status", value.Status.ToString());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
            throw new InvalidOperationException("Deployment, secret reference, or existing room does not belong to the request tenant.");
        return Read(reader);
    }

    private static void Validate(SaveRoomCommand value)
    {
        if (string.IsNullOrWhiteSpace(value.RoomCode) || string.IsNullOrWhiteSpace(value.DisplayName))
            throw new ArgumentException("Room code and display name are required.");
        if (value.DataIsolationMode == RoomDataIsolationMode.DedicatedDatabase &&
            (string.IsNullOrWhiteSpace(value.DatabaseProvider) || string.IsNullOrWhiteSpace(value.DatabaseName) || string.IsNullOrWhiteSpace(value.ConnectionSecretReference)))
            throw new ArgumentException("Dedicated rooms require database provider, database name, and a connection secret reference.");
        if (value.DataIsolationMode == RoomDataIsolationMode.SharedDatabase &&
            (value.DatabaseProvider is not null || value.DatabaseName is not null || value.ConnectionSecretReference is not null))
            throw new ArgumentException("Shared rooms cannot contain a dedicated database configuration.");
    }

    private static RoomRecord Read(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4),
        reader.IsDBNull(5) ? null : reader.GetString(5),
        Enum.Parse<RoomDataIsolationMode>(reader.GetString(6), true),
        reader.IsDBNull(7) ? null : reader.GetString(7), reader.IsDBNull(8) ? null : reader.GetString(8),
        reader.IsDBNull(9) ? null : reader.GetInt32(9), reader.IsDBNull(10) ? null : reader.GetString(10),
        reader.IsDBNull(11) ? null : reader.GetString(11), Enum.Parse<RoomStatus>(reader.GetString(12), true),
        reader.GetFieldValue<DateTimeOffset>(13), reader.GetFieldValue<DateTimeOffset>(14));
}
