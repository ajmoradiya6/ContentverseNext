namespace Contentverse.Modules.Repository;

public interface IDocumentRepository
{
    ValueTask<DocumentListPage> ListAsync(
        string tenantId,
        Guid? roomId,
        IReadOnlyCollection<Guid>? allowedRoomIds,
        string? search,
        int skip,
        int take,
        CancellationToken cancellationToken = default);
    ValueTask<DocumentRecord?> FindByIdAsync(string tenantId, Guid documentId, CancellationToken cancellationToken = default);
    ValueTask<DocumentManifest?> GetManifestAsync(string tenantId, Guid documentId, Guid? versionId = null, CancellationToken cancellationToken = default);
    ValueTask<ArtifactStorageLocator?> FindArtifactAsync(string tenantId, Guid documentId, Guid artifactId, CancellationToken cancellationToken = default);
    ValueTask<DocumentManifest> CommitVersionAsync(CommitDocumentVersionCommand command, CancellationToken cancellationToken = default);
}

public interface IEncryptedObjectStore
{
    string StorageId { get; }
    string ProviderType { get; }
    string DisplayName { get; }
    ValueTask<StoredObjectDescriptor> PutAsync(string tenantId, string objectKey, Stream plaintext, CancellationToken cancellationToken = default);
    ValueTask CopyToAsync(string tenantId, ArtifactStorageLocator artifact, Stream destination, CancellationToken cancellationToken = default);
    ValueTask DeleteAsync(string tenantId, string objectKey, CancellationToken cancellationToken = default);
}

public interface IDocumentContentService
{
    ValueTask<DocumentManifest> CreateAsync(CreateDocumentContentCommand command, CancellationToken cancellationToken = default);
    ValueTask<DocumentManifest> AddVersionAsync(Guid documentId, CreateDocumentContentCommand command, CancellationToken cancellationToken = default);
    ValueTask<DocumentManifest?> GetManifestAsync(string tenantId, Guid documentId, Guid? versionId = null, CancellationToken cancellationToken = default);
    ValueTask<ArtifactStorageLocator?> FindArtifactAsync(string tenantId, Guid documentId, Guid artifactId, CancellationToken cancellationToken = default);
    ValueTask CopyArtifactToAsync(ArtifactStorageLocator artifact, Stream destination, CancellationToken cancellationToken = default);
}

public static class DocumentObjectKey
{
    public static string Create(string tenantId, Guid documentId, Guid versionId, Guid objectId)
    {
        var tenantSegment = string.Concat(tenantId.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '-')).Trim('-');
        if (string.IsNullOrWhiteSpace(tenantSegment)) throw new ArgumentException("Tenant ID cannot produce an empty storage key.", nameof(tenantId));
        return $"tenants/{tenantSegment}/documents/{documentId:N}/versions/{versionId:N}/objects/{objectId:N}.cvobj";
    }
}
