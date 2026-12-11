using System.Reflection;
using Contentverse.Modules.Repository;
using Xunit;

namespace Contentverse.Api.Tests;

public sealed class DocumentContentBatchSaveTests
{
    [Fact]
    public async Task Changed_files_are_mapped_into_one_document_commit()
    {
        var thumbnailScans = 0;
        CommitDocumentVersionCommand? committed = null;
        var repository = Proxy<IDocumentRepository>((method, args) => method.Name switch
        {
            nameof(IDocumentRepository.CommitVersionAsync) => Commit((CommitDocumentVersionCommand)args![0]!),
            nameof(IDocumentRepository.ListContentItemsAsync) =>
                ValueTask.FromResult(new DocumentContentItemPage([], ++thumbnailScans, null, 200)),
            _ => throw new NotSupportedException(method.Name)
        });
        var service = new DocumentContentService(repository, new ObjectStore());
        var documentId = Guid.NewGuid();
        var baseVersionId = Guid.NewGuid();
        var firstItemId = Guid.NewGuid();
        var secondItemId = Guid.NewGuid();

        await service.AddContentItemVersionsAsync(documentId, new(
            "tenant", Guid.NewGuid(), "Document", "Batch save", "user",
            [
                new(firstItemId, Upload("first.pdf", "first")),
                new(secondItemId, Upload("second.pdf", "second"))
            ],
            baseVersionId));

        Assert.Equal(0, thumbnailScans);
        Assert.NotNull(committed);
        Assert.Equal(baseVersionId, committed.ExpectedBaseVersionId);
        Assert.Equal(2, committed.Artifacts.Count);
        Assert.Collection(committed.ContentItemChanges!,
            first => Assert.Equal(firstItemId, first.ContentItemId),
            second => Assert.Equal(secondItemId, second.ContentItemId));
        Assert.Equal(committed.Artifacts.Select(value => value.ArtifactId),
            committed.ContentItemChanges!.Select(value => value.ArtifactId));
        return;

        ValueTask<DocumentManifest> Commit(CommitDocumentVersionCommand command)
        {
            committed = command;
            return ValueTask.FromResult(Manifest(command));
        }
    }

    [Fact]
    public async Task Duplicate_changed_content_items_are_rejected_before_storage()
    {
        var service = new DocumentContentService(
            Proxy<IDocumentRepository>((method, _) => throw new NotSupportedException(method.Name)),
            new ObjectStore());
        var duplicate = Guid.NewGuid();

        await Assert.ThrowsAsync<ArgumentException>(async () =>
            await service.AddContentItemVersionsAsync(Guid.NewGuid(), new(
                "tenant", Guid.NewGuid(), "Document", null, "user",
                [new(duplicate, Upload("one.pdf", "one")), new(duplicate, Upload("two.pdf", "two"))],
                Guid.NewGuid())));
    }

    [Fact]
    public async Task Signature_return_targets_one_exact_content_item_and_keeps_ancillary_artifacts()
    {
        var thumbnailScans = 0;
        CommitDocumentVersionCommand? committed = null;
        var repository = Proxy<IDocumentRepository>((method, args) => method.Name switch
        {
            nameof(IDocumentRepository.CommitVersionAsync) => Commit((CommitDocumentVersionCommand)args![0]!),
            _ => throw new NotSupportedException(method.Name)
        });
        var service = new DocumentContentService(repository, new ObjectStore());
        var documentId = Guid.NewGuid();
        var baseVersionId = Guid.NewGuid();
        var signedContentItemId = Guid.NewGuid();

        await service.AddContentItemVersionAsync(documentId, new(
            "tenant", Guid.NewGuid(), "Claim", "Signed return", "docusign:envelope-1",
            signedContentItemId,
            [
                Upload("signed.pdf", "signed"),
                new DocumentArtifactUpload(
                    new MemoryStream(System.Text.Encoding.UTF8.GetBytes("certificate")),
                    "certificate.pdf", "application/pdf", DocumentArtifactType.Other, Ordinal: 1)
            ],
            baseVersionId));

        Assert.Equal(0, thumbnailScans);
        Assert.NotNull(committed);
        Assert.Equal(baseVersionId, committed.ExpectedBaseVersionId);
        Assert.Equal(signedContentItemId, committed.TargetContentItemId);
        Assert.Null(committed.ContentItemChanges);
        Assert.Equal(2, committed.Artifacts.Count);
        Assert.Equal(DocumentArtifactType.Original, committed.Artifacts[0].ArtifactType);
        Assert.Equal(DocumentArtifactType.Other, committed.Artifacts[1].ArtifactType);
        return;

        ValueTask<DocumentManifest> Commit(CommitDocumentVersionCommand command)
        {
            committed = command;
            return ValueTask.FromResult(Manifest(command));
        }
    }

