using Contentverse.Infrastructure.PostgreSql;
using Contentverse.Modules.Repository;
using Npgsql;
using Xunit;

namespace Contentverse.Api.Tests;

public sealed class RepositoryAccessReportPostgreSqlTests
{
    [Fact]
    [Trait("Category", "PostgreSql")]
    public async Task Access_report_executes_against_the_current_schema()
    {
        var connectionString = Environment.GetEnvironmentVariable("CONTENTVERSE_TEST_POSTGRESQL");
        if (string.IsNullOrWhiteSpace(connectionString)) return;

        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        await using var command = dataSource.CreateCommand("""
            SELECT users.tenant_id, users.user_id, rooms.room_id
            FROM users
            JOIN rooms ON rooms.tenant_id = users.tenant_id
            WHERE users.is_active AND rooms.status = 'Active'
            ORDER BY users.tenant_id, users.user_id, rooms.room_id
            LIMIT 1
            """);
        string? tenantId = null;
        Guid userId = default;
        Guid roomId = default;
        await using (var reader = await command.ExecuteReaderAsync())
        {
            if (!await reader.ReadAsync()) return;
            tenantId = reader.GetString(0);
            userId = reader.GetGuid(1);
            roomId = reader.GetGuid(2);
        }

        var repository = new PostgreSqlRepositoryPermissionRepository(dataSource);
        var report = await repository.ExplainUserAccessAsync(tenantId, userId, roomId, null);

        Assert.NotNull(report);
        Assert.Equal(userId, report.UserId);
        Assert.Equal(roomId, report.RoomId);
        Assert.Equal(11, report.Permissions.Count);
        Assert.All(report.Permissions, permission => Assert.False(string.IsNullOrWhiteSpace(permission.Reason)));
        Assert.All(report.Permissions, permission => Assert.Equal(5, permission.Trace?.Count));

        var simulation = await repository.SimulateUserAccessAsync(new(
            tenantId, userId, roomId, null, "NoAccess", null, false));

        Assert.NotNull(simulation);
        Assert.False(simulation.IsPersisted);
        Assert.Equal(0, simulation.AllowedAfter);
        Assert.All(simulation.SimulatedPermissions, permission => Assert.False(permission.Allowed));
        var unchanged = await repository.ExplainUserAccessAsync(tenantId, userId, roomId, null);
        Assert.Equal(report.Permissions.Select(value => value.Allowed), unchanged!.Permissions.Select(value => value.Allowed));

        await using var integrity = dataSource.CreateCommand("""
            SELECT t.tgenabled = 'O'
            FROM pg_trigger t
            WHERE t.tgname = 'trg_repository_assignment_tenant_integrity'
              AND t.tgrelid = 'repository_access_assignments'::regclass
            """);
        Assert.True((bool?)await integrity.ExecuteScalarAsync());
    }
}
