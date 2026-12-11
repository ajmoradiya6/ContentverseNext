using Contentverse.Infrastructure.PostgreSql;
using Contentverse.Modules.Identity;
using Npgsql;
using Xunit;

namespace Contentverse.Api.Tests;

public sealed class DirectorySynchronizationPostgreSqlTests
{
    [Fact]
    [Trait("Category", "PostgreSql")]
    public async Task Complete_snapshots_apply_group_and_missing_user_lifecycle()
    {
        var connectionString = Environment.GetEnvironmentVariable("CONTENTVERSE_TEST_POSTGRESQL");
        if (string.IsNullOrWhiteSpace(connectionString)) return;
        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        string? tenantId;
        await using (var tenant = dataSource.CreateCommand("SELECT tenant_id FROM tenants WHERE status = 'Active' ORDER BY tenant_id LIMIT 1"))
            tenantId = await tenant.ExecuteScalarAsync() as string;
        if (tenantId is null) return;
        var suffix = Guid.NewGuid().ToString("N");
        var providerId = $"integration-directory-{suffix}";
        var email = $"directory-{suffix}@example.test";
        Guid? userId = null;
        try
        {
            await using (var provider = dataSource.CreateCommand("""
                INSERT INTO external_identity_providers
                    (provider_id, tenant_id, provider_type, display_name, authority_url,
                     metadata_json, is_enabled, version, updated_by)
                VALUES (@provider_id, @tenant_id, 'Keycloak', 'Integration directory',
                        'https://identity.example.test', '{}'::jsonb, true, 1, 'integration-test')
                """))
            {
                provider.Parameters.AddWithValue("provider_id", providerId);
                provider.Parameters.AddWithValue("tenant_id", tenantId);
                await provider.ExecuteNonQueryAsync();
            }
            var repository = new PostgreSqlDirectorySynchronizationRepository(dataSource);
            var policy = await repository.SavePolicyAsync(new(tenantId, providerId, true,
                "Suspend", 0, true, true, 0, "integration-test"));
            Assert.True(policy.IsEnabled);
            var first = await repository.ApplySnapshotAsync(new(tenantId, providerId, "integration-test",
                true, [new("subject-1", "Directory User", email, true, ["HR", "Contributors"])], "integration-test"));
            Assert.Equal(1, first.CreatedUsers);
            Assert.Equal(2, first.GroupMemberships);
            await using (var read = dataSource.CreateCommand("SELECT user_id, is_active FROM users WHERE tenant_id = @tenant_id AND email = @email"))
            {
                read.Parameters.AddWithValue("tenant_id", tenantId); read.Parameters.AddWithValue("email", email);
                await using var reader = await read.ExecuteReaderAsync(); Assert.True(await reader.ReadAsync());
                userId = reader.GetGuid(0); Assert.True(reader.GetBoolean(1));
            }
            var missing = await repository.ApplySnapshotAsync(new(tenantId, providerId, "integration-test", true, [], "integration-test"));
            Assert.Equal(1, missing.SuspendedUsers);
            var returning = await repository.ApplySnapshotAsync(new(tenantId, providerId, "integration-test",
                false, [new("subject-1", "Directory User Returned", email, true, ["HR"])], "integration-test"));
            Assert.Equal(1, returning.ReactivatedUsers);
            Assert.Equal(3, (await repository.ListRunsAsync(tenantId, providerId, 10)).Count);
        }
        finally
        {
            if (userId is Guid id)
            {
                await using var groups = dataSource.CreateCommand("DELETE FROM repository_user_external_groups WHERE tenant_id = @tenant_id AND user_id = @user_id");
                groups.Parameters.AddWithValue("tenant_id", tenantId); groups.Parameters.AddWithValue("user_id", id); await groups.ExecuteNonQueryAsync();
                await using var identities = dataSource.CreateCommand("DELETE FROM external_user_identities WHERE tenant_id = @tenant_id AND user_id = @user_id");
                identities.Parameters.AddWithValue("tenant_id", tenantId); identities.Parameters.AddWithValue("user_id", id); await identities.ExecuteNonQueryAsync();
                await using var user = dataSource.CreateCommand("DELETE FROM users WHERE tenant_id = @tenant_id AND user_id = @user_id");
                user.Parameters.AddWithValue("tenant_id", tenantId); user.Parameters.AddWithValue("user_id", id); await user.ExecuteNonQueryAsync();
            }
            await using var provider = dataSource.CreateCommand("DELETE FROM external_identity_providers WHERE tenant_id = @tenant_id AND provider_id = @provider_id");
            provider.Parameters.AddWithValue("tenant_id", tenantId); provider.Parameters.AddWithValue("provider_id", providerId); await provider.ExecuteNonQueryAsync();
        }
    }
}
