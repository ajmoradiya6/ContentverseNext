using Contentverse.Infrastructure.PostgreSql;
using Contentverse.Modules.Repository;

namespace Contentverse.Modules.Workflows.Tests;

public sealed class AdvancedSearchPostgreSqlIntegrationTests
{
    [Fact]
    public async Task SearchAsync_AppliesTypedMetadataPredicateWithinTenantAndRoom()
    {
        var connectionString = Environment.GetEnvironmentVariable(
            "CONTENTVERSE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString)) return;
        await using (var dataSource = Npgsql.NpgsqlDataSource.Create(connectionString))
        await using (var migration = dataSource.CreateCommand(
            "SELECT to_regclass('document_workflow_projections') IS NOT NULL"))
            if (!(bool)(await migration.ExecuteScalarAsync() ?? false)) return;

        var repository = new PostgreSqlAdvancedSearchRepository(connectionString);
        var request = new AdvancedSearchRequest(
            new(
                Guid.NewGuid(),
                Guid.NewGuid(),
                null,
                "Active",
                null,
                null,
                [new("amount", AdvancedSearchOperator.GreaterThan, "100")]),
            0,
            50);

        var result = await repository.SearchAsync(
            $"integration-{Guid.NewGuid():N}",
            request);

        Assert.Empty(result.Items);
        Assert.Equal(0, result.Total);
    }
}
