namespace Contentverse.Modules.Repository;

public enum DocumentArtifactType
{
    Original,
    Page,
    Thumbnail,
    Annotation,
    Preview,
    ExtractedText,
    Redaction,
    Signature,
    PageMetadata,
    Other
}

public sealed record DocumentRecord(
    Guid DocumentId,
    string TenantId,
    Guid? RoomId,
    string Name,
    Guid? CurrentVersionId,
    string ContentType,
    long SizeBytes,
    string Status,
    long RowVersion,
    DateTimeOffset CreatedAt);

public sealed record DocumentVersionRecord(
    Guid VersionId,
    int VersionNumber,
    int RevisionNumber,
    string State,
    string? Comment,
    string CreatedBy,
    DateTimeOffset CreatedAt);

public sealed record DocumentArtifactRecord(
    Guid ArtifactId,
    Guid ObjectId,
    DocumentArtifactType ArtifactType,
    int? PageNumber,
    int Ordinal,
    int Generation,
    string OriginalFileName,
    string MediaType,
    long SizeBytes,
    string PlaintextSha256,
    DateTimeOffset CreatedAt);

public sealed record DocumentManifest(
    DocumentRecord Document,
    DocumentVersionRecord Version,
    IReadOnlyList<DocumentArtifactRecord> Artifacts);

public sealed record DocumentListItem(
    Guid DocumentId,
    Guid? RoomId,
    string Name,
    string ContentType,
    long SizeBytes,
    string Status,
    long RowVersion,
    Guid? CurrentVersionId,
    int? VersionNumber,
    int? RevisionNumber,
    string? ModifiedBy,
    DateTimeOffset CreatedAt,
    DateTimeOffset ModifiedAt);

public sealed record DocumentListPage(
    IReadOnlyList<DocumentListItem> Items,
    long Total,
    int Skip,
    int Take);

public sealed record StoredObjectDescriptor(
    Guid ObjectId,
    string StorageId,
    string ObjectKey,
    long PlaintextSizeBytes,
    long CiphertextSizeBytes,
    string PlaintextSha256,
    string EncryptionAlgorithm,
    string EncryptionKeyId,
    int EncryptionChunkSize);

public sealed record CommitDocumentArtifact(
    Guid ArtifactId,
    StoredObjectDescriptor StoredObject,
    DocumentArtifactType ArtifactType,
    int? PageNumber,
    int Ordinal,
    int Generation,
    string OriginalFileName,
    string MediaType,
    Guid? SupersedesArtifactId);

public sealed record CommitDocumentVersionCommand(
    string TenantId,
    Guid? RoomId,
    Guid DocumentId,
    bool IsNewDocument,
    string DocumentName,
    string ContentType,
    long SizeBytes,
    Guid VersionId,
    string? Comment,
    string ActorUserId,
    string StorageProviderType,
    string StorageDisplayName,
    IReadOnlyList<CommitDocumentArtifact> Artifacts);

public sealed record ArtifactStorageLocator(
    Guid ArtifactId,
    string TenantId,
    string StorageId,
    string ObjectKey,
    string EncryptionKeyId,
    string MediaType,
    string OriginalFileName,
    long PlaintextSizeBytes,
    string PlaintextSha256);

public sealed record DocumentArtifactUpload(
    Stream Content,
    string FileName,
    string MediaType,
    DocumentArtifactType ArtifactType,
    int? PageNumber = null,
    int Ordinal = 0,
    int Generation = 1,
    Guid? SupersedesArtifactId = null);

public sealed record CreateDocumentContentCommand(
    string TenantId,
    Guid? RoomId,
    Guid? DocumentId,
    string Name,
    string? Comment,
    string ActorUserId,
    IReadOnlyList<DocumentArtifactUpload> Artifacts);
