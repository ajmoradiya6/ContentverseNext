using System.Text.Json;
using Contentverse.Modules.Configuration;
using Npgsql;
using NpgsqlTypes;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlConfigurationRepository(NpgsqlDataSource dataSource) : IConfigurationRepository
{
    public async ValueTask<IReadOnlyList<ConfigurationDefinitionRecord>> ListDefinitionsAsync(
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT setting_key, section, display_name, description, value_type,
                   allow_deployment_override, allow_tenant_override, allow_room_override,
                   allow_user_override, allow_user_room_override, is_secret,
                   default_value_json::text, validation_json::text
            FROM configuration_definitions
            ORDER BY section, display_name, setting_key
            """;
        await using var command = dataSource.CreateCommand(sql);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var definitions = new List<ConfigurationDefinitionRecord>();
        while (await reader.ReadAsync(cancellationToken))
        {
            definitions.Add(new ConfigurationDefinitionRecord(
                reader.GetString(0), reader.GetString(1), reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                Enum.Parse<ConfigurationValueType>(reader.GetString(4), true),
                reader.GetBoolean(5), reader.GetBoolean(6), reader.GetBoolean(7),
                reader.GetBoolean(8), reader.GetBoolean(9), reader.GetBoolean(10),
                PostgreSqlJson.ReadNullable(reader.IsDBNull(11) ? null : reader.GetString(11)),
                PostgreSqlJson.ReadNullable(reader.GetString(12))!.Value));
        }
        return definitions;
    }

    public async ValueTask<ResolvedConfigurationValue?> ResolveAsync(
        string tenantId, string? deploymentId, Guid? roomId, string settingKey,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT d.value_type,
                   COALESCE(v.value_json, d.default_value_json)::text,
                   v.secret_reference, v.scope_type, COALESCE(v.version, 0), v.updated_at
            FROM configuration_definitions d
            LEFT JOIN LATERAL (
                SELECT value_json, secret_reference, scope_type, version, updated_at
                FROM configuration_values
                WHERE tenant_id = @tenant_id AND setting_key = d.setting_key
                  AND (
                    (scope_type = 'Room' AND room_id = @room_id)
                    OR (scope_type = 'Tenant')
                    OR (scope_type = 'Deployment' AND deployment_id = @deployment_id)
                  )
                ORDER BY CASE scope_type WHEN 'Room' THEN 1 WHEN 'Tenant' THEN 2 ELSE 3 END
                LIMIT 1
            ) v ON true
            WHERE d.setting_key = @setting_key
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("deployment_id", (object?)deploymentId ?? DBNull.Value);
        command.Parameters.AddWithValue("room_id", (object?)roomId ?? DBNull.Value);
        command.Parameters.AddWithValue("setting_key", settingKey);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        return new ResolvedConfigurationValue(
            settingKey,
            Enum.Parse<ConfigurationValueType>(reader.GetString(0), true),
            PostgreSqlJson.ReadNullable(reader.IsDBNull(1) ? null : reader.GetString(1)),
            reader.IsDBNull(2) ? null : reader.GetString(2),
            reader.IsDBNull(3) ? null : Enum.Parse<ConfigurationScope>(reader.GetString(3), true),
            reader.GetInt64(4),
            reader.IsDBNull(5) ? null : reader.GetFieldValue<DateTimeOffset>(5));
    }

    public async ValueTask<ResolvedConfigurationValue> SaveAsync(
        SaveConfigurationValueCommand value,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        var definition = await ReadAndValidateDefinitionAsync(connection, transaction, value, cancellationToken);
        await ValidateScopeOwnershipAsync(connection, transaction, value, cancellationToken);
        var current = await ReadCurrentAsync(connection, transaction, value, cancellationToken);
        var currentVersion = current?.Version ?? 0;
        if (value.ExpectedVersion.HasValue && value.ExpectedVersion.Value != currentVersion)
            throw new ConfigurationConcurrencyException($"Configuration version changed. Expected {value.ExpectedVersion.Value}, actual {currentVersion}.");

        var id = current?.Id ?? Guid.NewGuid();
        var nextVersion = currentVersion + 1;
        var valueJson = value.Value?.GetRawText();

        if (current is null)
        {
            const string insertSql = """
                INSERT INTO configuration_values (
                    configuration_value_id, setting_key, tenant_id, scope_type, deployment_id, room_id,
                    value_json, secret_reference, version, updated_by)
                VALUES (@id, @setting_key, @tenant_id, @scope, @deployment_id, @room_id,
                        @value_json, @secret_reference, @version, @updated_by)
                """;
            await using var insert = new NpgsqlCommand(insertSql, connection, transaction);
            AddValueParameters(insert, value, id, nextVersion, valueJson);
            await insert.ExecuteNonQueryAsync(cancellationToken);
        }
        else
        {
            const string updateSql = """
                UPDATE configuration_values
                SET value_json = @value_json, secret_reference = @secret_reference,
                    version = @version, updated_by = @updated_by, updated_at = now()
                WHERE configuration_value_id = @id
                """;
            await using var update = new NpgsqlCommand(updateSql, connection, transaction);
            AddValueParameters(update, value, id, nextVersion, valueJson);
            await update.ExecuteNonQueryAsync(cancellationToken);
        }

        const string historySql = """
            INSERT INTO configuration_history (
                configuration_history_id, configuration_value_id, setting_key, tenant_id, scope_type,
                deployment_id, room_id, old_value_json, new_value_json, old_secret_reference,
                new_secret_reference, version, changed_by)
            VALUES (@history_id, @id, @setting_key, @tenant_id, @scope, @deployment_id, @room_id,
                    @old_value, @new_value, @old_secret, @new_secret, @version, @changed_by)
            """;
        await using (var history = new NpgsqlCommand(historySql, connection, transaction))
        {
            history.Parameters.AddWithValue("history_id", Guid.NewGuid());
            history.Parameters.AddWithValue("id", id);
            history.Parameters.AddWithValue("setting_key", value.SettingKey);
            history.Parameters.AddWithValue("tenant_id", value.TenantId);
            history.Parameters.AddWithValue("scope", value.Scope.ToString());
            history.Parameters.AddWithValue("deployment_id", (object?)value.DeploymentId ?? DBNull.Value);
            history.Parameters.AddWithValue("room_id", (object?)value.RoomId ?? DBNull.Value);
            AddJson(history, "old_value", current?.ValueJson);
            AddJson(history, "new_value", valueJson);
            history.Parameters.AddWithValue("old_secret", (object?)current?.SecretReference ?? DBNull.Value);
            history.Parameters.AddWithValue("new_secret", (object?)value.SecretReference ?? DBNull.Value);
            history.Parameters.AddWithValue("version", nextVersion);
            history.Parameters.AddWithValue("changed_by", value.UpdatedBy);
            await history.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return new ResolvedConfigurationValue(
            value.SettingKey, definition.ValueType, value.Value?.Clone(), value.SecretReference,
            value.Scope, nextVersion, DateTimeOffset.UtcNow);
    }

    public async ValueTask<IReadOnlyList<ConfigurationHistoryEntry>> GetHistoryAsync(
        string tenantId, string settingKey, int limit, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT configuration_history_id, setting_key, scope_type, deployment_id, room_id,
                   old_value_json::text, new_value_json::text, old_secret_reference,
                   new_secret_reference, version, changed_by, changed_at
            FROM configuration_history
            WHERE tenant_id = @tenant_id AND setting_key = @setting_key
            ORDER BY changed_at DESC LIMIT @limit
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("setting_key", settingKey);
        command.Parameters.AddWithValue("limit", Math.Clamp(limit, 1, 200));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var result = new List<ConfigurationHistoryEntry>();
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(new ConfigurationHistoryEntry(
                reader.GetGuid(0), reader.GetString(1), Enum.Parse<ConfigurationScope>(reader.GetString(2), true),
                reader.IsDBNull(3) ? null : reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetGuid(4),
                PostgreSqlJson.ReadNullable(reader.IsDBNull(5) ? null : reader.GetString(5)),
                PostgreSqlJson.ReadNullable(reader.IsDBNull(6) ? null : reader.GetString(6)),
                reader.IsDBNull(7) ? null : reader.GetString(7), reader.IsDBNull(8) ? null : reader.GetString(8),
                reader.GetInt64(9), reader.GetString(10), reader.GetFieldValue<DateTimeOffset>(11)));
        }
        return result;
    }

    public async ValueTask<bool> ResetAsync(
        ResetConfigurationValueCommand value,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var lookup = new SaveConfigurationValueCommand(
            value.SettingKey, value.TenantId, value.Scope, value.DeploymentId, value.RoomId,
            Value: null, SecretReference: null, value.ExpectedVersion, value.ChangedBy);
        await ValidateScopeOwnershipAsync(connection, transaction, lookup, cancellationToken);
        var current = await ReadCurrentAsync(connection, transaction, lookup, cancellationToken);
        if (current is null)
        {
            if (value.ExpectedVersion is not null and not 0)
                throw new ConfigurationConcurrencyException("Configuration override does not exist at the expected version.");
            await transaction.CommitAsync(cancellationToken);
            return false;
        }
        if (value.ExpectedVersion.HasValue && value.ExpectedVersion.Value != current.Version)
            throw new ConfigurationConcurrencyException(
                $"Configuration version changed. Expected {value.ExpectedVersion.Value}, actual {current.Version}.");

        const string historySql = """
            INSERT INTO configuration_history (
                configuration_history_id, configuration_value_id, setting_key, tenant_id, scope_type,
                deployment_id, room_id, old_value_json, new_value_json, old_secret_reference,
                new_secret_reference, version, changed_by)
            VALUES (@history_id, @id, @setting_key, @tenant_id, @scope, @deployment_id, @room_id,
                    @old_value, NULL, @old_secret, NULL, @version, @changed_by)
            """;
        await using (var history = new NpgsqlCommand(historySql, connection, transaction))
        {
            history.Parameters.AddWithValue("history_id", Guid.NewGuid());
            history.Parameters.AddWithValue("id", current.Id);
            history.Parameters.AddWithValue("setting_key", value.SettingKey);
            history.Parameters.AddWithValue("tenant_id", value.TenantId);
            history.Parameters.AddWithValue("scope", value.Scope.ToString());
            history.Parameters.AddWithValue("deployment_id", (object?)value.DeploymentId ?? DBNull.Value);
            history.Parameters.AddWithValue("room_id", (object?)value.RoomId ?? DBNull.Value);
            AddJson(history, "old_value", current.ValueJson);
            history.Parameters.AddWithValue("old_secret", (object?)current.SecretReference ?? DBNull.Value);
            history.Parameters.AddWithValue("version", current.Version + 1);
            history.Parameters.AddWithValue("changed_by", value.ChangedBy);
            await history.ExecuteNonQueryAsync(cancellationToken);
        }

        await using (var delete = new NpgsqlCommand(
                         "DELETE FROM configuration_values WHERE configuration_value_id = @id", connection, transaction))
        {
            delete.Parameters.AddWithValue("id", current.Id);
            await delete.ExecuteNonQueryAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    private static async ValueTask<(ConfigurationValueType ValueType, bool IsSecret)> ReadAndValidateDefinitionAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, SaveConfigurationValueCommand value, CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT value_type, is_secret, allow_deployment_override, allow_tenant_override,
                   allow_room_override, validation_json::text
            FROM configuration_definitions WHERE setting_key = @setting_key
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("setting_key", value.SettingKey);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) throw new ArgumentException("Unknown configuration setting key.");
        var valueType = Enum.Parse<ConfigurationValueType>(reader.GetString(0), true);
        var isSecret = reader.GetBoolean(1);
        var allowed = value.Scope switch { ConfigurationScope.Deployment => reader.GetBoolean(2), ConfigurationScope.Tenant => reader.GetBoolean(3), _ => reader.GetBoolean(4) };
        if (!allowed) throw new ArgumentException($"{value.Scope} overrides are not allowed for this setting.");
        if (isSecret != (value.SecretReference is not null) || isSecret == (value.Value is not null))
            throw new ArgumentException(isSecret ? "Secret settings require a secret reference and no inline value." : "Non-secret settings require an inline value and no secret reference.");
        if (value.Value is { } json)
        {
            using var validation = JsonDocument.Parse(reader.GetString(5));
            ConfigurationValueValidator.Validate(valueType, json, validation.RootElement);
        }
        return (valueType, isSecret);
    }

    private static async ValueTask ValidateScopeOwnershipAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, SaveConfigurationValueCommand value, CancellationToken cancellationToken)
    {
        if (value.Scope == ConfigurationScope.Tenant && (value.DeploymentId is not null || value.RoomId is not null))
            throw new ArgumentException("Tenant scope cannot include deploymentId or roomId.");
        if (value.Scope == ConfigurationScope.Deployment && (value.DeploymentId is null || value.RoomId is not null))
            throw new ArgumentException("Deployment scope requires only deploymentId.");
        if (value.Scope == ConfigurationScope.Room && (value.RoomId is null || value.DeploymentId is not null))
            throw new ArgumentException("Room scope requires only roomId.");
        if (value.Scope == ConfigurationScope.Tenant) return;

        var sql = value.Scope == ConfigurationScope.Deployment
            ? "SELECT EXISTS (SELECT 1 FROM deployments WHERE tenant_id = @tenant_id AND deployment_id = @scope_id)"
            : "SELECT EXISTS (SELECT 1 FROM rooms WHERE tenant_id = @tenant_id AND room_id = @room_id)";
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("tenant_id", value.TenantId);
        if (value.Scope == ConfigurationScope.Deployment) command.Parameters.AddWithValue("scope_id", value.DeploymentId!);
        else command.Parameters.AddWithValue("room_id", value.RoomId!.Value);
        if (!(bool)(await command.ExecuteScalarAsync(cancellationToken) ?? false))
            throw new ArgumentException("Configuration scope does not belong to the request tenant.");
    }

    private static async ValueTask<CurrentValue?> ReadCurrentAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, SaveConfigurationValueCommand value, CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT configuration_value_id, value_json::text, secret_reference, version
            FROM configuration_values
            WHERE tenant_id = @tenant_id AND setting_key = @setting_key AND scope_type = @scope
              AND ((@scope = 'Tenant') OR (@scope = 'Deployment' AND deployment_id = @deployment_id)
                   OR (@scope = 'Room' AND room_id = @room_id))
            FOR UPDATE
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("tenant_id", value.TenantId);
        command.Parameters.AddWithValue("setting_key", value.SettingKey);
        command.Parameters.AddWithValue("scope", value.Scope.ToString());
        command.Parameters.AddWithValue("deployment_id", (object?)value.DeploymentId ?? DBNull.Value);
        command.Parameters.AddWithValue("room_id", (object?)value.RoomId ?? DBNull.Value);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken)
            ? new CurrentValue(reader.GetGuid(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2), reader.GetInt64(3))
            : null;
    }

    private static void AddValueParameters(NpgsqlCommand command, SaveConfigurationValueCommand value, Guid id, long version, string? json)
    {
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("setting_key", value.SettingKey);
        command.Parameters.AddWithValue("tenant_id", value.TenantId);
        command.Parameters.AddWithValue("scope", value.Scope.ToString());
        command.Parameters.AddWithValue("deployment_id", (object?)value.DeploymentId ?? DBNull.Value);
        command.Parameters.AddWithValue("room_id", (object?)value.RoomId ?? DBNull.Value);
        AddJson(command, "value_json", json);
        command.Parameters.AddWithValue("secret_reference", (object?)value.SecretReference ?? DBNull.Value);
        command.Parameters.AddWithValue("version", version);
        command.Parameters.AddWithValue("updated_by", value.UpdatedBy);
    }

    private static void AddJson(NpgsqlCommand command, string name, string? json) =>
        command.Parameters.AddWithValue(name, NpgsqlDbType.Jsonb, (object?)json ?? DBNull.Value);

    private sealed record CurrentValue(Guid Id, string? ValueJson, string? SecretReference, long Version);
}
