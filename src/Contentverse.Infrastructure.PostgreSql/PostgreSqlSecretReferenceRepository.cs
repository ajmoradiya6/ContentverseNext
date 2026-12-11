using Contentverse.Modules.Configuration;
using Npgsql;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlSecretReferenceRepository(NpgsqlDataSource dataSource) : ISecretReferenceRepository
{
    private static readonly HashSet<string> AllowedProviders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Environment", "EncryptedDatabase", "Vault", "AzureKeyVault", "AwsSecretsManager"
    };

    public async ValueTask<IReadOnlyList<SecretReferenceRecord>> ListAsync(string tenantId, CancellationToken cancellationToken = default)
    {
        const string sql = "SELECT secret_reference, tenant_id, provider, locator, created_at, updated_at FROM secret_references WHERE tenant_id = @tenant_id ORDER BY secret_reference";
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var references = new List<SecretReferenceRecord>();
        while (await reader.ReadAsync(cancellationToken)) references.Add(Read(reader));
        return references;
    }

    public async ValueTask<SecretReferenceRecord> SaveAsync(SaveSecretReferenceCommand value, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(value.SecretReference) || string.IsNullOrWhiteSpace(value.Locator))
            throw new ArgumentException("Secret reference and locator are required.");
        if (!AllowedProviders.Contains(value.Provider))
            throw new ArgumentException("Unsupported secret provider.");

        const string sql = """
            INSERT INTO secret_references (secret_reference, tenant_id, provider, locator)
            VALUES (@secret_reference, @tenant_id, @provider, @locator)
            ON CONFLICT (secret_reference) DO UPDATE SET
                provider = EXCLUDED.provider, locator = EXCLUDED.locator, updated_at = now()
            WHERE secret_references.tenant_id = EXCLUDED.tenant_id
              AND NOT EXISTS (SELECT 1 FROM encrypted_secret_values s
                WHERE s.tenant_id=secret_references.tenant_id AND s.secret_reference=secret_references.secret_reference)
            RETURNING secret_reference, tenant_id, provider, locator, created_at, updated_at
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("secret_reference", value.SecretReference.Trim());
        command.Parameters.AddWithValue("tenant_id", value.TenantId);
        command.Parameters.AddWithValue("provider", AllowedProviders.Single(provider => provider.Equals(value.Provider, StringComparison.OrdinalIgnoreCase)));
        command.Parameters.AddWithValue("locator", value.Locator.Trim());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) throw new InvalidOperationException("Secret reference is unavailable or is managed by credential rotation and cannot be replaced here.");
        return Read(reader);
    }

    private static SecretReferenceRecord Read(NpgsqlDataReader reader) => new(
        reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
        reader.GetFieldValue<DateTimeOffset>(4), reader.GetFieldValue<DateTimeOffset>(5));
}
