namespace Contentverse.Modules.Repository;

public sealed class DocumentContentService(
    IDocumentRepository repository,
    IEncryptedObjectStore objectStore) : IDocumentContentService
{
    public ValueTask<DocumentManifest> CreateAsync(CreateDocumentContentCommand command, CancellationToken cancellationToken = default)
    {
        var createMultipleContentItems = DocumentContentItemPlanner.HasMultipleOriginals(command.Artifacts);
        return CommitAsync(command.DocumentId ?? Guid.NewGuid(), isNewDocument: true,
            createContentItem: !createMultipleContentItems, command, cancellationToken,
            createContentItems: createMultipleContentItems);
    }

    public ValueTask<DocumentManifest> AddVersionAsync(Guid documentId, CreateDocumentContentCommand command, CancellationToken cancellationToken = default)
        => CommitAsync(documentId, isNewDocument: false, createContentItem: false, command with { DocumentId = documentId }, cancellationToken);

    public ValueTask<DocumentManifest> AddContentItemVersionsAsync(
        Guid documentId,
        CreateDocumentContentItemVersionsCommand command,
        CancellationToken cancellationToken = default)
    {
        if (command.BaseDocumentVersionId == Guid.Empty)
            throw new ArgumentException("The base document version is required.");
        if (command.Items.Count == 0 || command.Items.Count > 100)
            throw new ArgumentException("Between 1 and 100 changed content items are required.");
        if (command.Items.Any(item => item.ContentItemId == Guid.Empty) ||
            command.Items.Select(item => item.ContentItemId).Distinct().Count() != command.Items.Count)
            throw new ArgumentException("Changed content item IDs must be non-empty and unique.");

        return CommitAsync(documentId, false, false, new CreateDocumentContentCommand(
            command.TenantId, command.RoomId, documentId, command.Name, command.Comment,
            command.ActorUserId, command.Items.Select(item => item.Artifact).ToArray(), command.FolderId),
            cancellationToken, targetContentItemIds: command.Items.Select(item => item.ContentItemId).ToArray(),
            expectedBaseVersionId: command.BaseDocumentVersionId);
    }

    public ValueTask<DocumentManifest> AddContentItemVersionAsync(
        Guid documentId,
        CreateDocumentContentItemVersionCommand command,
        CancellationToken cancellationToken = default)
    {
        if (command.BaseDocumentVersionId == Guid.Empty)
            throw new ArgumentException("The base document version is required.");
        if (command.ContentItemId == Guid.Empty)
            throw new ArgumentException("The target content item is required.");
        if (command.Artifacts.Count == 0 || command.Artifacts.Count > 100)
            throw new ArgumentException("Between 1 and 100 artifacts are required.");
        if (command.Artifacts.Count(artifact =>
                artifact.ArtifactType == DocumentArtifactType.Original) != 1)
            throw new ArgumentException(
                "An exact content-item version requires one Original artifact.");

        return CommitAsync(documentId, false, false, new CreateDocumentContentCommand(
            command.TenantId, command.RoomId, documentId, command.Name, command.Comment,
            command.ActorUserId, command.Artifacts, command.FolderId), cancellationToken,
            targetContentItemId: command.ContentItemId,
            expectedBaseVersionId: command.BaseDocumentVersionId);
    }

    public ValueTask<DocumentManifest> AddContentItemAsync(Guid documentId, CreateDocumentContentCommand command, CancellationToken cancellationToken = default)
        => CommitAsync(documentId, isNewDocument: false, createContentItem: !DocumentContentItemPlanner.HasMultipleOriginals(command.Artifacts), command with
        {
            DocumentId = documentId,
            ContentItemId = command.ContentItemId ?? Guid.NewGuid()
        }, cancellationToken, createContentItems: DocumentContentItemPlanner.HasMultipleOriginals(command.Artifacts));

    public ValueTask<DocumentManifest> AddContentItemsAsync(Guid documentId, CreateDocumentContentCommand command, CancellationToken cancellationToken = default)
        => CommitAsync(
            documentId,
            isNewDocument: false,
            createContentItem: false,
            command with { DocumentId = documentId },
            cancellationToken,
            createContentItems: true);

    public ValueTask<DocumentContentItemPage> ListContentItemsAsync(
        string tenantId,
        Guid documentId,
        Guid? documentVersionId,
        string? search,
        DocumentContentCursor? cursor,
        int take,
        CancellationToken cancellationToken = default)
        => repository.ListContentItemsAsync(
            tenantId, documentId, documentVersionId, search, cursor, take, cancellationToken);

    public ValueTask<DocumentContentItemRecord?> FindContentItemAsync(
        string tenantId,
        Guid documentId,
        Guid contentItemId,
        CancellationToken cancellationToken = default)
        => repository.FindContentItemAsync(tenantId, documentId, contentItemId, cancellationToken);

    public ValueTask<DocumentContentItemRecord?> FindContentItemAtVersionAsync(
        string tenantId,
        Guid documentId,
        Guid contentItemId,
        Guid documentVersionId,
        CancellationToken cancellationToken = default)
        => repository.FindContentItemAtVersionAsync(
            tenantId, documentId, contentItemId, documentVersionId, cancellationToken);

    public ValueTask<DocumentVersionHistoryPage> ListVersionsAsync(
        string tenantId,
        Guid documentId,
        int skip,
        int take,
        CancellationToken cancellationToken = default)
        => repository.ListVersionsAsync(tenantId, documentId, skip, take, cancellationToken);

    public ValueTask<DocumentContentItemVersionHistoryPage> ListContentItemVersionsAsync(
        string tenantId,
        Guid documentId,
        Guid contentItemId,
        int skip,
        int take,
        CancellationToken cancellationToken = default)
        => repository.ListContentItemVersionsAsync(
            tenantId, documentId, contentItemId, skip, take, cancellationToken);

    public ValueTask<DocumentManifest> RestoreVersionAsync(
        string tenantId,
        Guid documentId,
        Guid sourceVersionId,
        string actorUserId,
        string? comment,
        CancellationToken cancellationToken = default)
        => repository.RestoreVersionAsync(
            tenantId, documentId, sourceVersionId, actorUserId, comment, cancellationToken);

    public ValueTask<DocumentManifest> RestoreContentItemVersionAsync(
        string tenantId,
        Guid documentId,
        Guid contentItemId,
        Guid sourceItemVersionId,
        string actorUserId,
        string? comment,
        CancellationToken cancellationToken = default)
        => repository.RestoreContentItemVersionAsync(
            tenantId, documentId, contentItemId, sourceItemVersionId, actorUserId, comment, cancellationToken);

    public ValueTask<DocumentManifest> ReorderContentItemsAsync(
        string tenantId,
        Guid documentId,
        IReadOnlyList<Guid> orderedContentItemIds,
        string actorUserId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(tenantId)) throw new ArgumentException("Tenant ID is required.");
        if (documentId == Guid.Empty) throw new ArgumentException("Document ID is required.");
        if (string.IsNullOrWhiteSpace(actorUserId)) throw new ArgumentException("Actor user ID is required.");
        if (orderedContentItemIds.Count < 2)
            throw new ArgumentException("At least two content items are required to change their order.");
        if (orderedContentItemIds.Any(id => id == Guid.Empty) ||
            orderedContentItemIds.Distinct().Count() != orderedContentItemIds.Count)
            throw new ArgumentException("Content item IDs must be non-empty and unique.");

        return repository.ReorderContentItemsAsync(
            tenantId, documentId, orderedContentItemIds, actorUserId, cancellationToken);
    }

    public ValueTask<DocumentManifest> RemoveContentItemsAsync(
        string tenantId,
        Guid documentId,
        IReadOnlyList<Guid> contentItemIds,
        string actorUserId,
        string? comment,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(tenantId)) throw new ArgumentException("Tenant ID is required.");
        if (documentId == Guid.Empty) throw new ArgumentException("Document ID is required.");
        if (string.IsNullOrWhiteSpace(actorUserId)) throw new ArgumentException("Actor user ID is required.");
        if (contentItemIds.Count == 0)
            throw new ArgumentException("At least one content item is required.");
        if (contentItemIds.Any(id => id == Guid.Empty) ||
            contentItemIds.Distinct().Count() != contentItemIds.Count)
            throw new ArgumentException("Content item IDs must be non-empty and unique.");

        return repository.RemoveContentItemsAsync(
            tenantId, documentId, contentItemIds, actorUserId, comment, cancellationToken);
    }

    public ValueTask<DocumentManifest?> GetManifestAsync(string tenantId, Guid documentId, Guid? versionId = null, CancellationToken cancellationToken = default)
        => repository.GetManifestAsync(tenantId, documentId, versionId, cancellationToken);

    public ValueTask<ArtifactStorageLocator?> FindArtifactAsync(string tenantId, Guid documentId, Guid artifactId, CancellationToken cancellationToken = default)
        => repository.FindArtifactAsync(tenantId, documentId, artifactId, cancellationToken);

    public ValueTask CopyArtifactToAsync(ArtifactStorageLocator artifact, Stream destination, CancellationToken cancellationToken = default)
        => objectStore.CopyToAsync(artifact.TenantId, artifact, destination, cancellationToken);

    private async ValueTask<DocumentManifest> CommitAsync(
        Guid documentId,
        bool isNewDocument,
        bool createContentItem,
        CreateDocumentContentCommand command,
        CancellationToken cancellationToken,
        bool createContentItems = false,
        IReadOnlyList<Guid>? targetContentItemIds = null,
        Guid? targetContentItemId = null,
        Guid? expectedBaseVersionId = null)
    {
        Validate(command);
        var versionId = Guid.NewGuid();
        var committed = new List<CommitDocumentArtifact>(command.Artifacts.Count);
        var databaseCommitted = false;

        try
        {
            foreach (var input in command.Artifacts)
            {
                var objectId = Guid.NewGuid();
                var objectKey = DocumentObjectKey.Create(command.TenantId, documentId, versionId, objectId);
                var stored = await objectStore.PutAsync(command.TenantId, objectKey, input.Content, cancellationToken);
                committed.Add(new CommitDocumentArtifact(
                    Guid.NewGuid(), stored, input.ArtifactType, input.PageNumber, input.Ordinal, input.Generation,
                    Path.GetFileName(input.FileName), input.MediaType, input.SupersedesArtifactId,
                    input.EmailSourceOrdinal is int sourceOrdinal ? committed[sourceOrdinal].ArtifactId : input.EmailSourceArtifactId, input.EmailAttachmentIndex,
                    input.PdfSourceOrdinal is int pdfSourceOrdinal ? committed[pdfSourceOrdinal].ArtifactId : null, input.NewContentItemId));
            }

            var primary = committed.FirstOrDefault(x => x.ArtifactType == DocumentArtifactType.Original) ?? committed[0];
            var newContentItems = createContentItems
                ? DocumentContentItemPlanner.CreateForOriginals(committed)
                : null;
            if (newContentItems is not null && command.ContentItemId is Guid requestedItemId)
                newContentItems = newContentItems.Select((item, index) => index == 0 ? item with { ContentItemId = requestedItemId } : item).ToArray();
            var contentItemChanges = targetContentItemIds is { Count: > 0 }
                ? targetContentItemIds.Zip(committed, (contentItemId, artifact) =>
                    new CommitDocumentContentItemChange(contentItemId, artifact.ArtifactId)).ToArray()
                : null;
            var manifest = await repository.CommitVersionAsync(
                new CommitDocumentVersionCommand(
                    command.TenantId, command.RoomId, documentId, isNewDocument, command.Name,
                    primary.MediaType, committed.Sum(x => x.StoredObject.PlaintextSizeBytes), versionId,
                    command.Comment, command.ActorUserId, objectStore.ProviderType, objectStore.DisplayName, committed,
                    command.FolderId, targetContentItemId ?? command.ContentItemId,
                    createContentItem, newContentItems,
                    command.Classification, command.WorkflowSelection, contentItemChanges,
                    ProcessingClaim: command.ProcessingClaim,
                    WorkflowContentContext: command.WorkflowContentContext,
                    EvidenceContentContext: command.EvidenceContentContext)
                {
                    ExpectedBaseVersionId = expectedBaseVersionId
                },
                cancellationToken);
            databaseCommitted = true;
            // Optional thumbnails are queued lazily by the viewer or by administrative backfill.
            return manifest;
        }
        catch
        {
            if (databaseCommitted) throw;
            foreach (var artifact in committed)
            {
                try { await objectStore.DeleteAsync(command.TenantId, artifact.StoredObject.ObjectKey, CancellationToken.None); }
                catch { /* Orphan reconciliation handles a failed cleanup. */ }
            }
            throw;
        }
    }

    private static void Validate(CreateDocumentContentCommand command)
    {
        if (string.IsNullOrWhiteSpace(command.TenantId)) throw new ArgumentException("Tenant ID is required.");
        if (string.IsNullOrWhiteSpace(command.Name) || command.Name.Length > 512) throw new ArgumentException("Document name is required and must not exceed 512 characters.");
        if (string.IsNullOrWhiteSpace(command.ActorUserId)) throw new ArgumentException("Actor user ID is required.");
        if (command.Artifacts.Count == 0) throw new ArgumentException("At least one document artifact is required.");
        if (command.Artifacts.Count > 10000) throw new ArgumentException("A single version cannot exceed 10,000 artifacts.");

        for (var index = 0; index < command.Artifacts.Count; index++)
        {
            var artifact = command.Artifacts[index];
            if (artifact.PdfSourceOrdinal is int pdfSourceIndex && (pdfSourceIndex < 0 || pdfSourceIndex >= index || !artifact.MediaType.Equals("application/pdf", StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException("A PDF must reference an earlier source artifact.");
            if (artifact.EmailSourceOrdinal is int sourceIndex && (sourceIndex < 0 || sourceIndex >= index))
                throw new ArgumentException("An email attachment must reference an earlier source artifact.");
            if ((artifact.EmailSourceOrdinal is not null || artifact.EmailSourceArtifactId is not null) && artifact.EmailAttachmentIndex is not >= 0)
                throw new ArgumentException("An email attachment requires its original attachment index.");
            if (!artifact.Content.CanRead) throw new ArgumentException("Every artifact stream must be readable.");
            if (string.IsNullOrWhiteSpace(artifact.FileName) || artifact.FileName.Length > 512) throw new ArgumentException("Every artifact requires a valid file name.");
            if (string.IsNullOrWhiteSpace(artifact.MediaType) || artifact.MediaType.Length > 255) throw new ArgumentException("Every artifact requires a valid media type.");
            if (artifact.PageNumber is <= 0) throw new ArgumentException("Page number must be positive.");
            if (artifact.Ordinal < 0 || artifact.Generation <= 0) throw new ArgumentException("Artifact ordinal and generation are invalid.");
        }
    }
}

public static class DocumentContentItemPlanner
{
    public static bool HasMultipleOriginals(IReadOnlyCollection<DocumentArtifactUpload> artifacts) =>
        artifacts.Count(artifact => artifact.ArtifactType == DocumentArtifactType.Original) > 1;

    public static IReadOnlyList<CommitDocumentContentItem> CreateForOriginals(
        IReadOnlyCollection<CommitDocumentArtifact> artifacts) =>
        artifacts
            .Where(artifact => artifact.ArtifactType == DocumentArtifactType.Original)
            .OrderBy(artifact => artifact.Ordinal)
            .ThenBy(artifact => artifact.PageNumber)
            .ThenBy(artifact => artifact.ArtifactId)
            .Select(artifact => new CommitDocumentContentItem(artifact.NewContentItemId ?? Guid.NewGuid(), artifact.ArtifactId))
            .ToArray();
}
