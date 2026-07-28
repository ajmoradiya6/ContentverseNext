using System.Text.Json;
using System.Text.RegularExpressions;
using Contentverse.Modules.Licensing;
using Npgsql;
using NpgsqlTypes;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed partial class PostgreSqlAccessAdministrationRepository(NpgsqlDataSource dataSource)
    : IAccessAdministrationRepository
{
    public async ValueTask<IReadOnlyList<PermissionRecord>> ListPermissionsAsync(
        string tenantId,
        DateTimeOffset at,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT permission.permission_code, permission.display_name, permission.description,
                   permission.required_feature_code
            FROM permissions permission
            WHERE permission.is_active
              AND (
                  permission.required_feature_code IS NULL
                  OR EXISTS (
                      SELECT 1 FROM tenant_entitlements entitlement
                      WHERE entitlement.tenant_id = @tenant_id
                        AND entitlement.feature_code = permission.required_feature_code
                        AND entitlement.starts_at <= @at
                        AND (entitlement.expires_at IS NULL OR entitlement.expires_at > @at)))
            ORDER BY permission.display_name, permission.permission_code
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("at", at);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var values = new List<PermissionRecord>();
        while (await reader.ReadAsync(cancellationToken))
        {
            values.Add(new PermissionRecord(
                reader.GetString(0), reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3)));
        }
        return values;
    }

    public async ValueTask<IReadOnlyList<SeatPoolAdministrationRecord>> ListSeatPoolsAsync(
        string tenantId,
        DateTimeOffset at,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT pool.seat_pool_id, pool.pool_code, pool.display_name, pool.plan_code,
                   pool.seat_type, pool.capacity,
                   CASE pool.seat_type
                       WHEN 'Named' THEN (
                           SELECT count(*) FROM named_seat_assignments assignment
                           WHERE assignment.seat_pool_id = pool.seat_pool_id
                             AND assignment.released_at IS NULL)
                       ELSE (
                           SELECT count(*) FROM concurrent_seat_leases lease
                           WHERE lease.seat_pool_id = pool.seat_pool_id
                             AND lease.released_at IS NULL AND lease.expires_at > @at)
                   END,
                   pool.status, pool.starts_at, pool.expires_at
            FROM license_seat_pools pool
            WHERE pool.tenant_id = @tenant_id
            ORDER BY pool.display_name, pool.pool_code
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("at", at);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var values = new List<SeatPoolAdministrationRecord>();
        while (await reader.ReadAsync(cancellationToken))
        {
            values.Add(new SeatPoolAdministrationRecord(
                reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                Enum.Parse<LicenseSeatType>(reader.GetString(4), true), reader.GetInt32(5),
                checked((int)reader.GetInt64(6)), reader.GetString(7),
                reader.GetFieldValue<DateTimeOffset>(8),
                reader.IsDBNull(9) ? null : reader.GetFieldValue<DateTimeOffset>(9)));
        }
        return values;
    }

    public async ValueTask<IReadOnlyList<AccessProfileRecord>> ListProfilesAsync(
        string tenantId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        return await ReadProfilesAsync(connection, null, tenantId, null, cancellationToken);
    }

    public async ValueTask<AccessProfileRecord> SaveProfileAsync(
        SaveAccessProfileCommand value,
        DateTimeOffset at,
        CancellationToken cancellationToken = default)
    {
        Validate(value);
        var permissions = value.Permissions
            .Select(item => item.Trim())
            .Where(item => item.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var current = await ReadCurrentProfileAsync(
            connection, transaction, value.TenantId, value.ProfileCode, cancellationToken);
        ValidateExpectedVersion(current?.Version, value.ExpectedVersion, "Access profile");
        await ValidateSeatPoolAsync(connection, transaction, value.TenantId, value.SeatPoolId, cancellationToken);
        await ValidatePermissionsAsync(connection, transaction, value.TenantId, permissions, at, cancellationToken);

        var profileId = current?.AccessProfileId ?? Guid.NewGuid();
        var version = (current?.Version ?? 0) + 1;
        const string sql = """
            INSERT INTO access_profiles (
                access_profile_id, tenant_id, profile_code, display_name, description,
                seat_pool_id, priority, is_system, is_active, version, updated_by,
                created_at, updated_at)
            VALUES (
                @profile_id, @tenant_id, @profile_code, @display_name, @description,
                @seat_pool_id, @priority, false, @is_active, @version, @updated_by,
                now(), now())
            ON CONFLICT (tenant_id, profile_code) DO UPDATE SET
                display_name = EXCLUDED.display_name,
                description = EXCLUDED.description,
                seat_pool_id = EXCLUDED.seat_pool_id,
                priority = EXCLUDED.priority,
                is_active = EXCLUDED.is_active,
                version = EXCLUDED.version,
                updated_by = EXCLUDED.updated_by,
                updated_at = now()
            """;
        await using (var command = new NpgsqlCommand(sql, connection, transaction))
        {
            command.Parameters.AddWithValue("profile_id", profileId);
            command.Parameters.AddWithValue("tenant_id", value.TenantId);
            command.Parameters.AddWithValue("profile_code", value.ProfileCode.Trim());
            command.Parameters.AddWithValue("display_name", value.DisplayName.Trim());
            command.Parameters.AddWithValue("description", (object?)NullIfWhiteSpace(value.Description) ?? DBNull.Value);
            command.Parameters.AddWithValue("seat_pool_id", (object?)value.SeatPoolId ?? DBNull.Value);
            command.Parameters.AddWithValue("priority", value.Priority);
            command.Parameters.AddWithValue("is_active", value.IsActive);
            command.Parameters.AddWithValue("version", version);
            command.Parameters.AddWithValue("updated_by", value.UpdatedBy);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        await using (var delete = new NpgsqlCommand(
                         "DELETE FROM access_profile_permissions WHERE access_profile_id = @profile_id",
                         connection, transaction))
        {
            delete.Parameters.AddWithValue("profile_id", profileId);
            await delete.ExecuteNonQueryAsync(cancellationToken);
        }
        if (permissions.Length > 0)
        {
            const string permissionSql = """
                INSERT INTO access_profile_permissions (access_profile_id, permission_code)
                SELECT @profile_id, unnest(@permissions)
                """;
            await using var command = new NpgsqlCommand(permissionSql, connection, transaction);
            command.Parameters.AddWithValue("profile_id", profileId);
            command.Parameters.AddWithValue("permissions", NpgsqlDbType.Array | NpgsqlDbType.Text, permissions);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        await InsertProfileHistoryAsync(
            connection, transaction, profileId, value, current?.IsSystem ?? false,
            permissions, version, cancellationToken);
        var saved = (await ReadProfilesAsync(
            connection, transaction, value.TenantId, profileId, cancellationToken)).Single();
        await transaction.CommitAsync(cancellationToken);
        return saved;
    }

    public async ValueTask<IReadOnlyList<AccessProfileHistoryRecord>> GetProfileHistoryAsync(
        string tenantId,
        Guid accessProfileId,
        int limit,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT history_id, access_profile_id, profile_code, display_name, description,
                   seat_pool_id, priority, is_system, is_active, permissions_json::text,
                   version, changed_by, changed_at
            FROM access_profile_history
            WHERE tenant_id = @tenant_id AND access_profile_id = @profile_id
            ORDER BY changed_at DESC
            LIMIT @limit
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("profile_id", accessProfileId);
        command.Parameters.AddWithValue("limit", Math.Clamp(limit, 1, 200));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var values = new List<AccessProfileHistoryRecord>();
        while (await reader.ReadAsync(cancellationToken))
        {
            values.Add(new AccessProfileHistoryRecord(
                reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2), reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetGuid(5), reader.GetInt32(6),
                reader.GetBoolean(7), reader.GetBoolean(8), ReadStringList(reader.GetString(9)),
                reader.GetInt64(10), reader.GetString(11), reader.GetFieldValue<DateTimeOffset>(12)));
        }
        return values;
    }

    public async ValueTask<IReadOnlyList<ExternalGroupMappingRecord>> ListGroupMappingsAsync(
        string tenantId,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT mapping.mapping_id, mapping.tenant_id, mapping.provider_id,
                   mapping.external_group_id, mapping.external_group_path,
                   mapping.access_profile_id, profile.profile_code, mapping.priority,
                   mapping.is_active, mapping.version, mapping.updated_by,
                   mapping.created_at, mapping.updated_at
            FROM external_group_access_profile_mappings mapping
            JOIN access_profiles profile
              ON profile.tenant_id = mapping.tenant_id
             AND profile.access_profile_id = mapping.access_profile_id
            WHERE mapping.tenant_id = @tenant_id
            ORDER BY mapping.provider_id, mapping.external_group_path NULLS LAST,
                     mapping.external_group_id, mapping.priority DESC
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var values = new List<ExternalGroupMappingRecord>();
        while (await reader.ReadAsync(cancellationToken)) values.Add(ReadMapping(reader));
        return values;
    }

    public async ValueTask<ExternalGroupMappingRecord> SaveGroupMappingAsync(
        SaveExternalGroupMappingCommand value,
        CancellationToken cancellationToken = default)
    {
        Validate(value);
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var currentVersion = await ReadMappingVersionAsync(
            connection, transaction, value.TenantId, value.MappingId, cancellationToken);
        ValidateExpectedVersion(currentVersion, value.ExpectedVersion, "Group mapping");
        await ValidateMappingReferencesAsync(connection, transaction, value, cancellationToken);
        var version = (currentVersion ?? 0) + 1;

        const string sql = """
            INSERT INTO external_group_access_profile_mappings (
                mapping_id, tenant_id, provider_id, external_group_id, external_group_path,
                access_profile_id, priority, is_active, version, updated_by, created_at, updated_at)
            VALUES (
                @mapping_id, @tenant_id, @provider_id, @group_id, @group_path,
                @profile_id, @priority, @is_active, @version, @updated_by, now(), now())
            ON CONFLICT (mapping_id) DO UPDATE SET
                provider_id = EXCLUDED.provider_id,
                external_group_id = EXCLUDED.external_group_id,
                external_group_path = EXCLUDED.external_group_path,
                access_profile_id = EXCLUDED.access_profile_id,
                priority = EXCLUDED.priority,
                is_active = EXCLUDED.is_active,
                version = EXCLUDED.version,
                updated_by = EXCLUDED.updated_by,
                updated_at = now()
            RETURNING mapping_id, tenant_id, provider_id, external_group_id,
                      external_group_path, access_profile_id,
                      (SELECT profile_code FROM access_profiles
                       WHERE access_profile_id = external_group_access_profile_mappings.access_profile_id),
                      priority, is_active, version, updated_by, created_at, updated_at
            """;
        ExternalGroupMappingRecord saved;
        await using (var command = new NpgsqlCommand(sql, connection, transaction))
        {
            AddMappingParameters(command, value, version);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
                throw new InvalidOperationException("Group mapping could not be saved.");
            saved = ReadMapping(reader);
        }

        await InsertMappingHistoryAsync(connection, transaction, value, version, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return saved;
    }

    public async ValueTask<IReadOnlyList<ExternalGroupMappingHistoryRecord>> GetGroupMappingHistoryAsync(
        string tenantId,
        Guid mappingId,
        int limit,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT history_id, mapping_id, provider_id, external_group_id, external_group_path,
                   access_profile_id, priority, is_active, version, changed_by, changed_at
            FROM external_group_access_profile_mapping_history
            WHERE tenant_id = @tenant_id AND mapping_id = @mapping_id
            ORDER BY changed_at DESC
            LIMIT @limit
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("mapping_id", mappingId);
        command.Parameters.AddWithValue("limit", Math.Clamp(limit, 1, 200));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var values = new List<ExternalGroupMappingHistoryRecord>();
        while (await reader.ReadAsync(cancellationToken))
        {
            values.Add(new ExternalGroupMappingHistoryRecord(
                reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2), reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4), reader.GetGuid(5),
                reader.GetInt32(6), reader.GetBoolean(7), reader.GetInt64(8),
                reader.GetString(9), reader.GetFieldValue<DateTimeOffset>(10)));
        }
        return values;
    }

    public async ValueTask<IReadOnlyList<CanonicalUserRecord>> ListUsersAsync(
        string tenantId,
        string? search,
        int limit,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT user_id, display_name, email, is_active, created_at, updated_at
            FROM users
            WHERE tenant_id = @tenant_id
              AND (@search = '' OR display_name ILIKE '%' || @search || '%' OR email ILIKE '%' || @search || '%')
            ORDER BY display_name, email
            LIMIT @limit
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("search", search?.Trim() ?? string.Empty);
        command.Parameters.AddWithValue("limit", Math.Clamp(limit, 1, 200));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var values = new List<CanonicalUserRecord>();
        while (await reader.ReadAsync(cancellationToken))
        {
            values.Add(new CanonicalUserRecord(
                reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetBoolean(3),
                reader.GetFieldValue<DateTimeOffset>(4), reader.GetFieldValue<DateTimeOffset>(5)));
        }
        return values;
    }

    public async ValueTask<IReadOnlyList<NamedSeatAssignmentRecord>> ListNamedAssignmentsAsync(
        string tenantId,
        Guid seatPoolId,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT assignment.assignment_id, assignment.seat_pool_id, assignment.user_id,
                   users.display_name, users.email, assignment.assigned_by_user_id, assignment.assigned_at
            FROM named_seat_assignments assignment
            JOIN users ON users.tenant_id = assignment.tenant_id AND users.user_id = assignment.user_id
            WHERE assignment.tenant_id = @tenant_id
              AND assignment.seat_pool_id = @seat_pool_id
              AND assignment.released_at IS NULL
            ORDER BY users.display_name, users.email
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("seat_pool_id", seatPoolId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var values = new List<NamedSeatAssignmentRecord>();
        while (await reader.ReadAsync(cancellationToken)) values.Add(ReadAssignment(reader));
        return values;
    }

    public async ValueTask<NamedSeatAssignmentResult> AssignNamedSeatAsync(
        string tenantId,
        Guid seatPoolId,
        Guid userId,
        Guid assignedByUserId,
        DateTimeOffset at,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var capacity = await LockNamedPoolAsync(
            connection, transaction, tenantId, seatPoolId, at, cancellationToken);
        await ValidateActiveUserAsync(connection, transaction, tenantId, userId, cancellationToken);

        var existing = await ReadActiveAssignmentAsync(
            connection, transaction, tenantId, seatPoolId, userId, cancellationToken);
        if (existing is not null)
        {
            await transaction.CommitAsync(cancellationToken);
            return new NamedSeatAssignmentResult(true, "NamedSeatAlreadyAssigned", existing);
        }

        await using (var count = new NpgsqlCommand(
                         "SELECT count(*) FROM named_seat_assignments WHERE tenant_id = @tenant_id AND seat_pool_id = @seat_pool_id AND released_at IS NULL",
                         connection, transaction))
        {
            count.Parameters.AddWithValue("tenant_id", tenantId);
            count.Parameters.AddWithValue("seat_pool_id", seatPoolId);
            var assigned = (long)(await count.ExecuteScalarAsync(cancellationToken) ?? 0L);
            if (assigned >= capacity)
            {
                await transaction.CommitAsync(cancellationToken);
                return new NamedSeatAssignmentResult(false, "NamedSeatLimitReached", null);
            }
        }

        var assignmentId = Guid.NewGuid();
        const string insertSql = """
            INSERT INTO named_seat_assignments (
                assignment_id, tenant_id, seat_pool_id, user_id, assigned_by_user_id, assigned_at)
            VALUES (@assignment_id, @tenant_id, @seat_pool_id, @user_id, @assigned_by, @assigned_at)
            """;
        await using (var insert = new NpgsqlCommand(insertSql, connection, transaction))
        {
            insert.Parameters.AddWithValue("assignment_id", assignmentId);
            insert.Parameters.AddWithValue("tenant_id", tenantId);
            insert.Parameters.AddWithValue("seat_pool_id", seatPoolId);
            insert.Parameters.AddWithValue("user_id", userId);
            insert.Parameters.AddWithValue("assigned_by", assignedByUserId);
            insert.Parameters.AddWithValue("assigned_at", at);
            await insert.ExecuteNonQueryAsync(cancellationToken);
        }
        var saved = await ReadActiveAssignmentAsync(
            connection, transaction, tenantId, seatPoolId, userId, cancellationToken)
            ?? throw new InvalidOperationException("Named seat assignment could not be read after save.");
        await transaction.CommitAsync(cancellationToken);
        return new NamedSeatAssignmentResult(true, "NamedSeatAssigned", saved);
    }

    public async ValueTask<bool> ReleaseNamedSeatAsync(
        string tenantId,
        Guid seatPoolId,
        Guid userId,
        Guid releasedByUserId,
        DateTimeOffset at,
        string reason,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            UPDATE named_seat_assignments
            SET released_by_user_id = @released_by, released_at = @released_at,
                release_reason = @reason
            WHERE tenant_id = @tenant_id AND seat_pool_id = @seat_pool_id
              AND user_id = @user_id AND released_at IS NULL
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("seat_pool_id", seatPoolId);
        command.Parameters.AddWithValue("user_id", userId);
        command.Parameters.AddWithValue("released_by", releasedByUserId);
        command.Parameters.AddWithValue("released_at", at);
        command.Parameters.AddWithValue("reason", reason);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    private static async ValueTask<IReadOnlyList<AccessProfileRecord>> ReadProfilesAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        string tenantId,
        Guid? profileId,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT profile.access_profile_id, profile.tenant_id, profile.profile_code,
                   profile.display_name, profile.description, profile.seat_pool_id,
                   pool.pool_code, profile.priority, profile.is_system, profile.is_active,
                   profile.version, profile.updated_by, profile.created_at, profile.updated_at,
                   COALESCE(array_agg(assignment.permission_code ORDER BY assignment.permission_code)
                       FILTER (WHERE assignment.permission_code IS NOT NULL), ARRAY[]::text[])
            FROM access_profiles profile
            LEFT JOIN license_seat_pools pool
              ON pool.tenant_id = profile.tenant_id AND pool.seat_pool_id = profile.seat_pool_id
            LEFT JOIN access_profile_permissions assignment
              ON assignment.access_profile_id = profile.access_profile_id
            WHERE profile.tenant_id = @tenant_id
              AND (@profile_id IS NULL OR profile.access_profile_id = @profile_id)
            GROUP BY profile.access_profile_id, pool.pool_code
            ORDER BY profile.priority DESC, profile.display_name, profile.profile_code
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue(
            "profile_id", NpgsqlDbType.Uuid, (object?)profileId ?? DBNull.Value);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var values = new List<AccessProfileRecord>();
        while (await reader.ReadAsync(cancellationToken))
        {
            values.Add(new AccessProfileRecord(
                reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetGuid(5),
                reader.IsDBNull(6) ? null : reader.GetString(6), reader.GetInt32(7),
                reader.GetBoolean(8), reader.GetBoolean(9), reader.GetInt64(10), reader.GetString(11),
                reader.GetFieldValue<DateTimeOffset>(12), reader.GetFieldValue<DateTimeOffset>(13),
                reader.GetFieldValue<string[]>(14)));
        }
        return values;
    }

    private static async ValueTask<CurrentProfile?> ReadCurrentProfileAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        string profileCode,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT access_profile_id, version, is_system
            FROM access_profiles
            WHERE tenant_id = @tenant_id AND profile_code = @profile_code
            FOR UPDATE
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("profile_code", profileCode.Trim());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken)
            ? new CurrentProfile(reader.GetGuid(0), reader.GetInt64(1), reader.GetBoolean(2))
            : null;
    }

    private static async ValueTask ValidateSeatPoolAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid? seatPoolId,
        CancellationToken cancellationToken)
    {
        if (seatPoolId is null) return;
        await using var command = new NpgsqlCommand(
            "SELECT EXISTS (SELECT 1 FROM license_seat_pools WHERE tenant_id = @tenant_id AND seat_pool_id = @seat_pool_id)",
            connection, transaction);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("seat_pool_id", seatPoolId.Value);
        if (!(bool)(await command.ExecuteScalarAsync(cancellationToken) ?? false))
            throw new ArgumentException("Seat pool does not belong to the request tenant.");
    }

    private static async ValueTask ValidatePermissionsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        string[] permissions,
        DateTimeOffset at,
        CancellationToken cancellationToken)
    {
        if (permissions.Length == 0) return;
        const string sql = """
            SELECT count(*)
            FROM permissions permission
            WHERE permission.permission_code = ANY(@permissions)
              AND permission.is_active
              AND (
                  permission.required_feature_code IS NULL
                  OR EXISTS (
                      SELECT 1 FROM tenant_entitlements entitlement
                      WHERE entitlement.tenant_id = @tenant_id
                        AND entitlement.feature_code = permission.required_feature_code
                        AND entitlement.starts_at <= @at
                        AND (entitlement.expires_at IS NULL OR entitlement.expires_at > @at)))
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("permissions", NpgsqlDbType.Array | NpgsqlDbType.Text, permissions);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("at", at);
        var available = (long)(await command.ExecuteScalarAsync(cancellationToken) ?? 0L);
        if (available != permissions.Length)
            throw new ArgumentException("One or more permissions are unknown or not available under the active tenant entitlement.");
    }

    private static async ValueTask InsertProfileHistoryAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid profileId,
        SaveAccessProfileCommand value,
        bool isSystem,
        string[] permissions,
        long version,
        CancellationToken cancellationToken)
    {
        const string sql = """
            INSERT INTO access_profile_history (
                history_id, access_profile_id, tenant_id, profile_code, display_name,
                description, seat_pool_id, priority, is_system, is_active,
                permissions_json, version, changed_by, changed_at)
            VALUES (
                @history_id, @profile_id, @tenant_id, @profile_code, @display_name,
                @description, @seat_pool_id, @priority, @is_system, @is_active,
                @permissions, @version, @changed_by, now())
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("history_id", Guid.NewGuid());
        command.Parameters.AddWithValue("profile_id", profileId);
        command.Parameters.AddWithValue("tenant_id", value.TenantId);
        command.Parameters.AddWithValue("profile_code", value.ProfileCode.Trim());
        command.Parameters.AddWithValue("display_name", value.DisplayName.Trim());
        command.Parameters.AddWithValue("description", (object?)NullIfWhiteSpace(value.Description) ?? DBNull.Value);
        command.Parameters.AddWithValue("seat_pool_id", (object?)value.SeatPoolId ?? DBNull.Value);
        command.Parameters.AddWithValue("priority", value.Priority);
        command.Parameters.AddWithValue("is_system", isSystem);
        command.Parameters.AddWithValue("is_active", value.IsActive);
        command.Parameters.AddWithValue("permissions", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(permissions));
        command.Parameters.AddWithValue("version", version);
        command.Parameters.AddWithValue("changed_by", value.UpdatedBy);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async ValueTask<long?> ReadMappingVersionAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid mappingId,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            "SELECT version FROM external_group_access_profile_mappings WHERE tenant_id = @tenant_id AND mapping_id = @mapping_id FOR UPDATE",
            connection, transaction);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("mapping_id", mappingId);
        var value = await command.ExecuteScalarAsync(cancellationToken);
        return value is long version ? version : null;
    }

    private static async ValueTask ValidateMappingReferencesAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        SaveExternalGroupMappingCommand value,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT
                EXISTS (SELECT 1 FROM external_identity_providers
                        WHERE tenant_id = @tenant_id AND provider_id = @provider_id AND is_enabled),
                EXISTS (SELECT 1 FROM access_profiles
                        WHERE tenant_id = @tenant_id AND access_profile_id = @profile_id)
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("tenant_id", value.TenantId);
        command.Parameters.AddWithValue("provider_id", value.ProviderId);
        command.Parameters.AddWithValue("profile_id", value.AccessProfileId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);
        if (!reader.GetBoolean(0)) throw new ArgumentException("Identity provider is not enabled for the request tenant.");
        if (!reader.GetBoolean(1)) throw new ArgumentException("Access profile does not belong to the request tenant.");
    }

    private static void AddMappingParameters(
        NpgsqlCommand command,
        SaveExternalGroupMappingCommand value,
        long version)
    {
        command.Parameters.AddWithValue("mapping_id", value.MappingId);
        command.Parameters.AddWithValue("tenant_id", value.TenantId);
        command.Parameters.AddWithValue("provider_id", value.ProviderId.Trim());
        command.Parameters.AddWithValue("group_id", value.ExternalGroupId.Trim());
        command.Parameters.AddWithValue("group_path", (object?)NullIfWhiteSpace(value.ExternalGroupPath) ?? DBNull.Value);
        command.Parameters.AddWithValue("profile_id", value.AccessProfileId);
        command.Parameters.AddWithValue("priority", value.Priority);
        command.Parameters.AddWithValue("is_active", value.IsActive);
        command.Parameters.AddWithValue("version", version);
        command.Parameters.AddWithValue("updated_by", value.UpdatedBy);
    }

    private static async ValueTask InsertMappingHistoryAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        SaveExternalGroupMappingCommand value,
        long version,
        CancellationToken cancellationToken)
    {
        const string sql = """
            INSERT INTO external_group_access_profile_mapping_history (
                history_id, mapping_id, tenant_id, provider_id, external_group_id,
                external_group_path, access_profile_id, priority, is_active,
                version, changed_by, changed_at)
            VALUES (
                @history_id, @mapping_id, @tenant_id, @provider_id, @group_id,
                @group_path, @profile_id, @priority, @is_active,
                @version, @updated_by, now())
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("history_id", Guid.NewGuid());
        AddMappingParameters(command, value, version);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static ExternalGroupMappingRecord ReadMapping(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
        reader.IsDBNull(4) ? null : reader.GetString(4), reader.GetGuid(5), reader.GetString(6),
        reader.GetInt32(7), reader.GetBoolean(8), reader.GetInt64(9), reader.GetString(10),
        reader.GetFieldValue<DateTimeOffset>(11), reader.GetFieldValue<DateTimeOffset>(12));

    private static async ValueTask<int> LockNamedPoolAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid seatPoolId,
        DateTimeOffset at,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT capacity
            FROM license_seat_pools
            WHERE tenant_id = @tenant_id AND seat_pool_id = @seat_pool_id
              AND seat_type = 'Named' AND status = 'Active'
              AND starts_at <= @at AND (expires_at IS NULL OR expires_at > @at)
            FOR UPDATE
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("seat_pool_id", seatPoolId);
        command.Parameters.AddWithValue("at", at);
        var capacity = await command.ExecuteScalarAsync(cancellationToken);
        return capacity is int value
            ? value
            : throw new ArgumentException("Active named seat pool was not found for the request tenant.");
    }

    private static async ValueTask ValidateActiveUserAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid userId,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            "SELECT EXISTS (SELECT 1 FROM users WHERE tenant_id = @tenant_id AND user_id = @user_id AND is_active)",
            connection, transaction);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("user_id", userId);
        if (!(bool)(await command.ExecuteScalarAsync(cancellationToken) ?? false))
            throw new ArgumentException("Active user was not found for the request tenant.");
    }

    private static async ValueTask<NamedSeatAssignmentRecord?> ReadActiveAssignmentAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid seatPoolId,
        Guid userId,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT assignment.assignment_id, assignment.seat_pool_id, assignment.user_id,
                   users.display_name, users.email, assignment.assigned_by_user_id, assignment.assigned_at
            FROM named_seat_assignments assignment
            JOIN users ON users.tenant_id = assignment.tenant_id AND users.user_id = assignment.user_id
            WHERE assignment.tenant_id = @tenant_id AND assignment.seat_pool_id = @seat_pool_id
              AND assignment.user_id = @user_id AND assignment.released_at IS NULL
            FOR UPDATE OF assignment
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("seat_pool_id", seatPoolId);
        command.Parameters.AddWithValue("user_id", userId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadAssignment(reader) : null;
    }

    private static NamedSeatAssignmentRecord ReadAssignment(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetString(3), reader.GetString(4),
        reader.IsDBNull(5) ? null : reader.GetGuid(5), reader.GetFieldValue<DateTimeOffset>(6));

    private static IReadOnlyList<string> ReadStringList(string json) =>
        JsonSerializer.Deserialize<string[]>(json) ?? [];

    private static void Validate(SaveAccessProfileCommand value)
    {
        if (!ProfileCodePattern().IsMatch(value.ProfileCode))
            throw new ArgumentException("Profile code must use 2-100 lowercase letters, numbers, dots, underscores, or hyphens.");
        if (string.IsNullOrWhiteSpace(value.DisplayName) || value.DisplayName.Trim().Length > 200)
            throw new ArgumentException("Profile display name is required and cannot exceed 200 characters.");
        if (value.Description?.Length > 1000) throw new ArgumentException("Profile description cannot exceed 1000 characters.");
        if (value.Priority is < -10000 or > 10000) throw new ArgumentException("Profile priority must be between -10000 and 10000.");
        if (string.IsNullOrWhiteSpace(value.UpdatedBy)) throw new ArgumentException("Updating user is required.");
    }

    private static void Validate(SaveExternalGroupMappingCommand value)
    {
        if (value.MappingId == Guid.Empty) throw new ArgumentException("Mapping id is required.");
        if (string.IsNullOrWhiteSpace(value.ProviderId) || value.ProviderId.Length > 100)
            throw new ArgumentException("Provider id is required and cannot exceed 100 characters.");
        if (string.IsNullOrWhiteSpace(value.ExternalGroupId) || value.ExternalGroupId.Length > 500)
            throw new ArgumentException("External group id is required and cannot exceed 500 characters.");
        if (value.ExternalGroupPath?.Length > 1000) throw new ArgumentException("External group path cannot exceed 1000 characters.");
        if (value.AccessProfileId == Guid.Empty) throw new ArgumentException("Access profile is required.");
        if (value.Priority is < -10000 or > 10000) throw new ArgumentException("Mapping priority must be between -10000 and 10000.");
        if (string.IsNullOrWhiteSpace(value.UpdatedBy)) throw new ArgumentException("Updating user is required.");
    }

    private static void ValidateExpectedVersion(long? current, long? expected, string entity)
    {
        if (expected.HasValue && expected.Value != (current ?? 0))
            throw new AccessAdministrationConcurrencyException(
                $"{entity} version changed. Expected {expected.Value}, actual {current ?? 0}.");
    }

    private static string? NullIfWhiteSpace(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    [GeneratedRegex("^[a-z0-9][a-z0-9._-]{1,99}$", RegexOptions.CultureInvariant)]
    private static partial Regex ProfileCodePattern();

    private sealed record CurrentProfile(Guid AccessProfileId, long Version, bool IsSystem);
}
