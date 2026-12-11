using Contentverse.Infrastructure.PostgreSql;
using Npgsql;
using Xunit;

namespace Contentverse.Api.Tests;

public sealed class DocumentContentListingPostgreSqlTests
{
    [Fact]
    [Trait("Category", "PostgreSql")]
    public async Task Current_document_listing_excludes_removed_files()
    {
        var connectionString = Environment.GetEnvironmentVariable("CONTENTVERSE_TEST_POSTGRESQL");
        if (string.IsNullOrWhiteSpace(connectionString)) return;
        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        await using var candidate = dataSource.CreateCommand("""
            SELECT item.tenant_id, item.document_id,
                   count(*) FILTER (WHERE item.status = 'Active') AS active_count
            FROM document_content_items item
            GROUP BY item.tenant_id, item.document_id
            HAVING count(*) FILTER (WHERE item.status = 'Active') > 0
               AND count(*) FILTER (WHERE item.status = 'Archived') > 0
            ORDER BY item.document_id
            LIMIT 1
            """);
        string tenantId;
        Guid documentId;
        long activeCount;
        await using (var reader = await candidate.ExecuteReaderAsync())
        {
            if (!await reader.ReadAsync()) return;
            tenantId = reader.GetString(0);
            documentId = reader.GetGuid(1);
            activeCount = reader.GetInt64(2);
        }

        var repository = new PostgreSqlDocumentRepository(dataSource);
        var page = await repository.ListContentItemsAsync(
            tenantId, documentId, null, null, null, 100);

        Assert.Equal(activeCount, page.Total);
        Assert.All(page.Items, item => Assert.Equal("Active", item.Status));
    }
}
