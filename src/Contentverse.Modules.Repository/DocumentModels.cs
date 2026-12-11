using Contentverse.Contracts.Jobs;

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
    DateTimeOffset CreatedAt,
    Guid? FolderId = null,
    Guid? DocumentTypeId = null,
    string? DocumentTypeCode = null,
    string? DocumentTypeName = null);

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
    IReadOnlyList<DocumentArtifactRecord> Artifacts,
    DocumentClassificationRecord? Classification = null);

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
    DateTimeOffset ModifiedAt,
    Guid? FolderId = null,
    Guid? DocumentTypeId = null,
    string? DocumentTypeCode = null,
    string? DocumentTypeName = null,
    IReadOnlyDictionary<Guid, string?>? CustomFieldValues = null,
    string? WorkflowStatus = null,
    string? WorkflowStage = null,
    DateTimeOffset? WorkflowDueAt = null,
    string? WorkflowSlaState = null,
    int? MissingEvidenceCount = null,
    string? WorkflowOwnerUserId = null,
    string? WorkflowCurrentAssignee = null,
    int? EvidenceTotal = null,
    int? EvidenceAccepted = null,
    string? ExternalResponseStatus = null,
    DateTimeOffset? LastExternalContactAt = null,
    DateTimeOffset? LastActivityAt = null);

public sealed record DocumentMetadataValueRecord(
    Guid FieldId,
    string FieldKey,
    string Label,
    string FieldType,
    string? ValueJson,
    bool IsSearchable,
    bool IsSensitive,
    string UniquenessScope);

public sealed record DocumentClassificationRecord(
    Guid DocumentTypeId,
    string DocumentTypeCode,
    string DocumentTypeName,
    long DocumentTypeRowVersion,
    IReadOnlyList<DocumentMetadataValueRecord> Metadata);

public sealed record DocumentListPage(
    IReadOnlyList<DocumentListItem> Items,
    long Total,
    int Skip,
    int Take);

public sealed record DocumentContentCursor(
    int Ordinal,
    Guid ContentItemId);

public sealed record DocumentContentItemRecord(
    Guid ContentItemId,
    Guid DocumentId,
    Guid ContentItemVersionId,
    Guid DocumentVersionId,
    Guid ArtifactId,
    string Name,
    string MediaType,
    long SizeBytes,
    string PlaintextSha256,
    int Ordinal,
    string Status,
    int VersionNumber,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record DocumentContentSearchResult(
    DocumentContentItemRecord File,
    Guid? RoomId,
    Guid? FolderId,
    string DocumentName,
    string DocumentStatus,
    string? DocumentTypeName);

public sealed record DocumentContentItemPage(
    IReadOnlyList<DocumentContentItemRecord> Items,
    long Total,
    DocumentContentCursor? NextCursor,
    int Take);

public sealed record DocumentVersionHistoryItem(
    Guid VersionId,
    int VersionNumber,
    int RevisionNumber,
    string State,
    string? Comment,
    string CreatedBy,
    DateTimeOffset CreatedAt,
    bool IsCurrent,
    int ContentItemCount,
    long SizeBytes);

public sealed record DocumentVersionHistoryPage(
    IReadOnlyList<DocumentVersionHistoryItem> Items,
    long Total,
    int Skip,
    int Take);

public sealed record DocumentContentItemVersionHistoryItem(
    Guid ContentItemVersionId,
    Guid DocumentVersionId,
    Guid ArtifactId,
    int VersionNumber,
    string Name,
    string MediaType,
    long SizeBytes,
    string PlaintextSha256,
    string? Comment,
    string CreatedBy,
    DateTimeOffset CreatedAt,
    bool IsCurrent);

public sealed record DocumentContentItemVersionHistoryPage(
    IReadOnlyList<DocumentContentItemVersionHistoryItem> Items,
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
    Guid? SupersedesArtifactId,
    Guid? EmailSourceArtifactId = null, int? EmailAttachmentIndex = null,
    Guid? PdfSourceArtifactId = null, Guid? NewContentItemId = null);

public sealed record CommitDocumentContentItem(
    Guid ContentItemId,
    Guid ArtifactId);

public sealed record CommitDocumentMetadataValue(
    Guid FieldId,
    string FieldKey,
    string Label,
    string FieldType,
    string? ValueJson,
    bool IsSearchable,
    bool IsSensitive,
    string UniquenessScope,
    string? NormalizedValueHash);

public sealed record CommitDocumentClassification(
    Guid DocumentTypeId,
    string DocumentTypeCode,
    string DocumentTypeName,
    long DocumentTypeRowVersion,
    IReadOnlyList<CommitDocumentMetadataValue> Metadata);

public sealed record UpdateDocumentMetadataCommand(
    string TenantId,
    Guid DocumentId,
    Guid DocumentTypeId,
    long ExpectedDocumentRowVersion,
    IReadOnlyList<CommitDocumentMetadataValue> Metadata,
    IReadOnlyCollection<Guid> MutableFieldIds,
    string ChangedBy,
    Guid? WorkflowInstanceId = null,
    Guid? WorkflowNodeId = null,
    string? WorkflowStage = null);

public sealed class DocumentMetadataConcurrencyException(string message) : InvalidOperationException(message);

public sealed record CommitDocumentContentItemChange(
    Guid ContentItemId,
    Guid ArtifactId);

public sealed record WorkflowDocumentContentCommitContext(
    Guid WorkItemId,
    int FileCount);

public sealed record WorkflowEvidenceContentCommitContext(
    Guid EvidenceRequirementId,
    Guid ContentItemId,
    Guid? SuppliedByParticipantId,
    string ArrivalChannel,
    long ExpectedRequirementRowVersion,
    Guid ExternalRequestId,
    string SubmissionIdempotencyKey,
    Guid? NodeId = null);

public sealed class WorkflowEvidenceContentCommitException(string code, string message)
    : InvalidOperationException(message)
{
    public string Code { get; } = code;
}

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
    IReadOnlyList<CommitDocumentArtifact> Artifacts,
    Guid? FolderId = null,
    Guid? TargetContentItemId = null,
    bool CreateContentItem = false,
    IReadOnlyList<CommitDocumentContentItem>? NewContentItems = null,
    CommitDocumentClassification? Classification = null,
    CommitDocumentWorkflowSelection? WorkflowSelection = null,
    IReadOnlyList<CommitDocumentContentItemChange>? ContentItemChanges = null,
    Guid? ExpectedBaseVersionId = null,
    DocumentProcessingWriteClaim? ProcessingClaim = null,
    WorkflowDocumentContentCommitContext? WorkflowContentContext = null,
    WorkflowEvidenceContentCommitContext? EvidenceContentContext = null);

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

