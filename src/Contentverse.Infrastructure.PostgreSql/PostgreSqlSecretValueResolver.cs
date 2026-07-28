using Contentverse.Modules.Notifications;
using Npgsql;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlSecretValueResolver(NpgsqlDataSource dataSource) : ISecretValueResolver
{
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
        if (!string.Equals(provider, "Environment", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException($"Secret provider '{provider}' is not configured in this deployment.");

        return Environment.GetEnvironmentVariable(locator);
    }
}
