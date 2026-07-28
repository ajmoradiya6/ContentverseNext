using Contentverse.Modules.Licensing;
using Npgsql;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlTenantEntitlementRepository(NpgsqlDataSource dataSource)
    : ITenantEntitlementRepository
{
    public async ValueTask<TenantEntitlement?> FindActiveEntitlementAsync(
        string tenantId,
        string featureCode,
        DateTimeOffset at,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT tenant_id, feature_code, source, starts_at, expires_at
            FROM tenant_entitlements
            WHERE tenant_id = @tenant_id
              AND feature_code = @feature_code
              AND starts_at <= @at
              AND (expires_at IS NULL OR expires_at > @at)
            """;

        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("feature_code", featureCode);
        command.Parameters.AddWithValue("at", at);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);

        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        return new TenantEntitlement(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetFieldValue<DateTimeOffset>(3),
            await reader.IsDBNullAsync(4, cancellationToken)
                ? null
                : reader.GetFieldValue<DateTimeOffset>(4));
    }
}
