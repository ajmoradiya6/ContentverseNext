using Contentverse.Infrastructure.PostgreSql;
using Contentverse.Modules.Repository;
using Npgsql;
using Xunit;

namespace Contentverse.Api.Tests;

public sealed class DocumentCollaborationPostgreSqlTests
{
    [Fact]
    [Trait("Category", "PostgreSql")]
    public async Task Two_editors_are_serialized_and_administrator_can_recover_the_lock()
    {
        var connectionString = Environment.GetEnvironmentVariable("CONTENTVERSE_TEST_POSTGRESQL");
        if (string.IsNullOrWhiteSpace(connectionString)) return;
        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        await using var candidate = dataSource.CreateCommand("""
            SELECT d.tenant_id, d.document_id, d.current_version_id
            FROM documents d
            WHERE d.current_version_id IS NOT NULL
              AND NOT EXISTS (
                  SELECT 1 FROM document_edit_leases lease
                  WHERE lease.tenant_id = d.tenant_id AND lease.document_id = d.document_id
                    AND lease.released_at IS NULL)
            ORDER BY d.created_at
            LIMIT 1
            """);
        string tenantId;
        Guid documentId;
        Guid versionId;
        await using (var reader = await candidate.ExecuteReaderAsync())
        {
            if (!await reader.ReadAsync()) return;
            tenantId = reader.GetString(0);
            documentId = reader.GetGuid(1);
            versionId = reader.GetGuid(2);
        }

        var repository = new PostgreSqlDocumentCollaborationRepository(dataSource);
        var at = DateTimeOffset.UtcNow;
        var firstSession = Guid.NewGuid();
        var secondSession = Guid.NewGuid();
        var thirdSession = Guid.NewGuid();
        DocumentEditLease? thirdLease = null;
        try
        {
            var attempts = await Task.WhenAll(
                repository.TryAcquireEditLeaseAsync(tenantId, documentId, firstSession,
                    "integration-user-1", "Integration User One", versionId, null, null,
                    at, at.AddMinutes(2)).AsTask(),
                repository.TryAcquireEditLeaseAsync(tenantId, documentId, secondSession,
                    "integration-user-2", "Integration User Two", versionId, null, null,
                    at, at.AddMinutes(2)).AsTask());

            Assert.Single(attempts, value => value.Outcome == EditLeaseAcquisitionOutcome.Acquired);
            Assert.Single(attempts, value => value.Outcome == EditLeaseAcquisitionOutcome.HeldByAnotherSession);

            var displaced = await repository.ForceReleaseActiveEditLeaseAsync(
                tenantId, documentId, "AdministratorTakeover", at.AddSeconds(1));
            Assert.NotNull(displaced);

            var acquiredAfterRecovery = await repository.TryAcquireEditLeaseAsync(
                tenantId, documentId, thirdSession, "integration-user-3", "Integration User Three",
                versionId, null, null, at.AddSeconds(2), at.AddMinutes(2));
            Assert.Equal(EditLeaseAcquisitionOutcome.Acquired, acquiredAfterRecovery.Outcome);
            Assert.Equal("integration-user-3", acquiredAfterRecovery.Lease.HolderUserId);
            thirdLease = acquiredAfterRecovery.Lease;
        }
        finally
        {
            if (thirdLease is not null)
                await repository.ReleaseEditLeaseAsync(tenantId, documentId, thirdLease.LeaseId,
                    thirdSession, "integration-user-3", "Released", DateTimeOffset.UtcNow);
            await using var cleanup = dataSource.CreateCommand("""
                DELETE FROM document_edit_leases
                WHERE tenant_id = @tenant AND document_id = @document
                  AND holder_user_id LIKE 'integration-user-%'
                """);
            cleanup.Parameters.AddWithValue("tenant", tenantId);
            cleanup.Parameters.AddWithValue("document", documentId);
            await cleanup.ExecuteNonQueryAsync();
        }
    }
}
