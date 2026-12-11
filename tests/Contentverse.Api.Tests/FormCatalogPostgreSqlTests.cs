using System.Text.Json;
using Contentverse.Infrastructure.PostgreSql;
using Contentverse.Modules.Forms;
using Npgsql;
using Xunit;

namespace Contentverse.Api.Tests;

public sealed class FormCatalogPostgreSqlTests
{
    [Fact]
    [Trait("Category", "PostgreSql")]
    public async Task Public_security_capabilities_quarantine_and_submit_replay_fail_closed()
    {
        var cancellationToken = CancellationToken.None;
        var connectionString = Environment.GetEnvironmentVariable("CONTENTVERSE_TEST_POSTGRESQL");
        if (string.IsNullOrWhiteSpace(connectionString)) return;
        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        await using var tenantCommand = dataSource.CreateCommand("SELECT tenant_id FROM tenants ORDER BY created_at LIMIT 1");
        var tenantId = (string?)await tenantCommand.ExecuteScalarAsync(); if (string.IsNullOrWhiteSpace(tenantId)) return;
        var forms = new PostgreSqlFormRepository(dataSource); var publicForms = new PostgreSqlPublicFormRepository(dataSource);
        var suffix = Guid.NewGuid().ToString("N");
        var challengeId=Guid.NewGuid();
        var created = await forms.CreateAsync(new(tenantId, $"security-{suffix}", "Security form", null, FormStartMode.BlankWeb, "security-test"));
        try
        {
            var published = await forms.PublishAsync(new(tenantId, created.FormId, created.RowVersion, created.Draft!.RowVersion,
                PublicFormCapability.Hash($"publication-{suffix}"), FormAccessMode.VerifiedEmail, $"security-{suffix}", null, null, null, "security-test"));

            var rateKey = PublicFormCapability.Hash($"rate-{suffix}");
            for (var index = 0; index < 5; index++) Assert.True(await publicForms.TryAcquireRateLimitAsync(rateKey, 5, TimeSpan.FromMinutes(15), cancellationToken));
            Assert.False(await publicForms.TryAcquireRateLimitAsync(rateKey, 5, TimeSpan.FromMinutes(15), cancellationToken));

            var capability = PublicFormCapability.Hash($"capability-{suffix}");
            const string verificationCode="123456";
            await publicForms.CreateVerificationChallengeAsync(new(new(challengeId,tenantId,published.PublicationId,
                "person@example.test",PublicFormCapability.OtpHash(challengeId,verificationCode),0,
                DateTimeOffset.UtcNow.AddMinutes(10),null),verificationCode,$"security-{suffix}",
                FormVerificationDeliveryKind.VerifiedEmail),cancellationToken);
            await publicForms.CompleteVerificationAsync(new(tenantId,published.PublicationId,challengeId,capability,
                null,DateTimeOffset.UtcNow.AddMinutes(5),FormVerificationDeliveryKind.VerifiedEmail),cancellationToken);
            var mutation = PublicFormCapability.Hash($"mutation-{suffix}");
            var submission = await publicForms.CreateSubmissionAsync(new(tenantId, published.PublicationId,
                published.Form.CurrentPublishedVersionId!.Value, mutation, capability, DateTimeOffset.UtcNow.AddHours(1)), cancellationToken);
            await Assert.ThrowsAsync<FormValidationException>(async()=>await publicForms.CreateSubmissionAsync(new(tenantId,
                published.PublicationId,published.Form.CurrentPublishedVersionId!.Value,
                PublicFormCapability.Hash($"mutation-replay-{suffix}"),capability,DateTimeOffset.UtcNow.AddHours(1)),cancellationToken));
            var upload = await publicForms.CreateUploadAsync(new(tenantId, submission.SubmissionId, "evidence", "evidence.pdf", "application/pdf", 10, 5), cancellationToken);
            upload = await publicForms.CommitUploadAsync(new(tenantId, submission.SubmissionId, upload.UploadId, Guid.NewGuid(),
                "test-storage", $"test/{suffix}", "test-key", 10, new string('a', 64), "application/pdf"), cancellationToken);
            Assert.Equal(FormUploadStatus.Quarantined, upload.Status);
            await Assert.ThrowsAsync<FormValidationException>(async () => await publicForms.SubmitAsync(
                tenantId,published.PublicationId,submission.SubmissionId,mutation,$"submit-{suffix}",false,cancellationToken));

            var scanLease=(await publicForms.ClaimUploadsForScanAsync(100,TimeSpan.FromMinutes(1),cancellationToken))
                .Single(x=>x.UploadId==upload.UploadId);
            await publicForms.CompleteUploadScanAsync(tenantId,upload.UploadId,scanLease.LeaseId,
                new(FormMalwareScanVerdict.Clean,"Clean",null),null,cancellationToken);
            var submitted=await publicForms.SubmitAsync(tenantId,published.PublicationId,submission.SubmissionId,
                mutation,$"submit-{suffix}",false,cancellationToken);
            var replay=await publicForms.SubmitAsync(tenantId,published.PublicationId,submission.SubmissionId,
                mutation,$"submit-{suffix}",false,cancellationToken);
            Assert.Equal(FormSubmissionStatus.Submitted, submitted.Status); Assert.Equal(submitted.SubmissionId, replay.SubmissionId);
            var receipt = await publicForms.FindReceiptAsync(PublicFormCapability.Hash($"publication-{suffix}"),
                submission.SubmissionId, mutation, cancellationToken);
            Assert.NotNull(receipt); Assert.Equal(FormSubmissionStatus.Submitted, receipt.Status);
        }
        finally
        {
            await using var cleanup = dataSource.CreateCommand("""
                DELETE FROM form_submission_uploads WHERE tenant_id=@tenant AND submission_id IN (SELECT submission_id FROM form_submissions WHERE tenant_id=@tenant AND publication_id IN (SELECT publication_id FROM form_publications WHERE tenant_id=@tenant AND form_id=@form));
                DELETE FROM audit_events WHERE tenant_id=@tenant AND entity_type='FormSubmissionUpload' AND metadata_json->>'submissionId' IN (SELECT submission_id::text FROM form_submissions WHERE tenant_id=@tenant AND publication_id IN (SELECT publication_id FROM form_publications WHERE tenant_id=@tenant AND form_id=@form));
                DELETE FROM audit_events WHERE tenant_id=@tenant AND entity_type='FormSubmission' AND metadata_json->>'publicationId' IN (SELECT publication_id::text FROM form_publications WHERE tenant_id=@tenant AND form_id=@form);
                DELETE FROM form_submissions WHERE tenant_id=@tenant AND publication_id IN (SELECT publication_id FROM form_publications WHERE tenant_id=@tenant AND form_id=@form);
                DELETE FROM email_notification_jobs WHERE tenant_id=@tenant AND correlation_id=@challenge;
                DELETE FROM form_verification_capabilities WHERE tenant_id=@tenant AND publication_id IN (SELECT publication_id FROM form_publications WHERE tenant_id=@tenant AND form_id=@form);
                DELETE FROM form_verification_challenges WHERE tenant_id=@tenant AND challenge_id=@challenge_id;
                DELETE FROM audit_events WHERE tenant_id=@tenant AND entity_type='FormVerificationChallenge' AND entity_id=@challenge_entity;
                DELETE FROM form_public_rate_limits WHERE rate_key_hash=@rate;
                DELETE FROM form_publications WHERE tenant_id=@tenant AND form_id=@form;
                UPDATE forms SET current_draft_version_id=NULL,current_published_version_id=NULL WHERE tenant_id=@tenant AND form_id=@form;
                DELETE FROM form_versions WHERE tenant_id=@tenant AND form_id=@form AND lifecycle='Draft';
                UPDATE form_versions SET lifecycle='Draft' WHERE tenant_id=@tenant AND form_id=@form;
                DELETE FROM forms WHERE tenant_id=@tenant AND form_id=@form;
                """);
            cleanup.Parameters.AddWithValue("tenant", tenantId); cleanup.Parameters.AddWithValue("form", created.FormId);
            cleanup.Parameters.AddWithValue("challenge",challengeId.ToString("N"));cleanup.Parameters.AddWithValue("challenge_id",challengeId);
            cleanup.Parameters.AddWithValue("challenge_entity",challengeId.ToString());
            cleanup.Parameters.AddWithValue("rate", PublicFormCapability.Hash($"rate-{suffix}")); await cleanup.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    [Fact]
    [Trait("Category", "PostgreSql")]
    public async Task Publish_freezes_version_rotates_publication_and_creates_next_draft()
    {
        var connectionString = Environment.GetEnvironmentVariable("CONTENTVERSE_TEST_POSTGRESQL");
        if (string.IsNullOrWhiteSpace(connectionString)) return;
        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        await using var tenantCommand = dataSource.CreateCommand("SELECT tenant_id FROM tenants ORDER BY created_at LIMIT 1");
        var tenantId = (string?)await tenantCommand.ExecuteScalarAsync();
        if (string.IsNullOrWhiteSpace(tenantId)) return;
        var repository = new PostgreSqlFormRepository(dataSource);
        var created = await repository.CreateAsync(new(tenantId, $"phase4-{Guid.NewGuid():N}", "Published form", null, FormStartMode.BlankWeb, "phase4-test"));
        try
        {
            var publishedId = created.Draft!.FormVersionId;
            var result = await repository.PublishAsync(new(tenantId, created.FormId, created.RowVersion,
                created.Draft.RowVersion, new string('a', 64), FormAccessMode.Public, "published-form",
                null, null, null, "phase4-test"));

            Assert.Equal(FormLifecycleStatus.Published, result.Form.Status);
            Assert.Equal(publishedId, result.Form.CurrentPublishedVersionId);
            Assert.NotEqual(publishedId, result.Form.CurrentDraftVersionId);
            Assert.Equal(2, result.Form.Draft!.VersionNumber);
            await using var lifecycle = dataSource.CreateCommand("SELECT lifecycle FROM form_versions WHERE tenant_id = @tenant AND form_version_id = @version");
            lifecycle.Parameters.AddWithValue("tenant", tenantId);
            lifecycle.Parameters.AddWithValue("version", publishedId);
            Assert.Equal("Published", (string?)await lifecycle.ExecuteScalarAsync());
        }
        finally
        {
            await using var cleanup = dataSource.CreateCommand("""
                DELETE FROM form_publications WHERE tenant_id = @tenant AND form_id = @id;
                UPDATE forms SET current_draft_version_id = NULL, current_published_version_id = NULL WHERE tenant_id = @tenant AND form_id = @id;
                DELETE FROM form_versions WHERE tenant_id = @tenant AND form_id = @id AND lifecycle = 'Draft';
                UPDATE form_versions SET lifecycle = 'Draft' WHERE tenant_id = @tenant AND form_id = @id;
                DELETE FROM forms WHERE tenant_id = @tenant AND form_id = @id;
                """);
            cleanup.Parameters.AddWithValue("tenant", tenantId);
            cleanup.Parameters.AddWithValue("id", created.FormId);
            await cleanup.ExecuteNonQueryAsync();
        }
    }

    [Fact]
    [Trait("Category", "PostgreSql")]
    public async Task Draft_catalog_supports_create_save_duplicate_list_and_archive_with_concurrency()
    {
        var connectionString = Environment.GetEnvironmentVariable("CONTENTVERSE_TEST_POSTGRESQL");
        if (string.IsNullOrWhiteSpace(connectionString)) return;
        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        await using var tenantCommand = dataSource.CreateCommand("SELECT tenant_id FROM tenants ORDER BY created_at LIMIT 1");
        var tenantId = (string?)await tenantCommand.ExecuteScalarAsync();
        if (string.IsNullOrWhiteSpace(tenantId)) return;

        var repository = new PostgreSqlFormRepository(dataSource);
        var suffix = Guid.NewGuid().ToString("N");
        FormDefinition? original = null;
        FormDefinition? duplicate = null;
        try
        {
            original = await repository.CreateAsync(new CreateFormCommand(tenantId, $"phase1-{suffix}",
                "Phase 1 form", "Integration verification", FormStartMode.BlankWeb, "forms-phase1-test"));
            using var definition = JsonDocument.Parse("""{"schemaVersion":"1.0","title":"Updated","pages":[],"rules":[],"pdfLayout":null}""");
            using var empty = JsonDocument.Parse("{}");
            var saved = await repository.SaveDraftAsync(new SaveFormDraftCommand(tenantId, original.FormId,
                "Updated Phase 1 form", original.Description, "1.0", definition.RootElement,
                empty.RootElement, empty.RootElement, original.RowVersion, original.Draft!.RowVersion, "forms-phase1-test"));

            await Assert.ThrowsAsync<FormConcurrencyException>(async () => await repository.SaveDraftAsync(
                new SaveFormDraftCommand(tenantId, saved.FormId, saved.Name, saved.Description, "1.0",
                    definition.RootElement, empty.RootElement, empty.RootElement, original.RowVersion,
                    saved.Draft!.RowVersion, "forms-phase1-test")));

            duplicate = await repository.DuplicateAsync(new DuplicateFormCommand(tenantId, saved.FormId,
                $"phase1-copy-{suffix}", "Updated Phase 1 form copy", saved.Description, "forms-phase1-test"));
            var listed = await repository.ListAsync(tenantId);
            Assert.Contains(listed, item => item.FormId == saved.FormId);
            Assert.Contains(listed, item => item.FormId == duplicate.FormId);

            var conflict = await Assert.ThrowsAsync<FormConflictException>(async () =>
                await repository.CreateAsync(new CreateFormCommand(tenantId, $"phase1-{suffix}",
                    "Conflicting form", null, FormStartMode.BlankWeb, "forms-phase1-test")));
            Assert.Equal("FormCodeUnavailable", conflict.Code);

            var archived = await repository.ArchiveAsync(new ArchiveFormCommand(tenantId, saved.FormId,
                saved.RowVersion, "forms-phase1-test"));
            Assert.Equal(FormLifecycleStatus.Archived, archived.Status);
            Assert.DoesNotContain(await repository.ListAsync(tenantId), item => item.FormId == saved.FormId);
        }
        finally
        {
            foreach (var id in new[] { duplicate?.FormId, original?.FormId }.Where(id => id.HasValue))
            {
                await using var cleanup = dataSource.CreateCommand("DELETE FROM forms WHERE tenant_id = @tenant AND form_id = @id");
                cleanup.Parameters.AddWithValue("tenant", tenantId);
                cleanup.Parameters.AddWithValue("id", id!.Value);
                await cleanup.ExecuteNonQueryAsync();
            }
        }
    }
}
