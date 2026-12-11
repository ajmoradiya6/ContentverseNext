using Contentverse.Contracts.Jobs;

namespace Contentverse.Modules.Repository;

public static class DocumentAiJobMetadata
{
    public const string DocumentId = "documentId";
    public const string VersionId = "documentVersionId";
    public const string RoomId = "roomId";
    public const string Question = "question";
}

public sealed record DocumentSemanticIndexStatus(
    Guid DocumentId,
    Guid VersionId,
    string Status,
    string EmbeddingModelId,
    int ChunkCount,
    string? ErrorCode,
    string? ErrorMessage,
    DateTimeOffset UpdatedAt);

public sealed record DocumentSemanticChunk(
    Guid ChunkId,
    int PageNumber,
    int ChunkOrdinal,
    string Text,
    IReadOnlyList<float> Embedding);

public sealed record ReplaceDocumentSemanticIndexCommand(
    string TenantId,
    Guid RoomId,
    Guid DocumentId,
    Guid VersionId,
    Guid ProcessingJobId,
    Guid LeaseId,
    int Attempt,
    string EmbeddingModelId,
    IReadOnlyList<DocumentSemanticChunk> Chunks,
    DateTimeOffset IndexedAt);

public sealed record DocumentSemanticMatch(
    Guid ChunkId,
    int PageNumber,
    int ChunkOrdinal,
    string Text,
    double Score);

public sealed record SaveDocumentQuestionAnswerCommand(
    Guid JobId,
    Guid LeaseId,
    int Attempt,
    string TenantId,
    Guid DocumentId,
    Guid VersionId,
    string Question,
    string ModelId,
    string AnswerJson,
    DateTimeOffset CompletedAt);

public sealed record DocumentQuestionAnswerJob(
    Guid JobId,
    Guid DocumentId,
    Guid VersionId,
    string Status,
    string Question,
    string ModelId,
    string? AnswerJson,
    string? ErrorCode,
    string? ErrorMessage,
    DateTimeOffset CreatedAt,
    DateTimeOffset? CompletedAt);

public interface IDocumentSemanticIndexRepository
{
    ValueTask<DocumentSemanticIndexStatus?> FindStatusAsync(
        string tenantId, Guid documentId, Guid versionId, CancellationToken cancellationToken = default);

    ValueTask MarkQueuedAsync(
        string tenantId, Guid roomId, Guid documentId, Guid versionId, string embeddingModelId,
        CancellationToken cancellationToken = default);

    ValueTask MarkQueuedFromJobAsync(
        string tenantId, Guid roomId, Guid documentId, Guid versionId, string embeddingModelId,
        Guid processingJobId, Guid leaseId, int attempt, CancellationToken cancellationToken = default);

    ValueTask MarkQueuedFromCaptureJobAsync(
        string tenantId, Guid roomId, Guid documentId, Guid versionId, string embeddingModelId,
        Guid captureSessionId, DocumentProcessingWriteClaim processingClaim,
        CancellationToken cancellationToken = default);

    ValueTask ReplaceAsync(
        ReplaceDocumentSemanticIndexCommand command, CancellationToken cancellationToken = default);

    ValueTask MarkFailedFromJobAsync(
        string tenantId, Guid documentId, Guid versionId, Guid processingJobId, Guid leaseId, int attempt,
        string errorCode, string errorMessage, CancellationToken cancellationToken = default);

    ValueTask<IReadOnlyList<DocumentSemanticMatch>> SearchAsync(
        string tenantId, Guid documentId, Guid versionId, IReadOnlyList<float> queryEmbedding, int limit,
        CancellationToken cancellationToken = default);

    ValueTask SaveAnswerAsync(
        SaveDocumentQuestionAnswerCommand command, CancellationToken cancellationToken = default);

    ValueTask<DocumentQuestionAnswerJob?> FindAnswerJobAsync(
        string tenantId, Guid jobId, CancellationToken cancellationToken = default);
}
