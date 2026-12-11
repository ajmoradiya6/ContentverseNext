using Contentverse.Infrastructure.PostgreSql;
using Contentverse.Modules.Repository;
using Npgsql;
using Xunit;

namespace Contentverse.Api.Tests;

public sealed class PdfCopyPersistenceTests
{
    [Fact]
    [Trait("Category", "PostgreSql")]
    public async Task Saving_and_restoring_pdf_preserves_source_and_sibling()
    {
        var connectionString = Environment.GetEnvironmentVariable("CONTENTVERSE_TEST_POSTGRESQL");
        if (string.IsNullOrWhiteSpace(connectionString)) return;
        var schema = "pdfcopy_test_" + Guid.NewGuid().ToString("N");
        await using var admin = NpgsqlDataSource.Create(connectionString);
        await using (var create = admin.CreateCommand($"CREATE SCHEMA {schema}")) await create.ExecuteNonQueryAsync();
        try
        {
            // Empty structural clones isolate repository behavior tests from all user data.
            var tables = new List<string>();
            await using (var list = admin.CreateCommand("SELECT tablename FROM pg_tables WHERE schemaname='public'"))
            await using (var reader = await list.ExecuteReaderAsync())
                while (await reader.ReadAsync()) tables.Add(reader.GetString(0));
            foreach (var table in tables)
            {
                var quoted = "\"" + table.Replace("\"", "\"\"") + "\"";
                await using var clone = admin.CreateCommand($"CREATE TABLE {schema}.{quoted} (LIKE public.{quoted} INCLUDING ALL)");
                await clone.ExecuteNonQueryAsync();
            }
            var builder = new NpgsqlConnectionStringBuilder(connectionString) { SearchPath = schema };
            await using var db = NpgsqlDataSource.Create(builder.ConnectionString);
            var repository = new PostgreSqlDocumentRepository(db);
            var documentId = Guid.NewGuid(); var item = Guid.NewGuid(); var sibling = Guid.NewGuid();
            const string tenant = "pdf-copy-test";
            CommitDocumentArtifact Artifact(string name, string mime) => new(Guid.NewGuid(),
                new(Guid.NewGuid(), "test", Guid.NewGuid().ToString(), 10, 20, new string('a',64), "AES-256-GCM-CHUNKED", "test", 65536),
                DocumentArtifactType.Original, null, 0, 1, name, mime, null);
            var original = Artifact("scan.tiff", "image/tiff");
            var other = Artifact("other.pdf", "application/pdf");
            var first = new CommitDocumentVersionCommand(tenant, null, documentId, true, "Test", "image/tiff", 20,
                Guid.NewGuid(), null, "tester", "Filesystem", "Test", [original, other],
                NewContentItems: [new(item, original.ArtifactId), new(sibling, other.ArtifactId)]);
            await repository.CommitVersionAsync(first);
            var pdf = Artifact("scan.pdf", "application/pdf");
            var save = first with { IsNewDocument = false, VersionId = Guid.NewGuid(), Artifacts = [pdf],
                NewContentItems = null, TargetContentItemId = item, ExpectedBaseVersionId = first.VersionId };
            await repository.CommitVersionAsync(save);
            Assert.Equal(original.ArtifactId, await repository.FindPdfSourceArtifactAsync(tenant, documentId, pdf.ArtifactId));
            var edited = Artifact("scan.pdf", "application/pdf");
            await repository.CommitVersionAsync(save with { VersionId = Guid.NewGuid(), Artifacts = [edited], ExpectedBaseVersionId = save.VersionId });
            Assert.Equal(original.ArtifactId, await repository.FindPdfSourceArtifactAsync(tenant, documentId, edited.ArtifactId));
            var current = await repository.ListContentItemsAsync(tenant, documentId, null, null, null, 100);
            Assert.Equal(edited.ArtifactId, current.Items.Single(x => x.ContentItemId == item).ArtifactId);
            Assert.Equal(other.ArtifactId, current.Items.Single(x => x.ContentItemId == sibling).ArtifactId);
            await repository.RestoreVersionAsync(tenant, documentId, save.VersionId, "tester", "test restore");
            var restored = await repository.ListContentItemsAsync(tenant, documentId, null, null, null, 100);
            var restoredPdf = restored.Items.Single(x => x.ContentItemId == item);
            Assert.Equal(original.ArtifactId, await repository.FindPdfSourceArtifactAsync(tenant, documentId, restoredPdf.ArtifactId));
            Assert.NotNull(await repository.FindArtifactAsync(tenant, documentId, original.ArtifactId));
            Assert.Null(await repository.FindPdfSourceArtifactAsync("another-tenant", documentId, restoredPdf.ArtifactId));
            var mail = Artifact("email.eml", "message/rfc822");
            var attachment = Artifact("invoice.pdf", "application/pdf") with { EmailSourceArtifactId = mail.ArtifactId, EmailAttachmentIndex = 0 };
            var mailItem = Guid.NewGuid(); var attachmentItem = Guid.NewGuid();
            var add = first with { IsNewDocument = false, VersionId = Guid.NewGuid(), Artifacts = [mail, attachment],
                NewContentItems = [new(mailItem, mail.ArtifactId), new(attachmentItem, attachment.ArtifactId)] };
            await repository.CommitVersionAsync(add);
            Assert.True((await repository.GetEmailAttachmentInfoAsync(tenant, documentId, mail.ArtifactId)).Extracted);
            var origin = await repository.GetEmailAttachmentInfoAsync(tenant, documentId, attachment.ArtifactId);
            Assert.Equal("email.eml", origin.SourceName);
            Assert.Equal(mail.ArtifactId, origin.SourceArtifactId);
            var attachmentEdit = Artifact("invoice.pdf", "application/pdf");
            await repository.CommitVersionAsync(add with { VersionId = Guid.NewGuid(), Artifacts = [attachmentEdit], NewContentItems = null, TargetContentItemId = attachmentItem });
            Assert.Equal(mail.ArtifactId, (await repository.GetEmailAttachmentInfoAsync(tenant, documentId, attachmentEdit.ArtifactId)).SourceArtifactId);
            var duplicate = Artifact("invoice.pdf", "application/pdf") with { EmailSourceArtifactId = mail.ArtifactId, EmailAttachmentIndex = 0 };
            var error = await Assert.ThrowsAsync<PostgresException>(async () => await repository.CommitVersionAsync(add with {
                VersionId = Guid.NewGuid(), Artifacts = [duplicate], NewContentItems = [new(Guid.NewGuid(), duplicate.ArtifactId)] }));
            Assert.Equal("23505", error.SqlState);
            Assert.Equal(4, (await repository.ListContentItemsAsync(tenant, documentId, null, null, null, 100)).Total);
            Assert.Null((await repository.GetEmailAttachmentInfoAsync("another-tenant", documentId, attachmentEdit.ArtifactId)).SourceName);
            var pendingSource = Artifact("pending.svg", "image/svg+xml") with { ArtifactType = DocumentArtifactType.Other };
            var pendingId = Guid.NewGuid();
            var pendingPdf = Artifact("pending.pdf", "application/pdf") with { PdfSourceArtifactId = pendingSource.ArtifactId, NewContentItemId = pendingId, Ordinal = 1 };
            await repository.CommitVersionAsync(add with { VersionId = Guid.NewGuid(), Artifacts = [pendingSource, pendingPdf],
                NewContentItems = DocumentContentItemPlanner.CreateForOriginals([pendingSource, pendingPdf]) });
            var withPending = await repository.ListContentItemsAsync(tenant, documentId, null, null, null, 100);
            Assert.Equal(5, withPending.Total);
            Assert.Equal(pendingId, withPending.Items.Last().ContentItemId);
            Assert.Equal(pendingSource.ArtifactId, await repository.FindPdfSourceArtifactAsync(tenant, documentId, pendingPdf.ArtifactId));
            var pendingEdited = Artifact("pending.pdf", "application/pdf");
            await repository.CommitVersionAsync(add with { VersionId = Guid.NewGuid(), Artifacts = [pendingEdited], NewContentItems = null, TargetContentItemId = pendingId });
            Assert.Equal(pendingSource.ArtifactId, await repository.FindPdfSourceArtifactAsync(tenant, documentId, pendingEdited.ArtifactId));


        }
        finally
        {
            // The only deletion target is this test's generated schema, never public.
            await using var drop = admin.CreateCommand($"DROP SCHEMA {schema} CASCADE");
            await drop.ExecuteNonQueryAsync();
        }
    }
}
