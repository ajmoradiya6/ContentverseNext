using Contentverse.Modules.Tenancy;
using Contentverse.Platform.Deployment;
using Npgsql;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlTenantRepository(NpgsqlDataSource dataSource) : ITenantRepository
{
    public async ValueTask<TenantRecord?> FindByIdAsync(
        string tenantId,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT tenant_id, display_name, deployment_mode, status
            FROM tenants
            WHERE tenant_id = @tenant_id
            """;

        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);

        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        return new TenantRecord(
            reader.GetString(0),
            reader.GetString(1),
            Enum.Parse<DeploymentMode>(reader.GetString(2), ignoreCase: true),
            Enum.Parse<TenantStatus>(reader.GetString(3), ignoreCase: true));
    }
}
