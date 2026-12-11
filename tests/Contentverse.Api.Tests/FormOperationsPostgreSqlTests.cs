using Contentverse.Infrastructure.PostgreSql;
using Contentverse.Modules.Forms;
using Npgsql;
using Xunit;

namespace Contentverse.Api.Tests;

public sealed class FormOperationsPostgreSqlTests
{
    [Fact]
    [Trait("Category", "PostgreSqlLive")]
    public async Task Operations_list_retry_monitor_and_resolve_only_a_committed_document()
    {
        var connectionString = Environment.GetEnvironmentVariable("CONTENTVERSE_TEST_POSTGRESQL");
        if (string.IsNullOrWhiteSpace(connectionString)) return;
        var suffix = Guid.NewGuid().ToString("N");
        var uniqueHash = suffix + suffix;
        var tenantId = $"forms-ops-{suffix}";
        var formId = Guid.NewGuid();
        var versionId = Guid.NewGuid();
        var publicationId = Guid.NewGuid();
        var submissionId = Guid.NewGuid();
        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        await using (var seed = dataSource.CreateCommand("""
            INSERT INTO tenants(tenant_id,display_name,deployment_mode,status)
            VALUES(@tenant,'Forms Operations','OnPremises','Active');
            INSERT INTO forms(form_id,tenant_id,form_code,name,status,row_version,created_by,updated_by)
            VALUES(@form,@tenant,@code,'Customer intake','Published',1,'test','test');
            INSERT INTO form_versions(form_version_id,form_id,tenant_id,version_number,lifecycle,schema_version,
                definition_json,definition_hash,mapping_json,access_policy_json,published_by,published_at,created_by,updated_by)
            VALUES(@version,@form,@tenant,1,'Published','1.0','{}',@hash,'{}','{}','test',now(),'test','test');
            UPDATE forms SET current_published_version_id=@version WHERE form_id=@form;
            INSERT INTO form_publications(publication_id,tenant_id,form_id,current_form_version_id,
                publication_key_hash,access_mode,status,created_by,updated_by)
            VALUES(@publication,@tenant,@form,@version,@hash,'Public','Active','test','test');
            INSERT INTO form_submissions(submission_id,tenant_id,publication_id,form_version_id,mutation_key_hash,
                status,answers_json,submitted_at,expires_at,finalization_attempts,finalization_error_code)
            VALUES(@submission,@tenant,@publication,@version,@hash,'NeedsAttention','{}',now(),now()+interval '1 day',3,'RenderFailed');
            """))
        {
            seed.Parameters.AddWithValue("tenant", tenantId);
            seed.Parameters.AddWithValue("form", formId);
            seed.Parameters.AddWithValue("code", $"OPS-{suffix}");
            seed.Parameters.AddWithValue("version", versionId);
            seed.Parameters.AddWithValue("publication", publicationId);
            seed.Parameters.AddWithValue("submission", submissionId);
            seed.Parameters.AddWithValue("hash", uniqueHash);
            await seed.ExecuteNonQueryAsync();
        }
        var repository = new PostgreSqlFormOperationsRepository(dataSource);

        var listed = await repository.ListSubmissionsAsync(tenantId, formId,
            FormSubmissionStatus.NeedsAttention, "RenderFailed", 20);
        Assert.Single(listed);
        Assert.Equal(submissionId, listed[0].SubmissionId);

        await Assert.ThrowsAsync<FormValidationException>(async () =>
            await repository.ResolveCommittedAsync(tenantId, submissionId, 1, "unsafe", "operator"));
        var retried = await repository.RetryAsync(tenantId, submissionId, 1, "Corrected template", "operator");
        Assert.Equal(FormSubmissionStatus.Processing, retried.Submission.Status);
        Assert.Equal(2, retried.Submission.RowVersion);
        Assert.Contains(retried.Timeline, item => item.EventType == "Retry" && item.Actor == "operator");
        var snapshot = await repository.GetProcessingSnapshotAsync(tenantId, 20);
        Assert.Equal(1, snapshot.Health.Processing);
        Assert.Contains(snapshot.Jobs, job => job.JobId == submissionId && job.JobType == "Finalization");

        var documentId = Guid.NewGuid();
        var documentVersionId = Guid.NewGuid();
        await using (var committed = dataSource.CreateCommand("""
            INSERT INTO documents(document_id,tenant_id,name,content_type,size_bytes,status,created_by)
            VALUES(@document,@tenant,'Recovered form','application/pdf',1,'Active','test');
            UPDATE form_submissions SET status='NeedsAttention',document_id=@document,
                document_version_id=@version,finalization_error_code='LinkCommitInterrupted'
            WHERE tenant_id=@tenant AND submission_id=@submission;
            """))
        {
            committed.Parameters.AddWithValue("tenant", tenantId);
            committed.Parameters.AddWithValue("submission", submissionId);
            committed.Parameters.AddWithValue("document", documentId);
            committed.Parameters.AddWithValue("version", documentVersionId);
            await committed.ExecuteNonQueryAsync();
        }

        var resolved = await repository.ResolveCommittedAsync(tenantId, submissionId, 2,
            "Verified repository document", "operator");
        Assert.Equal(FormSubmissionStatus.Completed, resolved.Submission.Status);
        Assert.Equal(documentId, resolved.Submission.DocumentId);
        Assert.Equal(3, resolved.Submission.RowVersion);
        Assert.Contains(resolved.Timeline, item => item.EventType == "ResolveCommitted");
    }
}
