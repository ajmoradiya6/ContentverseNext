using Contentverse.Modules.Configuration;
using Npgsql;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlDeploymentRepository(NpgsqlDataSource dataSource) : IDeploymentRepository
{
    public async ValueTask<IReadOnlyList<DeploymentRecord>> ListAsync(string tenantId, CancellationToken cancellationToken = default)
    {
        const string sql = "SELECT deployment_id, tenant_id, display_name, deployment_mode, status, created_at, updated_at FROM deployments WHERE tenant_id = @tenant_id ORDER BY display_name";
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var deployments = new List<DeploymentRecord>();
        while (await reader.ReadAsync(cancellationToken)) deployments.Add(Read(reader));
        return deployments;
    }

    public async ValueTask<DeploymentRecord> SaveAsync(SaveDeploymentCommand value, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(value.DeploymentId) || string.IsNullOrWhiteSpace(value.DisplayName))
            throw new ArgumentException("Deployment id and display name are required.");
        if (value.DeploymentMode is not ("Saas" or "OnPremises"))
            throw new ArgumentException("Deployment mode must be Saas or OnPremises.");

        const string sql = """
            INSERT INTO deployments (deployment_id, tenant_id, display_name, deployment_mode, status)
            VALUES (@deployment_id, @tenant_id, @display_name, @deployment_mode, @status)
            ON CONFLICT (deployment_id) DO UPDATE SET
                display_name = EXCLUDED.display_name, deployment_mode = EXCLUDED.deployment_mode,
                status = EXCLUDED.status, updated_at = now()
            WHERE deployments.tenant_id = EXCLUDED.tenant_id
            RETURNING deployment_id, tenant_id, display_name, deployment_mode, status, created_at, updated_at
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("deployment_id", value.DeploymentId.Trim());
        command.Parameters.AddWithValue("tenant_id", value.TenantId);
        command.Parameters.AddWithValue("display_name", value.DisplayName.Trim());
        command.Parameters.AddWithValue("deployment_mode", value.DeploymentMode);
        command.Parameters.AddWithValue("status", value.Status.ToString());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) throw new InvalidOperationException("Deployment id belongs to another tenant.");
        return Read(reader);
    }

    private static DeploymentRecord Read(NpgsqlDataReader reader) => new(
        reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
        Enum.Parse<DeploymentStatus>(reader.GetString(4), true), reader.GetFieldValue<DateTimeOffset>(5),
        reader.GetFieldValue<DateTimeOffset>(6));
}