public sealed record ContentThumbnailArtifact(
    Guid ContentItemVersionId,
    string Profile,
    ArtifactStorageLocator Artifact);

public sealed record CommitContentThumbnailCommand(
    string TenantId,
    Guid DocumentId,
    Guid ContentItemVersionId,
    Guid ArtifactId,
    StoredObjectDescriptor StoredObject,
    string Profile,
    string OriginalFileName,
    string MediaType,
    string ActorUserId,
    int Generation);

public sealed record DocumentArtifactUpload(
    Stream Content,
    string FileName,
    string MediaType,
    DocumentArtifactType ArtifactType,
    int? PageNumber = null,
    int Ordinal = 0,
    int Generation = 1,
    Guid? SupersedesArtifactId = null,
    int? EmailSourceOrdinal = null, Guid? EmailSourceArtifactId = null, int? EmailAttachmentIndex = null,
    int? PdfSourceOrdinal = null, Guid? NewContentItemId = null);

public sealed record CreateDocumentContentCommand(
    string TenantId,
    Guid? RoomId,
    Guid? DocumentId,
    string Name,
    string? Comment,
    string ActorUserId,
    IReadOnlyList<DocumentArtifactUpload> Artifacts,
    Guid? FolderId = null,
    Guid? ContentItemId = null,
    CommitDocumentClassification? Classification = null,
    CommitDocumentWorkflowSelection? WorkflowSelection = null,
    DocumentProcessingWriteClaim? ProcessingClaim = null,
    WorkflowDocumentContentCommitContext? WorkflowContentContext = null,
    WorkflowEvidenceContentCommitContext? EvidenceContentContext = null);

public sealed record DocumentContentItemVersionUpload(
    Guid ContentItemId,
    DocumentArtifactUpload Artifact);

public sealed record CreateDocumentContentItemVersionsCommand(
    string TenantId,
    Guid? RoomId,
    string Name,
    string? Comment,
    string ActorUserId,
    IReadOnlyList<DocumentContentItemVersionUpload> Items,
    Guid BaseDocumentVersionId,
    Guid? FolderId = null);

public sealed record CreateDocumentContentItemVersionCommand(
    string TenantId,
    Guid? RoomId,
    string Name,
    string? Comment,
    string ActorUserId,
    Guid ContentItemId,
    IReadOnlyList<DocumentArtifactUpload> Artifacts,
    Guid BaseDocumentVersionId,
    Guid? FolderId = null);

public sealed record CommitDocumentWorkflowSelection(
    Guid WorkflowId,
    int WorkflowVersionNumber);

public sealed record EmailAttachmentInfo(string? SourceName, Guid? SourceArtifactId, bool Extracted);
