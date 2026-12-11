namespace Contentverse.Modules.Repository;

public interface IDocumentRepository
{
    ValueTask<EmailAttachmentInfo> GetEmailAttachmentInfoAsync(string tenantId, Guid documentId, Guid artifactId, CancellationToken ct = default) => ValueTask.FromResult(new EmailAttachmentInfo(null, null, false));
    ValueTask<Guid?> FindPdfSourceArtifactAsync(string tenantId, Guid documentId, Guid pdfArtifactId,
        CancellationToken cancellationToken = default) => ValueTask.FromResult<Guid?>(null);

    ValueTask<DocumentListPage> ListAsync(
        string tenantId,
        Guid? roomId,
        IReadOnlyCollection<Guid>? allowedRoomIds,
        string? search,
        int skip,
        int take,
        CancellationToken cancellationToken = default,
        DocumentAccessPrincipal? accessPrincipal = null);
    ValueTask<DocumentRecord?> FindByIdAsync(string tenantId, Guid documentId, CancellationToken cancellationToken = default);
    ValueTask<DocumentContentItemPage> ListContentItemsAsync(
        string tenantId,
        Guid documentId,
        Guid? documentVersionId,
        string? search,
        DocumentContentCursor? cursor,
        int take,
        CancellationToken cancellationToken = default);
    ValueTask<DocumentContentItemRecord?> FindContentItemAsync(
        string tenantId,
        Guid documentId,
        Guid contentItemId,
        CancellationToken cancellationToken = default);
    ValueTask<DocumentContentItemRecord?> FindContentItemAtVersionAsync(
        string tenantId,
        Guid documentId,
        Guid contentItemId,
        Guid documentVersionId,
        CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<DocumentContentSearchResult>> SearchContentItemsAsync(
        string tenantId,
        IReadOnlyCollection<Guid> allowedRoomIds,
        string name,
        int take,
        CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<DocumentContentSearchResult>> SuggestContentItemsAsync(
        string tenantId,
        IReadOnlyCollection<Guid> allowedRoomIds,
        string namePrefix,
        int take,
        CancellationToken cancellationToken = default);
    ValueTask<DocumentVersionHistoryPage> ListVersionsAsync(
        string tenantId,
        Guid documentId,
        int skip,
        int take,
        CancellationToken cancellationToken = default);
    ValueTask<DocumentContentItemVersionHistoryPage> ListContentItemVersionsAsync(
        string tenantId,
        Guid documentId,
        Guid contentItemId,
        int skip,
        int take,
        CancellationToken cancellationToken = default);
    ValueTask<DocumentManifest> RestoreVersionAsync(
        string tenantId,
        Guid documentId,
        Guid sourceVersionId,
        string actorUserId,
        string? comment,
        CancellationToken cancellationToken = default);
    ValueTask<DocumentManifest> RestoreContentItemVersionAsync(
        string tenantId,
        Guid documentId,
        Guid contentItemId,
        Guid sourceItemVersionId,
        string actorUserId,
        string? comment,
        CancellationToken cancellationToken = default);
    ValueTask<DocumentManifest> ReorderContentItemsAsync(
        string tenantId,
        Guid documentId,
        IReadOnlyList<Guid> orderedContentItemIds,
        string actorUserId,
        CancellationToken cancellationToken = default);
    ValueTask<DocumentManifest> RemoveContentItemsAsync(
        string tenantId,
        Guid documentId,
        IReadOnlyList<Guid> contentItemIds,
        string actorUserId,
        string? comment,
        CancellationToken cancellationToken = default);
    ValueTask<DocumentManifest?> GetManifestAsync(string tenantId, Guid documentId, Guid? versionId = null, CancellationToken cancellationToken = default);
    ValueTask<DocumentManifest> UpdateMetadataAsync(
        UpdateDocumentMetadataCommand command,
        CancellationToken cancellationToken = default);
    ValueTask<ArtifactStorageLocator?> FindArtifactAsync(string tenantId, Guid documentId, Guid artifactId, CancellationToken cancellationToken = default);
    ValueTask<DocumentManifest> CommitVersionAsync(CommitDocumentVersionCommand command, CancellationToken cancellationToken = default);
}

public sealed record DocumentAccessPrincipal(
    string UserId,
    Guid? CanonicalUserId,
    IReadOnlyCollection<string> Roles,
    IReadOnlyCollection<Guid> AccessProfileIds,
    IReadOnlySet<string>? ExternalGroups = null,
    bool IsTenantAdministrator = false,
    bool CanManageLicensing = false,
    bool CanViewDocuments = true,
    bool CanManageDocuments = false);

public interface IDocumentAccessPolicy
{
    ValueTask<bool> CanReadAsync(
        string tenantId,
        Guid documentId,
        DocumentAccessPrincipal principal,
        CancellationToken cancellationToken = default);

    ValueTask<IReadOnlySet<Guid>> FilterReadableAsync(
        string tenantId,
        IReadOnlyCollection<Guid> documentIds,
        DocumentAccessPrincipal principal,
        CancellationToken cancellationToken = default);
}

public interface IAdvancedSearchRepository
{
    ValueTask<IReadOnlyList<AdvancedSearchField>> ListFieldsAsync(
        string tenantId,
        Guid roomId,
        Guid? documentTypeId,
        CancellationToken cancellationToken = default);
    ValueTask<DocumentListPage> SearchAsync(
        string tenantId,
        AdvancedSearchRequest request,
        CancellationToken cancellationToken = default,
        DocumentAccessPrincipal? accessPrincipal = null);
    ValueTask<IReadOnlyList<SavedAdvancedSearch>> ListSavedAsync(
        string tenantId,
        string userId,
        CancellationToken cancellationToken = default);
    ValueTask<SavedAdvancedSearch> SaveAsync(
        SaveAdvancedSearchCommand command,
        CancellationToken cancellationToken = default);
    ValueTask DeleteSavedAsync(
        string tenantId,
        string userId,
        Guid savedSearchId,
        long expectedRowVersion,
        CancellationToken cancellationToken = default);
}

public interface IContentThumbnailArtifactRepository
{
    ValueTask<ContentThumbnailArtifact?> FindAsync(
        string tenantId,
        Guid documentId,
        Guid contentItemVersionId,
        string profile,
        CancellationToken cancellationToken = default);

    ValueTask<ContentThumbnailArtifact> CommitAsync(
        CommitContentThumbnailCommand command,
        CancellationToken cancellationToken = default);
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
    ValueTask<DocumentManifest> AddContentItemVersionsAsync(Guid documentId, CreateDocumentContentItemVersionsCommand command, CancellationToken cancellationToken = default);
    ValueTask<DocumentManifest> AddContentItemVersionAsync(Guid documentId, CreateDocumentContentItemVersionCommand command, CancellationToken cancellationToken = default);
    ValueTask<DocumentManifest> AddContentItemAsync(Guid documentId, CreateDocumentContentCommand command, CancellationToken cancellationToken = default);
    ValueTask<DocumentManifest> AddContentItemsAsync(Guid documentId, CreateDocumentContentCommand command, CancellationToken cancellationToken = default);
    ValueTask<DocumentContentItemPage> ListContentItemsAsync(
        string tenantId,
        Guid documentId,
        Guid? documentVersionId,
        string? search,
        DocumentContentCursor? cursor,
        int take,
        CancellationToken cancellationToken = default);
    ValueTask<DocumentContentItemRecord?> FindContentItemAsync(
        string tenantId,
        Guid documentId,
        Guid contentItemId,
        CancellationToken cancellationToken = default);
    ValueTask<DocumentContentItemRecord?> FindContentItemAtVersionAsync(
        string tenantId,
        Guid documentId,
        Guid contentItemId,
        Guid documentVersionId,
        CancellationToken cancellationToken = default);
    ValueTask<DocumentVersionHistoryPage> ListVersionsAsync(
        string tenantId,
        Guid documentId,
        int skip,
        int take,
        CancellationToken cancellationToken = default);
    ValueTask<DocumentContentItemVersionHistoryPage> ListContentItemVersionsAsync(
        string tenantId,
        Guid documentId,
        Guid contentItemId,
        int skip,
        int take,
        CancellationToken cancellationToken = default);
    ValueTask<DocumentManifest> RestoreVersionAsync(
        string tenantId,
        Guid documentId,
        Guid sourceVersionId,
        string actorUserId,
        string? comment,
        CancellationToken cancellationToken = default);
    ValueTask<DocumentManifest> RestoreContentItemVersionAsync(
        string tenantId,
        Guid documentId,
        Guid contentItemId,
        Guid sourceItemVersionId,
        string actorUserId,
        string? comment,
        CancellationToken cancellationToken = default);
    ValueTask<DocumentManifest> ReorderContentItemsAsync(
        string tenantId,
        Guid documentId,
        IReadOnlyList<Guid> orderedContentItemIds,
        string actorUserId,
        CancellationToken cancellationToken = default);
    ValueTask<DocumentManifest> RemoveContentItemsAsync(
        string tenantId,
        Guid documentId,
        IReadOnlyList<Guid> contentItemIds,
        string actorUserId,
        string? comment,
        CancellationToken cancellationToken = default);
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