    [Fact]
    public async Task Added_email_and_attachments_keep_requested_item_id_and_source_identity()
    {
        var thumbnailScans = 0;
        CommitDocumentVersionCommand? committed = null;
        var repository = Proxy<IDocumentRepository>((method, args) => method.Name switch
        {
            nameof(IDocumentRepository.CommitVersionAsync) => Commit((CommitDocumentVersionCommand)args![0]!),
            nameof(IDocumentRepository.ListContentItemsAsync) => ValueTask.FromResult(new DocumentContentItemPage([], ++thumbnailScans, null, 200)),
            _ => throw new NotSupportedException(method.Name)
        });
        var service = new DocumentContentService(repository, new ObjectStore());
        var itemId = Guid.NewGuid();
        await service.AddContentItemAsync(Guid.NewGuid(), new("tenant", Guid.NewGuid(), null, "Document", null, "user",
            [Upload("mail.eml", "email") with { MediaType = "message/rfc822", Ordinal = 0 },
             Upload("attachment.pdf", "pdf") with { Ordinal = 1, EmailSourceOrdinal = 0, EmailAttachmentIndex = 2 }], ContentItemId: itemId));
        Assert.Equal(0, thumbnailScans);
        Assert.NotNull(committed);
        Assert.Equal(2, committed.NewContentItems!.Count);
        Assert.Equal(itemId, committed.NewContentItems[0].ContentItemId);
        Assert.Equal(committed.Artifacts[0].ArtifactId, committed.Artifacts[1].EmailSourceArtifactId);
        Assert.Equal(2, committed.Artifacts[1].EmailAttachmentIndex);
        return;
        ValueTask<DocumentManifest> Commit(CommitDocumentVersionCommand command)
        {
            committed = command; return ValueTask.FromResult(Manifest(command));
        }
    }

    [Fact]
    public async Task Pending_converted_file_commits_source_and_pdf_once_with_stable_item_id()
    {
        CommitDocumentVersionCommand? committed = null;
        var repository = Proxy<IDocumentRepository>((method, args) => method.Name switch
        {
            nameof(IDocumentRepository.CommitVersionAsync) => Commit((CommitDocumentVersionCommand)args![0]!),
            _ => throw new NotSupportedException(method.Name)
        });
        var itemId = Guid.NewGuid();
        var service = new DocumentContentService(repository, new ObjectStore());
        await service.AddContentItemsAsync(Guid.NewGuid(), new("tenant", Guid.NewGuid(), null, "Document", null, "user",
            [Upload("original.png", "source") with { ArtifactType = DocumentArtifactType.Other },
             Upload("edited.pdf", "pdf") with { Ordinal = 1, PdfSourceOrdinal = 0, NewContentItemId = itemId }]));
        Assert.NotNull(committed);
        Assert.Equal(2, committed.Artifacts.Count);
        Assert.Equal(committed.Artifacts[0].ArtifactId, committed.Artifacts[1].PdfSourceArtifactId);
        Assert.Equal(itemId, Assert.Single(committed.NewContentItems!).ContentItemId);
        return;
        ValueTask<DocumentManifest> Commit(CommitDocumentVersionCommand command)
        { Assert.Null(committed); committed = command; return ValueTask.FromResult(Manifest(command)); }
    }

    private static DocumentArtifactUpload Upload(string name, string value) =>
        new(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(value)), name, "application/pdf",
            DocumentArtifactType.Original);

    private static DocumentManifest Manifest(CommitDocumentVersionCommand command)
    {
        var createdAt = DateTimeOffset.UtcNow;
        return new(
            new(command.DocumentId, command.TenantId, command.RoomId, command.DocumentName,
                command.VersionId, command.ContentType, command.SizeBytes, "Active", 1, createdAt),
            new(command.VersionId, 2, 0, "Committed", command.Comment, command.ActorUserId, createdAt),
            command.Artifacts.Select(value => new DocumentArtifactRecord(
                value.ArtifactId, value.StoredObject.ObjectId, value.ArtifactType, value.PageNumber,
                value.Ordinal, value.Generation, value.OriginalFileName, value.MediaType,
                value.StoredObject.PlaintextSizeBytes, value.StoredObject.PlaintextSha256, createdAt)).ToArray());
    }

    private static T Proxy<T>(Func<MethodInfo, object?[]?, object?> handler) where T : class
    {
        var value = DispatchProxy.Create<T, TestDispatchProxy>();
        ((TestDispatchProxy)(object)value).Handler = handler;
        return value;
    }

    public class TestDispatchProxy : DispatchProxy
    {
        public Func<MethodInfo, object?[]?, object?> Handler { get; set; } = null!;
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            Handler(targetMethod!, args);
    }

    private sealed class ObjectStore : IEncryptedObjectStore
    {
        public string StorageId => "test";
        public string ProviderType => "Test";
        public string DisplayName => "Test";

        public async ValueTask<StoredObjectDescriptor> PutAsync(string tenantId, string objectKey,
            Stream plaintext, CancellationToken cancellationToken = default)
        {
            using var copy = new MemoryStream();
            await plaintext.CopyToAsync(copy, cancellationToken);
            return new(Guid.NewGuid(), StorageId, objectKey, copy.Length, copy.Length, "sha256",
                "none", "test", 1);
        }

        public ValueTask CopyToAsync(string tenantId, ArtifactStorageLocator artifact, Stream destination,
            CancellationToken cancellationToken = default) => ValueTask.CompletedTask;

        public ValueTask DeleteAsync(string tenantId, string objectKey,
            CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
    }

}
