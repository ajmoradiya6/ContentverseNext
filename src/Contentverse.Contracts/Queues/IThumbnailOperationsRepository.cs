namespace Contentverse.Contracts.Queues;

public sealed record ThumbnailOperationsHealth(
    long EligibleContentCount,
    long PersistedThumbnailCount,
    long MissingThumbnailCount,
    long QueuedCount,
    long ProcessingCount,
    long RetryingCount,
    long DeadLetteredCount,
    long StoredBytes,
    DateTimeOffset SampledAt,
    IReadOnlyList<ThumbnailJobFailure> RecentFailures);

public sealed record ThumbnailJobFailure(
    Guid JobId,
    string FileName,
    int Attempts,
    string? ErrorCode,
    string? ErrorMessage,
    DateTimeOffset UpdatedAt);

public sealed record ThumbnailBackfillCandidate(
    Guid DocumentId,
    Guid ContentItemId,
    Guid ContentItemVersionId,
    Guid DocumentVersionId,
    Guid SourceArtifactId,
    string SourceObjectKey,
    string FileName,
    string MediaType,
    DateTimeOffset CreatedAt);

public interface IThumbnailOperationsRepository
{
    ValueTask<ThumbnailOperationsHealth> GetHealthAsync(
        string tenantId,
        string profile,
        CancellationToken cancellationToken = default);

    ValueTask<IReadOnlyList<ThumbnailBackfillCandidate>> ListBackfillCandidatesAsync(
        string tenantId,
        string profile,
        int limit,
        CancellationToken cancellationToken = default);
}
