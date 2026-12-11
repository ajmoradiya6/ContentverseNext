using Contentverse.Contracts.Jobs;

namespace Contentverse.Contracts.Queues;

public interface IDocumentJobQueue
{
    ValueTask EnqueueAsync(
        DocumentProcessingJob job,
        CancellationToken cancellationToken = default);

    ValueTask EnqueueFromJobAsync(
        DocumentProcessingJob job,
        DocumentProcessingWriteClaim processingClaim,
        CancellationToken cancellationToken = default);

    ValueTask<DocumentProcessingJob?> DequeueAsync(
        IReadOnlySet<DocumentJobType> supportedJobTypes,
        CancellationToken cancellationToken = default);

    ValueTask<bool> RenewLeaseAsync(
        string tenantId,
        Guid jobId,
        Guid leaseId,
        int attempt,
        CancellationToken cancellationToken = default);

    ValueTask CompleteAsync(
        DocumentProcessingResult result,
        CancellationToken cancellationToken = default);
}
