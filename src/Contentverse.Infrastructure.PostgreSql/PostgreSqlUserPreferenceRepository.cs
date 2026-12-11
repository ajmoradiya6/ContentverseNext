using System.Text.Json;
using Contentverse.Modules.Identity;
using Contentverse.Modules.UserPreferences;
using Npgsql;
using NpgsqlTypes;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlUserPreferenceRepository(NpgsqlDataSource dataSource) : IUserPreferenceRepository
{
    public async ValueTask<UserPreferenceSet> ResolveAllAsync(
        ApplicationUser user,
        Guid? roomId,
        CancellationToken cancellationToken = default)
    {
        ValidateTenant(user, user.TenantId);
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var userId = await EnsureCanonicalUserAsync(connection, transaction, user, cancellationToken);
        await ValidateRoomAsync(connection, transaction, user.TenantId, roomId, cancellationToken);

        const string sql = """
            WITH room_context AS (
                SELECT deployment_id
                FROM rooms
                WHERE tenant_id = @tenant_id AND room_id = @room_id
            )
            SELECT definition.setting_key,
                   definition.value_type,
                   COALESCE(user_value.value_json, admin_value.value_json, definition.default_value_json)::text,
                   CASE
                       WHEN user_value.room_id IS NOT NULL THEN 'UserRoom'
                       WHEN user_value.user_preference_value_id IS NOT NULL THEN 'User'
                       WHEN admin_value.scope_type = 'Room' THEN 'Room'
                       WHEN admin_value.scope_type = 'Tenant' THEN 'Tenant'
                       WHEN admin_value.scope_type = 'Deployment' THEN 'Deployment'
                       ELSE 'ProductDefault'
                   END,
                   COALESCE(user_value.version, admin_value.version, 0),
                   COALESCE(user_value.updated_at, admin_value.updated_at)
            FROM configuration_definitions definition
            LEFT JOIN LATERAL (
                SELECT value.user_preference_value_id, value.room_id, value.value_json,
                       value.version, value.updated_at
                FROM user_preference_values value
                WHERE value.tenant_id = @tenant_id
                  AND value.user_id = @user_id
                  AND value.setting_key = definition.setting_key
                  AND (value.room_id IS NULL OR value.room_id = @room_id)
                ORDER BY CASE WHEN value.room_id = @room_id THEN 0 ELSE 1 END
                LIMIT 1
            ) user_value ON true
            LEFT JOIN LATERAL (
                SELECT value.scope_type, value.value_json, value.version, value.updated_at
                FROM configuration_values value
                WHERE value.tenant_id = @tenant_id
                  AND value.setting_key = definition.setting_key
                  AND value.value_json IS NOT NULL
                  AND (
                      (value.scope_type = 'Room' AND value.room_id = @room_id)
                      OR value.scope_type = 'Tenant'
                      OR (value.scope_type = 'Deployment' AND value.deployment_id = (SELECT deployment_id FROM room_context))
                  )
                ORDER BY CASE value.scope_type WHEN 'Room' THEN 0 WHEN 'Tenant' THEN 1 ELSE 2 END
                LIMIT 1
            ) admin_value ON true
            WHERE definition.allow_user_override
              AND COALESCE(user_value.value_json, admin_value.value_json, definition.default_value_json) IS NOT NULL
            ORDER BY definition.section, definition.setting_key
            """;

        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("tenant_id", user.TenantId);
        command.Parameters.AddWithValue("user_id", userId);
        command.Parameters.AddWithValue("room_id", (object?)roomId ?? DBNull.Value);
        var values = new List<ResolvedUserPreference>();
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                values.Add(new ResolvedUserPreference(
                    reader.GetString(0),
                    Enum.Parse<UserPreferenceValueType>(reader.GetString(1), true),
                    ReadRequiredJson(reader.GetString(2)),
                    Enum.Parse<UserPreferenceSource>(reader.GetString(3), true),
                    reader.GetInt64(4),
                    reader.IsDBNull(5) ? null : reader.GetFieldValue<DateTimeOffset>(5)));
            }
        }

        await transaction.CommitAsync(cancellationToken);
        return new UserPreferenceSet(userId, user.TenantId, roomId, values);
    }

    public async ValueTask<ResolvedUserPreference> SaveAsync(
        ApplicationUser user,
        SaveUserPreferenceCommand value,
        CancellationToken cancellationToken = default)
    {
        ValidateTenant(user, value.TenantId);
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var userId = await EnsureCanonicalUserAsync(connection, transaction, user, cancellationToken);
        await ValidateRoomAsync(connection, transaction, value.TenantId, value.RoomId, cancellationToken);
        var definition = await ReadDefinitionAsync(connection, transaction, value.PreferenceKey, value.RoomId, cancellationToken);
        UserPreferenceValueValidator.Validate(definition.ValueType, value.Value, definition.Validation);
        await ValidatePreferenceSemanticsAsync(
            connection, transaction, value.TenantId, value.PreferenceKey, value.Value, cancellationToken);
        var current = await ReadCurrentAsync(connection, transaction, value.TenantId, userId, value.RoomId, value.PreferenceKey, cancellationToken);
        ValidateExpectedVersion(current?.Version, value.ExpectedVersion);

        var id = current?.Id ?? Guid.NewGuid();
        var version = (current?.Version ?? 0) + 1;
        var serializedValue = value.Value.GetRawText();

        if (current is null)
        {
            const string insertSql = """
                INSERT INTO user_preference_values (
                    user_preference_value_id, setting_key, tenant_id, user_id, room_id,
                    value_json, version, updated_by, created_at, updated_at)
                VALUES (@id, @setting_key, @tenant_id, @user_id, @room_id,
                        @value_json, @version, @updated_by, now(), now())
                """;
            await using var insert = new NpgsqlCommand(insertSql, connection, transaction);
            AddValueParameters(insert, id, userId, value, version, serializedValue);
            await insert.ExecuteNonQueryAsync(cancellationToken);
        }
        else
        {
            const string updateSql = """
                UPDATE user_preference_values
                SET value_json = @value_json, version = @version, updated_by = @updated_by, updated_at = now()
                WHERE user_preference_value_id = @id
                """;
            await using var update = new NpgsqlCommand(updateSql, connection, transaction);
            AddValueParameters(update, id, userId, value, version, serializedValue);
            await update.ExecuteNonQueryAsync(cancellationToken);
        }

        await InsertHistoryAsync(
            connection, transaction, id, value.PreferenceKey, value.TenantId, userId, value.RoomId,
            current?.ValueJson, serializedValue, current is null ? "Created" : "Updated", version,
            value.UpdatedBy, cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return new ResolvedUserPreference(
            value.PreferenceKey,
            definition.ValueType,
            value.Value.Clone(),
            value.RoomId is null ? UserPreferenceSource.User : UserPreferenceSource.UserRoom,
            version,
            DateTimeOffset.UtcNow);
    }

    public async ValueTask<bool> ResetAsync(
        ApplicationUser user,
        string tenantId,
        Guid? roomId,
        string preferenceKey,
        long? expectedVersion,
        string changedBy,
        CancellationToken cancellationToken = default)
    {
        ValidateTenant(user, tenantId);
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var userId = await EnsureCanonicalUserAsync(connection, transaction, user, cancellationToken);
        await ValidateRoomAsync(connection, transaction, tenantId, roomId, cancellationToken);
        _ = await ReadDefinitionAsync(connection, transaction, preferenceKey, roomId, cancellationToken);
        var current = await ReadCurrentAsync(connection, transaction, tenantId, userId, roomId, preferenceKey, cancellationToken);

        if (current is null)
        {
            ValidateExpectedVersion(null, expectedVersion);
            await transaction.CommitAsync(cancellationToken);
            return false;
        }

        ValidateExpectedVersion(current.Version, expectedVersion);
        await InsertHistoryAsync(
            connection, transaction, current.Id, preferenceKey, tenantId, userId, roomId,
            current.ValueJson, null, "Reset", current.Version + 1, changedBy, cancellationToken);
        await using var delete = new NpgsqlCommand(
            "DELETE FROM user_preference_values WHERE user_preference_value_id = @id", connection, transaction);
        delete.Parameters.AddWithValue("id", current.Id);
        await delete.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async ValueTask<IReadOnlyList<UserPreferenceHistoryEntry>> GetHistoryAsync(
        ApplicationUser user,
        string tenantId,
        Guid? roomId,
        string preferenceKey,
        int limit,
        CancellationToken cancellationToken = default)
    {
        ValidateTenant(user, tenantId);
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var userId = await EnsureCanonicalUserAsync(connection, transaction, user, cancellationToken);
        await ValidateRoomAsync(connection, transaction, tenantId, roomId, cancellationToken);

        const string sql = """
            SELECT user_preference_history_id, setting_key, room_id,
                   old_value_json::text, new_value_json::text, operation,
                   version, changed_by, changed_at
            FROM user_preference_history
            WHERE tenant_id = @tenant_id AND user_id = @user_id AND setting_key = @setting_key
              AND room_id IS NOT DISTINCT FROM @room_id
            ORDER BY changed_at DESC
            LIMIT @limit
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("user_id", userId);
        command.Parameters.AddWithValue("setting_key", preferenceKey);
        command.Parameters.AddWithValue("room_id", (object?)roomId ?? DBNull.Value);
        command.Parameters.AddWithValue("limit", Math.Clamp(limit, 1, 200));
        var history = new List<UserPreferenceHistoryEntry>();
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                history.Add(new UserPreferenceHistoryEntry(
                    reader.GetGuid(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetGuid(2),
                    ReadNullableJson(reader.IsDBNull(3) ? null : reader.GetString(3)),
                    ReadNullableJson(reader.IsDBNull(4) ? null : reader.GetString(4)),
                    reader.GetString(5), reader.GetInt64(6), reader.GetString(7),
                    reader.GetFieldValue<DateTimeOffset>(8)));
            }
        }

        await transaction.CommitAsync(cancellationToken);
        return history;
    }

    private static async ValueTask<Guid> EnsureCanonicalUserAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        ApplicationUser user,
        CancellationToken cancellationToken)
    {
        if (user.ExternalIdentities.Count == 0)
        {
            throw new ArgumentException("Authenticated user has no external identity to link.");
        }

        foreach (var identity in user.ExternalIdentities)
        {
            const string findSql = """
                SELECT users.user_id
                FROM external_user_identities identity
                JOIN external_identity_providers provider
                  ON provider.provider_id = identity.provider_id AND provider.tenant_id = identity.tenant_id
                JOIN users ON users.user_id = identity.user_id
                WHERE identity.tenant_id = @tenant_id
                  AND identity.provider_id = @provider_id
                  AND identity.provider_subject = @subject
                """;
            await using var find = new NpgsqlCommand(findSql, connection, transaction);
            find.Parameters.AddWithValue("tenant_id", user.TenantId);
            find.Parameters.AddWithValue("provider_id", identity.ProviderId);
            find.Parameters.AddWithValue("subject", identity.Subject);
            var found = await find.ExecuteScalarAsync(cancellationToken);
            if (found is Guid existingUserId)
            {
                return existingUserId;
            }
        }

        foreach (var identity in user.ExternalIdentities)
        {
            await EnsureProviderBelongsToTenantAsync(
                connection, transaction, user.TenantId, identity.ProviderId, cancellationToken);
        }

        var email = user.Email.Trim().ToLowerInvariant();
        Guid userId;
        await using (var findByEmail = new NpgsqlCommand(
                         "SELECT user_id FROM users WHERE tenant_id = @tenant_id AND lower(email) = @email LIMIT 1 FOR UPDATE",
                         connection, transaction))
        {
            findByEmail.Parameters.AddWithValue("tenant_id", user.TenantId);
            findByEmail.Parameters.AddWithValue("email", email);
            var existing = await findByEmail.ExecuteScalarAsync(cancellationToken);
            userId = existing is Guid value ? value : Guid.NewGuid();
        }

        const string userSql = """
            INSERT INTO users (user_id, tenant_id, display_name, email, is_active, created_at, updated_at)
            VALUES (@user_id, @tenant_id, @display_name, @email, @is_active, now(), now())
            ON CONFLICT (tenant_id, email) DO UPDATE
            SET display_name = EXCLUDED.display_name, is_active = EXCLUDED.is_active, updated_at = now()
            RETURNING user_id
            """;
        await using (var saveUser = new NpgsqlCommand(userSql, connection, transaction))
        {
            saveUser.Parameters.AddWithValue("user_id", userId);
            saveUser.Parameters.AddWithValue("tenant_id", user.TenantId);
            saveUser.Parameters.AddWithValue("display_name", user.DisplayName);
            saveUser.Parameters.AddWithValue("email", email);
            saveUser.Parameters.AddWithValue("is_active", user.IsActive);
            userId = (Guid)(await saveUser.ExecuteScalarAsync(cancellationToken)
                ?? throw new InvalidOperationException("Canonical user could not be saved."));
        }

        const string identitySql = """
            INSERT INTO external_user_identities (
                external_identity_id, user_id, tenant_id, provider_id, provider_subject,
                user_principal_name, email, created_at)
            VALUES (@identity_id, @user_id, @tenant_id, @provider_id, @subject, @upn, @email, now())
            ON CONFLICT (tenant_id, provider_id, provider_subject) DO NOTHING
            """;
        foreach (var identity in user.ExternalIdentities)
        {
            await using var saveIdentity = new NpgsqlCommand(identitySql, connection, transaction);
            saveIdentity.Parameters.AddWithValue("identity_id", Guid.NewGuid());
            saveIdentity.Parameters.AddWithValue("user_id", userId);
            saveIdentity.Parameters.AddWithValue("tenant_id", user.TenantId);
            saveIdentity.Parameters.AddWithValue("provider_id", identity.ProviderId);
            saveIdentity.Parameters.AddWithValue("subject", identity.Subject);
            saveIdentity.Parameters.AddWithValue("upn", (object?)identity.UserPrincipalName ?? DBNull.Value);
            saveIdentity.Parameters.AddWithValue("email", (object?)identity.Email ?? DBNull.Value);
            await saveIdentity.ExecuteNonQueryAsync(cancellationToken);
        }

        return userId;
    }

    private static async ValueTask EnsureProviderBelongsToTenantAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        string providerId,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            "SELECT EXISTS (SELECT 1 FROM external_identity_providers WHERE tenant_id = @tenant_id AND provider_id = @provider_id AND is_enabled)",
            connection, transaction);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("provider_id", providerId);
        if (!(bool)(await command.ExecuteScalarAsync(cancellationToken) ?? false))
        {
            throw new ArgumentException($"Identity provider '{providerId}' is not enabled for this tenant.");
        }
    }

    private static async ValueTask ValidateRoomAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid? roomId,
        CancellationToken cancellationToken)
    {
        if (roomId is null)
        {
            return;
        }

        await using var command = new NpgsqlCommand(
            "SELECT EXISTS (SELECT 1 FROM rooms WHERE tenant_id = @tenant_id AND room_id = @room_id AND status = 'Active')",
            connection, transaction);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("room_id", roomId.Value);
        if (!(bool)(await command.ExecuteScalarAsync(cancellationToken) ?? false))
        {
            throw new ArgumentException("Room does not belong to the request tenant or is not active.");
        }
    }

    private static async ValueTask ValidatePreferenceSemanticsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        string preferenceKey,
        JsonElement value,
        CancellationToken cancellationToken)
    {
        if (string.Equals(preferenceKey, "preferences.repository.custom-columns", StringComparison.Ordinal))
        {
            ValidateRepositoryListLayout(value);
            return;
        }

        if (!string.Equals(preferenceKey, "preferences.default-room", StringComparison.Ordinal))
        {
            return;
        }

        if (!Guid.TryParse(value.GetString(), out var defaultRoomId))
        {
            throw new ArgumentException("Default room preference must contain a room UUID.");
        }

        await ValidateRoomAsync(connection, transaction, tenantId, defaultRoomId, cancellationToken);
    }

    private static void ValidateRepositoryListLayout(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Array)
        {
            if (value.GetArrayLength() > 20 || value.EnumerateArray().Any(item =>
                    item.ValueKind != JsonValueKind.String || !Guid.TryParse(item.GetString(), out _)))
                throw new ArgumentException("Repository custom columns must contain at most 20 field UUIDs.");
            return;
        }

        if (value.ValueKind != JsonValueKind.Object ||
            !value.TryGetProperty("version", out var version) || version.ValueKind != JsonValueKind.Number || version.GetInt32() != 1 ||
            !value.TryGetProperty("columns", out var columns) || columns.ValueKind != JsonValueKind.Array || columns.GetArrayLength() > 25)
            throw new ArgumentException("Repository list layout is invalid.");

        var keys = new HashSet<string>(StringComparer.Ordinal);
        var customCount = 0;
        foreach (var column in columns.EnumerateArray())
        {
            if (column.ValueKind != JsonValueKind.Object ||
                !column.TryGetProperty("key", out var keyValue) || keyValue.ValueKind != JsonValueKind.String ||
                !column.TryGetProperty("width", out var widthValue) || widthValue.ValueKind != JsonValueKind.Number ||
                !widthValue.TryGetInt32(out var width) || width is < 72 or > 720)
                throw new ArgumentException("Repository list layout contains an invalid column.");

            var key = keyValue.GetString() ?? "";
            if (!keys.Add(key)) throw new ArgumentException("Repository list layout contains duplicate columns.");
            if (key.StartsWith("field:", StringComparison.Ordinal))
            {
                if (!Guid.TryParse(key["field:".Length..], out _))
                    throw new ArgumentException("Repository list layout contains an invalid field column.");
                customCount++;
            }
            else if (key is not ("system:name" or "system:type" or "system:size" or "system:modified" or "system:status"))
                throw new ArgumentException("Repository list layout contains an unknown system column.");
        }
        if (customCount > 20) throw new ArgumentException("Repository list layout may contain at most 20 custom columns.");
        if (!keys.Contains("system:name")) throw new ArgumentException("Repository list layout must include the Name column.");

        if (!value.TryGetProperty("sort", out var sort) || sort.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return;
        if (sort.ValueKind != JsonValueKind.Object ||
            !sort.TryGetProperty("key", out var sortKey) || sortKey.ValueKind != JsonValueKind.String || !keys.Contains(sortKey.GetString() ?? "") ||
            !sort.TryGetProperty("direction", out var direction) || direction.ValueKind != JsonValueKind.String ||
            direction.GetString() is not ("asc" or "desc"))
            throw new ArgumentException("Repository list layout contains an invalid sort.");
    }

    private static async ValueTask<Definition> ReadDefinitionAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string preferenceKey,
        Guid? roomId,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT value_type, validation_json::text, allow_user_override,
                   allow_user_room_override, is_secret
            FROM configuration_definitions
            WHERE setting_key = @setting_key
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("setting_key", preferenceKey);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            throw new ArgumentException("Unknown preference key.");
        }

        var definition = new Definition(
            Enum.Parse<UserPreferenceValueType>(reader.GetString(0), true),
            ReadRequiredJson(reader.GetString(1)), reader.GetBoolean(2), reader.GetBoolean(3), reader.GetBoolean(4));
        if (!definition.AllowUser || (roomId is not null && !definition.AllowUserRoom) || definition.IsSecret)
        {
            throw new ArgumentException("This setting cannot be stored as a user preference at the requested scope.");
        }

        return definition;
    }

    private static async ValueTask<CurrentValue?> ReadCurrentAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        Guid userId,
        Guid? roomId,
        string preferenceKey,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT user_preference_value_id, value_json::text, version
            FROM user_preference_values
            WHERE tenant_id = @tenant_id AND user_id = @user_id AND setting_key = @setting_key
              AND room_id IS NOT DISTINCT FROM @room_id
            FOR UPDATE
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("user_id", userId);
        command.Parameters.AddWithValue("setting_key", preferenceKey);
        command.Parameters.AddWithValue("room_id", (object?)roomId ?? DBNull.Value);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken)
            ? new CurrentValue(reader.GetGuid(0), reader.GetString(1), reader.GetInt64(2))
            : null;
    }

    private static void ValidateExpectedVersion(long? currentVersion, long? expectedVersion)
    {
        if (currentVersion is null && expectedVersion is not null and not 0)
        {
            throw new UserPreferenceConcurrencyException("Preference does not exist at the expected version.");
        }

        if (currentVersion is not null && expectedVersion is not null && currentVersion != expectedVersion)
        {
            throw new UserPreferenceConcurrencyException(
                $"Preference version changed from {expectedVersion} to {currentVersion}.");
        }
    }

    private static async ValueTask InsertHistoryAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid valueId,
        string preferenceKey,
        string tenantId,
        Guid userId,
        Guid? roomId,
        string? oldValue,
        string? newValue,
        string operation,
        long version,
        string changedBy,
        CancellationToken cancellationToken)
    {
        const string sql = """
            INSERT INTO user_preference_history (
                user_preference_history_id, user_preference_value_id, setting_key,
                tenant_id, user_id, room_id, old_value_json, new_value_json,
                operation, version, changed_by, changed_at)
            VALUES (@history_id, @value_id, @setting_key, @tenant_id, @user_id, @room_id,
                    @old_value, @new_value, @operation, @version, @changed_by, now())
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("history_id", Guid.NewGuid());
        command.Parameters.AddWithValue("value_id", valueId);
        command.Parameters.AddWithValue("setting_key", preferenceKey);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("user_id", userId);
        command.Parameters.AddWithValue("room_id", (object?)roomId ?? DBNull.Value);
        AddJson(command, "old_value", oldValue);
        AddJson(command, "new_value", newValue);
        command.Parameters.AddWithValue("operation", operation);
        command.Parameters.AddWithValue("version", version);
        command.Parameters.AddWithValue("changed_by", changedBy);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static void AddValueParameters(
        NpgsqlCommand command,
        Guid id,
        Guid userId,
        SaveUserPreferenceCommand value,
        long version,
        string serializedValue)
    {
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("setting_key", value.PreferenceKey);
        command.Parameters.AddWithValue("tenant_id", value.TenantId);
        command.Parameters.AddWithValue("user_id", userId);
        command.Parameters.AddWithValue("room_id", (object?)value.RoomId ?? DBNull.Value);
        AddJson(command, "value_json", serializedValue);
        command.Parameters.AddWithValue("version", version);
        command.Parameters.AddWithValue("updated_by", value.UpdatedBy);
    }

    private static void AddJson(NpgsqlCommand command, string name, string? json) =>
        command.Parameters.AddWithValue(name, NpgsqlDbType.Jsonb, (object?)json ?? DBNull.Value);

    private static JsonElement ReadRequiredJson(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static JsonElement? ReadNullableJson(string? json) => json is null ? null : ReadRequiredJson(json);

    private static void ValidateTenant(ApplicationUser user, string tenantId)
    {
        if (!string.Equals(user.TenantId, tenantId, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Authenticated user does not belong to the request tenant.");
        }
    }

    private sealed record Definition(
        UserPreferenceValueType ValueType,
        JsonElement Validation,
        bool AllowUser,
        bool AllowUserRoom,
        bool IsSecret);

    private sealed record CurrentValue(Guid Id, string ValueJson, long Version);
}
