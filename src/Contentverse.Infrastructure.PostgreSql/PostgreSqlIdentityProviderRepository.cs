using System.Text.Json;
using System.Text.RegularExpressions;
using Contentverse.Modules.Identity;
using Npgsql;
using NpgsqlTypes;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed partial class PostgreSqlIdentityProviderRepository(NpgsqlDataSource dataSource)
    : IIdentityProviderRepository
{
    public async ValueTask<IReadOnlyList<IdentityProviderRecord>> ListAsync(
        string tenantId,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT provider_id, tenant_id, provider_type, display_name, authority_url,
                   client_id, client_secret_reference, metadata_json::text, is_enabled,
                   version, updated_by, created_at, updated_at
            FROM external_identity_providers
            WHERE tenant_id = @tenant_id
            ORDER BY display_name, provider_id
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var providers = new List<IdentityProviderRecord>();
        while (await reader.ReadAsync(cancellationToken))
        {
            providers.Add(ReadProvider(reader));
        }
        return providers;
    }

    public async ValueTask<IdentityProviderRecord> SaveAsync(
        SaveIdentityProviderCommand value,
        CancellationToken cancellationToken = default)
    {
        Validate(value);
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await ValidateSecretReferenceAsync(connection, transaction, value, cancellationToken);
        var current = await ReadCurrentAsync(connection, transaction, value.TenantId, value.ProviderId, cancellationToken);
        var currentVersion = current?.Version ?? 0;
        if (value.ExpectedVersion.HasValue && value.ExpectedVersion.Value != currentVersion)
        {
            throw new IdentityProviderConcurrencyException(
                $"Identity provider version changed. Expected {value.ExpectedVersion.Value}, actual {currentVersion}.");
        }

        var version = currentVersion + 1;
        const string sql = """
            INSERT INTO external_identity_providers (
                provider_id, tenant_id, provider_type, display_name, authority_url,
                client_id, client_secret_reference, metadata_json, is_enabled,
                version, updated_by, created_at, updated_at)
            VALUES (@provider_id, @tenant_id, @provider_type, @display_name, @authority_url,
                    @client_id, @client_secret_reference, @metadata_json, @is_enabled,
                    @version, @updated_by, now(), now())
            ON CONFLICT (tenant_id, provider_id) DO UPDATE SET
                provider_type = EXCLUDED.provider_type,
                display_name = EXCLUDED.display_name,
                authority_url = EXCLUDED.authority_url,
                client_id = EXCLUDED.client_id,
                client_secret_reference = EXCLUDED.client_secret_reference,
                metadata_json = EXCLUDED.metadata_json,
                is_enabled = EXCLUDED.is_enabled,
                version = EXCLUDED.version,
                updated_by = EXCLUDED.updated_by,
                updated_at = now()
            RETURNING provider_id, tenant_id, provider_type, display_name, authority_url,
                      client_id, client_secret_reference, metadata_json::text, is_enabled,
                      version, updated_by, created_at, updated_at
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        AddParameters(command, value, version);
        IdentityProviderRecord saved;
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            if (!await reader.ReadAsync(cancellationToken))
            {
                throw new InvalidOperationException("Identity provider could not be saved.");
            }
            saved = ReadProvider(reader);
        }

        const string historySql = """
            INSERT INTO external_identity_provider_history (
                external_identity_provider_history_id, tenant_id, provider_id, provider_type,
                display_name, authority_url, client_id, client_secret_reference, metadata_json,
                is_enabled, version, changed_by, changed_at)
            VALUES (@history_id, @tenant_id, @provider_id, @provider_type, @display_name,
                    @authority_url, @client_id, @client_secret_reference, @metadata_json,
                    @is_enabled, @version, @updated_by, now())
            """;
        await using (var history = new NpgsqlCommand(historySql, connection, transaction))
        {
            history.Parameters.AddWithValue("history_id", Guid.NewGuid());
            AddParameters(history, value, version);
            await history.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return saved;
    }

    public async ValueTask<IReadOnlyList<IdentityProviderHistoryEntry>> GetHistoryAsync(
        string tenantId,
        string providerId,
        int limit,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT external_identity_provider_history_id, provider_id, provider_type, display_name,
                   authority_url, client_id, client_secret_reference, metadata_json::text,
                   is_enabled, version, changed_by, changed_at
            FROM external_identity_provider_history
            WHERE tenant_id = @tenant_id AND provider_id = @provider_id
            ORDER BY changed_at DESC
            LIMIT @limit
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("provider_id", providerId);
        command.Parameters.AddWithValue("limit", Math.Clamp(limit, 1, 200));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var history = new List<IdentityProviderHistoryEntry>();
        while (await reader.ReadAsync(cancellationToken))
        {
            history.Add(new IdentityProviderHistoryEntry(
                reader.GetGuid(0), reader.GetString(1), ParseType(reader.GetString(2)), reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4), reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.IsDBNull(6) ? null : reader.GetString(6), ReadJson(reader.GetString(7)),
                reader.GetBoolean(8), reader.GetInt64(9), reader.GetString(10),
                reader.GetFieldValue<DateTimeOffset>(11)));
        }
        return history;
    }

    private static void Validate(SaveIdentityProviderCommand value)
    {
        if (!ProviderIdPattern().IsMatch(value.ProviderId))
        {
            throw new ArgumentException("Provider id must use 2-100 lowercase letters, numbers, dots, underscores, or hyphens.");
        }
        if (string.IsNullOrWhiteSpace(value.DisplayName) || value.DisplayName.Trim().Length > 200)
        {
            throw new ArgumentException("Provider display name is required and cannot exceed 200 characters.");
        }
        if (value.Type != ExternalIdentityProviderType.Keycloak)
        {
            throw new ArgumentException("Contentverse accepts Keycloak as its only identity provider gateway.");
        }
        if (string.IsNullOrWhiteSpace(value.AuthorityUrl))
        {
            throw new ArgumentException("Authority URL is required for Keycloak.");
        }
        if (!string.IsNullOrWhiteSpace(value.AuthorityUrl) &&
            (!Uri.TryCreate(value.AuthorityUrl, UriKind.Absolute, out var authority) ||
             authority.Scheme is not ("http" or "https" or "ldap" or "ldaps")))
        {
            throw new ArgumentException("Authority URL must be an absolute HTTP, HTTPS, LDAP, or LDAPS URI.");
        }
        if (value.Metadata.ValueKind != JsonValueKind.Object || value.Metadata.GetRawText().Length > 32768)
        {
            throw new ArgumentException("Provider metadata must be a JSON object no larger than 32 KB.");
        }
        RejectSecretMetadata(value.Metadata);
    }

    private static void RejectSecretMetadata(JsonElement metadata)
    {
        if (metadata.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in metadata.EnumerateArray())
            {
                if (item.ValueKind is JsonValueKind.Object or JsonValueKind.Array) RejectSecretMetadata(item);
            }
            return;
        }

        foreach (var property in metadata.EnumerateObject())
        {
            if (property.Name.Contains("password", StringComparison.OrdinalIgnoreCase) ||
                property.Name.Contains("secret", StringComparison.OrdinalIgnoreCase) ||
                property.Name.Contains("token", StringComparison.OrdinalIgnoreCase) ||
                property.Name.Contains("privatekey", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("Provider metadata cannot contain credentials; use clientSecretReference.");
            }
            if (property.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
            {
                RejectSecretMetadata(property.Value);
            }
        }
    }

    private static async ValueTask ValidateSecretReferenceAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        SaveIdentityProviderCommand value,
        CancellationToken cancellationToken)
    {
        if (value.ClientSecretReference is null)
        {
            return;
        }
        await using var command = new NpgsqlCommand(
            "SELECT EXISTS (SELECT 1 FROM secret_references WHERE tenant_id = @tenant_id AND secret_reference = @secret_reference)",
            connection, transaction);
        command.Parameters.AddWithValue("tenant_id", value.TenantId);
        command.Parameters.AddWithValue("secret_reference", value.ClientSecretReference);
        if (!(bool)(await command.ExecuteScalarAsync(cancellationToken) ?? false))
        {
            throw new ArgumentException("Client secret reference does not belong to the request tenant.");
        }
    }

    private static async ValueTask<CurrentProvider?> ReadCurrentAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tenantId,
        string providerId,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            "SELECT version FROM external_identity_providers WHERE tenant_id = @tenant_id AND provider_id = @provider_id FOR UPDATE",
            connection, transaction);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("provider_id", providerId);
        var version = await command.ExecuteScalarAsync(cancellationToken);
        return version is long value ? new CurrentProvider(value) : null;
    }

    private static void AddParameters(NpgsqlCommand command, SaveIdentityProviderCommand value, long version)
    {
        command.Parameters.AddWithValue("provider_id", value.ProviderId);
        command.Parameters.AddWithValue("tenant_id", value.TenantId);
        command.Parameters.AddWithValue("provider_type", value.Type.ToString());
        command.Parameters.AddWithValue("display_name", value.DisplayName.Trim());
        command.Parameters.AddWithValue("authority_url", (object?)NullIfWhiteSpace(value.AuthorityUrl) ?? DBNull.Value);
        command.Parameters.AddWithValue("client_id", (object?)NullIfWhiteSpace(value.ClientId) ?? DBNull.Value);
        command.Parameters.AddWithValue("client_secret_reference", (object?)value.ClientSecretReference ?? DBNull.Value);
        command.Parameters.AddWithValue("metadata_json", NpgsqlDbType.Jsonb, value.Metadata.GetRawText());
        command.Parameters.AddWithValue("is_enabled", value.IsEnabled);
        command.Parameters.AddWithValue("version", version);
        command.Parameters.AddWithValue("updated_by", value.UpdatedBy);
    }

    private static IdentityProviderRecord ReadProvider(NpgsqlDataReader reader) => new(
        reader.GetString(0), reader.GetString(1), ParseType(reader.GetString(2)), reader.GetString(3),
        reader.IsDBNull(4) ? null : reader.GetString(4), reader.IsDBNull(5) ? null : reader.GetString(5),
        reader.IsDBNull(6) ? null : reader.GetString(6), ReadJson(reader.GetString(7)),
        reader.GetBoolean(8), reader.GetInt64(9), reader.GetString(10),
        reader.GetFieldValue<DateTimeOffset>(11), reader.GetFieldValue<DateTimeOffset>(12));

    private static ExternalIdentityProviderType ParseType(string value) =>
        Enum.Parse<ExternalIdentityProviderType>(value, true);

    private static JsonElement ReadJson(string value)
    {
        using var document = JsonDocument.Parse(value);
        return document.RootElement.Clone();
    }

    private static string? NullIfWhiteSpace(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    [GeneratedRegex("^[a-z0-9][a-z0-9._-]{1,99}$", RegexOptions.CultureInvariant)]
    private static partial Regex ProviderIdPattern();

    private sealed record CurrentProvider(long Version);
}
