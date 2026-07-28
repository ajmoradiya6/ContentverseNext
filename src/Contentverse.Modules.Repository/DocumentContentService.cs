namespace Contentverse.Modules.Repository;

public sealed class DocumentContentService(IDocumentRepository repository, IEncryptedObjectStore objectStore) : IDocumentContentService
{
    public ValueTask<DocumentManifest> CreateAsync(CreateDocumentContentCommand command, CancellationToken cancellationToken = default)
        => CommitAsync(command.DocumentId ?? Guid.NewGuid(), isNewDocument: true, command, cancellationToken);

    public ValueTask<DocumentManifest> AddVersionAsync(Guid documentId, CreateDocumentContentCommand command, CancellationToken cancellationToken = default)
        => CommitAsync(documentId, isNewDocument: false, command with { DocumentId = documentId }, cancellationToken);

    public ValueTask<DocumentManifest?> GetManifestAsync(string tenantId, Guid documentId, Guid? versionId = null, CancellationToken cancellationToken = default)
        => repository.GetManifestAsync(tenantId, documentId, versionId, cancellationToken);

    public ValueTask<ArtifactStorageLocator?> FindArtifactAsync(string tenantId, Guid documentId, Guid artifactId, CancellationToken cancellationToken = default)
        => repository.FindArtifactAsync(tenantId, documentId, artifactId, cancellationToken);

    public ValueTask CopyArtifactToAsync(ArtifactStorageLocator artifact, Stream destination, CancellationToken cancellationToken = default)
        => objectStore.CopyToAsync(artifact.TenantId, artifact, destination, cancellationToken);

    private async ValueTask<DocumentManifest> CommitAsync(Guid documentId, bool isNewDocument, CreateDocumentContentCommand command, CancellationToken cancellationToken)
    {
        Validate(command);
        var versionId = Guid.NewGuid();
        var committed = new List<CommitDocumentArtifact>(command.Artifacts.Count);

        try
        {
            foreach (var input in command.Artifacts)
            {
                var objectId = Guid.NewGuid();
                var objectKey = DocumentObjectKey.Create(command.TenantId, documentId, versionId, objectId);
                var stored = await objectStore.PutAsync(command.TenantId, objectKey, input.Content, cancellationToken);
                committed.Add(new CommitDocumentArtifact(
                    Guid.NewGuid(), stored, input.ArtifactType, input.PageNumber, input.Ordinal, input.Generation,
                    Path.GetFileName(input.FileName), input.MediaType, input.SupersedesArtifactId));
            }

            var primary = committed.FirstOrDefault(x => x.ArtifactType == DocumentArtifactType.Original) ?? committed[0];
            return await repository.CommitVersionAsync(
                new CommitDocumentVersionCommand(
                    command.TenantId, command.RoomId, documentId, isNewDocument, command.Name,
                    primary.MediaType, committed.Sum(x => x.StoredObject.PlaintextSizeBytes), versionId,
                    command.Comment, command.ActorUserId, objectStore.ProviderType, objectStore.DisplayName, committed),
                cancellationToken);
        }
        catch
        {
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

        foreach (var artifact in command.Artifacts)
        {
            if (!artifact.Content.CanRead) throw new ArgumentException("Every artifact stream must be readable.");
            if (string.IsNullOrWhiteSpace(artifact.FileName) || artifact.FileName.Length > 512) throw new ArgumentException("Every artifact requires a valid file name.");
            if (string.IsNullOrWhiteSpace(artifact.MediaType) || artifact.MediaType.Length > 255) throw new ArgumentException("Every artifact requires a valid media type.");
            if (artifact.PageNumber is <= 0) throw new ArgumentException("Page number must be positive.");
            if (artifact.Ordinal < 0 || artifact.Generation <= 0) throw new ArgumentException("Artifact ordinal and generation are invalid.");
        }
    }
}
