namespace Contentverse.Modules.Capture;

public sealed record CaptureManifestDocumentDefinition(
    string ExternalDocumentId,
    int Ordinal,
    string DocumentName,
    Guid DocumentTypeId,
    IReadOnlyDictionary<string, string?> IndexFields,
    IReadOnlyList<string> FileReferences);

public sealed record CreateCaptureManifestBatchCommand(
    Guid ManifestBatchId,
    string TenantId,
    string ExternalBatchId,
    string SchemaVersion,
    Guid RoomId,
    Guid? DocumentTypeId,
    string InitiatedBy,
    IReadOnlyList<CaptureManifestDocumentDefinition> Documents);

public sealed record CaptureManifestBatch(
    Guid ManifestBatchId,
    string TenantId,
    string ExternalBatchId,
    string SchemaVersion,
    Guid RoomId,
    Guid? DocumentTypeId,
    string InitiatedBy,
    string Status,
    int DocumentCount,
    int FileCount,
    int ReadyCount,
    int ActiveCount,
    int NeedsReviewCount,
    int CompletedCount,
    int FailedCount,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record CaptureManifestItem(
    Guid ManifestItemId,
    Guid ManifestBatchId,
    string ExternalDocumentId,
    int Ordinal,
    string DocumentName,
    Guid DocumentTypeId,
    int FileCount,
    Guid? SessionId,
    Guid? DocumentId,
    string Status,
    string? FailureCode,
    string? FailureMessage,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record CaptureManifestBatchCreated(CaptureManifestBatch Batch, bool AlreadyExisted);

public interface ICaptureManifestRepository
{
    ValueTask<CaptureManifestBatchCreated> CreateManifestBatchAsync(
        CreateCaptureManifestBatchCommand command, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<CaptureManifestBatch>> ListManifestBatchesAsync(
        string tenantId, int limit, CancellationToken cancellationToken = default);
    ValueTask<CaptureManifestBatch?> FindManifestBatchAsync(
        string tenantId, Guid manifestBatchId, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<CaptureManifestItem>> ListManifestItemsAsync(
        string tenantId, Guid manifestBatchId, CancellationToken cancellationToken = default);
    ValueTask<CaptureManifestItem?> FindManifestItemAsync(
        string tenantId, Guid manifestBatchId, string externalDocumentId,
        CancellationToken cancellationToken = default);
    ValueTask<bool> LinkManifestItemAsync(
        string tenantId, Guid manifestBatchId, string externalDocumentId, Guid sessionId,
        CancellationToken cancellationToken = default);
}
