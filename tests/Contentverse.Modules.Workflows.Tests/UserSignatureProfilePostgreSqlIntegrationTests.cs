using Contentverse.Infrastructure.PostgreSql;
using Contentverse.Modules.Repository;
using Npgsql;

namespace Contentverse.Modules.Workflows.Tests;

public sealed class UserSignatureProfilePostgreSqlIntegrationTests
{
    [Fact]
    public async Task Profile_assets_are_user_scoped_concurrent_and_independent()
    {
        var connectionString = Environment.GetEnvironmentVariable("CONTENTVERSE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString)) return;
        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        var tenantId = $"signature-profile-{Guid.NewGuid():N}";
        var userId = Guid.NewGuid();
        await SeedAsync(dataSource, tenantId, userId);
        try
        {
            var repository = new PostgreSqlUserSignatureProfileRepository(dataSource);
            var signature = Stored(Guid.NewGuid(), tenantId, "signature");
            var saved = await repository.SaveAssetAsync(new(
                tenantId, userId, UserSignatureAssetKind.Signature, signature,
                "image/png", "test-user", null, "Filesystem", "Test storage"));

            Assert.NotNull(saved.Profile.Signature);
            Assert.Null(saved.Profile.Initials);
            Assert.Equal(1, saved.Profile.RowVersion);
            Assert.Null(await repository.FindAssetAsync(
                $"other-{tenantId}", userId, UserSignatureAssetKind.Signature));

            var initials = Stored(Guid.NewGuid(), tenantId, "initials");
            saved = await repository.SaveAssetAsync(new(
                tenantId, userId, UserSignatureAssetKind.Initials, initials,
                "image/png", "test-user", 1, "Filesystem", "Test storage"));
            Assert.NotNull(saved.Profile.Signature);
            Assert.NotNull(saved.Profile.Initials);
            Assert.Equal(2, saved.Profile.RowVersion);

            await Assert.ThrowsAsync<UserSignatureProfileConcurrencyException>(() =>
                repository.SaveAssetAsync(new(
                    tenantId, userId, UserSignatureAssetKind.Initials,
                    Stored(Guid.NewGuid(), tenantId, "stale"), "image/png",
                    "test-user", 1, "Filesystem", "Test storage")).AsTask());

            var deleted = await repository.DeleteAssetAsync(
                tenantId, userId, UserSignatureAssetKind.Signature, "test-user", 2);
            Assert.Null(deleted.Profile.Signature);
            Assert.NotNull(deleted.Profile.Initials);
            Assert.Equal(signature.ObjectId, deleted.ReplacedObject?.ObjectId);
            Assert.Equal(3, deleted.Profile.RowVersion);
        }
        finally
        {
            await DeleteAsync(dataSource, tenantId);
        }
    }

    private static StoredObjectDescriptor Stored(Guid objectId, string tenantId, string kind) => new(
        objectId, "primary", $"tenants/{tenantId}/users/test/{kind}/{objectId:N}.cvobj",
        128, 196, new string('a', 64), "AES-256-GCM-CHUNKED", "test-key", 65536);

    private static async Task SeedAsync(NpgsqlDataSource dataSource, string tenantId, Guid userId)
    {
        await using var command = dataSource.CreateCommand("""
            INSERT INTO tenants (tenant_id, display_name, deployment_mode, status)
            VALUES (@tenant, 'Signature profile test', 'OnPremises', 'Active');
            INSERT INTO users (user_id, tenant_id, display_name, email)
            VALUES (@user, @tenant, 'Profile user', @email);
            """);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("user", userId);
        command.Parameters.AddWithValue("email", $"{userId:N}@example.test");
        await command.ExecuteNonQueryAsync();
    }

    private static async Task DeleteAsync(NpgsqlDataSource dataSource, string tenantId)
    {
        await using var command = dataSource.CreateCommand("""
            DELETE FROM user_signature_profiles WHERE tenant_id = @tenant;
            DELETE FROM storage_objects WHERE tenant_id = @tenant;
            DELETE FROM storage_locations WHERE tenant_id = @tenant;
            DELETE FROM users WHERE tenant_id = @tenant;
            DELETE FROM tenants WHERE tenant_id = @tenant;
            """);
        command.Parameters.AddWithValue("tenant", tenantId);
        await command.ExecuteNonQueryAsync();
    }
}
