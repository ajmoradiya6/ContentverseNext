using Contentverse.Infrastructure.PostgreSql;
using Contentverse.Modules.Repository;
using Npgsql;
using Xunit;

namespace Contentverse.Api.Tests;

public sealed class RepositoryFilingPathPostgreSqlTests
{
    [Fact]
    [Trait("Category", "PostgreSql")]
    public async Task Concurrent_matching_paths_create_one_logical_folder_chain()
    {
        var connectionString = Environment.GetEnvironmentVariable("CONTENTVERSE_TEST_POSTGRESQL");
        if (string.IsNullOrWhiteSpace(connectionString)) return;
        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        await using var candidate = dataSource.CreateCommand("""
            SELECT tenant_id, room_id
            FROM rooms
            WHERE status = 'Active'
            ORDER BY created_at
            LIMIT 1
            """);
        string tenantId;
        Guid roomId;
        await using (var reader = await candidate.ExecuteReaderAsync())
        {
            if (!await reader.ReadAsync()) return;
            tenantId = reader.GetString(0);
            roomId = reader.GetGuid(1);
        }

        var repository = new PostgreSqlRepositoryWorkspaceRepository(dataSource);
        var segment = $"forms-phase0-{Guid.NewGuid():N}";
        RepositoryFolderRecord? first = null;
        try
        {
            var attempts = await Task.WhenAll(
                repository.FindOrCreateFolderPathAsync(new ResolveRepositoryFolderPathCommand(
                    tenantId, roomId, null, [segment], "forms-phase0-test-1")).AsTask(),
                repository.FindOrCreateFolderPathAsync(new ResolveRepositoryFolderPathCommand(
                    tenantId, roomId, null, [segment], "forms-phase0-test-2")).AsTask());

            first = Assert.IsType<RepositoryFolderRecord>(attempts[0]);
            var second = Assert.IsType<RepositoryFolderRecord>(attempts[1]);
            Assert.Equal(first.FolderId, second.FolderId);

            await using var count = dataSource.CreateCommand("""
                SELECT count(*)
                FROM repository_folders
                WHERE tenant_id = @tenant_id AND room_id = @room_id
                  AND parent_folder_id IS NULL AND lower(name) = lower(@name)
                  AND status = 'Active'
                """);
            count.Parameters.AddWithValue("tenant_id", tenantId);
            count.Parameters.AddWithValue("room_id", roomId);
            count.Parameters.AddWithValue("name", segment);
            Assert.Equal(1L, (long)(await count.ExecuteScalarAsync() ?? 0L));
        }
        finally
        {
            if (first is not null)
            {
                await using var cleanup = dataSource.CreateCommand("""
                    DELETE FROM repository_folders
                    WHERE tenant_id = @tenant_id AND room_id = @room_id AND folder_id = @folder_id
                    """);
                cleanup.Parameters.AddWithValue("tenant_id", tenantId);
                cleanup.Parameters.AddWithValue("room_id", roomId);
                cleanup.Parameters.AddWithValue("folder_id", first.FolderId);
                await cleanup.ExecuteNonQueryAsync();
            }
        }
    }
}
