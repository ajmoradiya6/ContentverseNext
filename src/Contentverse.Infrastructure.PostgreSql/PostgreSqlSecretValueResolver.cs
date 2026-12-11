using Contentverse.Modules.Notifications;
using Contentverse.Modules.Configuration;
using Npgsql;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlSecretValueResolver(NpgsqlDataSource dataSource, CredentialEncryption? encryption = null) : ISecretValueResolver, IQuickBooksTokenProvider
{
    public ValueTask<string> GetAccessTokenAsync(string tenantId, string secretReference, HttpClient client, CancellationToken ct = default)
        => new PostgreSqlQuickBooksTokens(dataSource, encryption ?? throw new InvalidOperationException("Credential encryption is not configured."))
            .GetAccessTokenAsync(tenantId, secretReference, client, ct);

    public async ValueTask<string?> ResolveAsync(
        string tenantId, string secretReference, CancellationToken cancellationToken = default)
    {
        const string sql = "SELECT provider, locator FROM secret_references WHERE tenant_id = @tenant_id AND secret_reference = @secret_reference";
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("secret_reference", secretReference);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
            throw new InvalidOperationException("Secret reference was not found for the tenant.");

        var provider = reader.GetString(0);
        var locator = reader.GetString(1);
        await reader.DisposeAsync();
        if (string.Equals(provider, "EncryptedDatabase", StringComparison.OrdinalIgnoreCase))
        {
            await using var value = dataSource.CreateCommand("SELECT protected_value FROM encrypted_secret_values WHERE tenant_id=@tenant AND secret_reference=@reference");
            value.Parameters.AddWithValue("tenant", tenantId);
            value.Parameters.AddWithValue("reference", secretReference);
            var payload = await value.ExecuteScalarAsync(cancellationToken) as string
                ?? throw new InvalidOperationException("Encrypted credential is not configured.");
            return (encryption ?? throw new InvalidOperationException("Credential encryption is not configured.")).Unprotect(tenantId, secretReference, payload);
        }
        if (!string.Equals(provider, "Environment", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException($"Secret provider '{provider}' is not configured in this deployment.");

        return Environment.GetEnvironmentVariable(locator);
    }
}
