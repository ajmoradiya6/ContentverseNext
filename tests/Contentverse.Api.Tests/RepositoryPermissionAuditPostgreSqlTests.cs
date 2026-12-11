using Contentverse.Infrastructure.PostgreSql;
using Npgsql;
using Xunit;

namespace Contentverse.Api.Tests;

public sealed class RepositoryPermissionAuditPostgreSqlTests
{
    [Fact]
    [Trait("Category", "PostgreSql")]
    public async Task Permission_history_filters_execute_against_the_current_schema()
    {
        var connectionString = Environment.GetEnvironmentVariable("CONTENTVERSE_TEST_POSTGRESQL");
        if (string.IsNullOrWhiteSpace(connectionString)) return;
        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        await using var command = dataSource.CreateCommand("SELECT tenant_id FROM tenants ORDER BY tenant_id LIMIT 1");
        var tenantId = (string?)await command.ExecuteScalarAsync();
        if (tenantId is null) return;

        var audit = new PostgreSqlAuditTrail(dataSource);
        var page = await audit.ListRepositoryPermissionHistoryAsync(
            tenantId, null, null, DateTimeOffset.UtcNow.AddYears(-10), DateTimeOffset.UtcNow.AddDays(1), 0, 50);

        Assert.InRange(page.Items.Count, 0, 50);
        Assert.True(page.Total >= page.Items.Count);
        Assert.All(page.Items, item => Assert.StartsWith("repository_", item.Action));
    }
}
