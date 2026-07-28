using Contentverse.Contracts.Jobs;

namespace Contentverse.Contracts.Queues;

public interface IDocumentJobQueue
{
    ValueTask EnqueueAsync(
        DocumentProcessingJob job,
        CancellationToken cancellationToken = default);

    ValueTask<DocumentProcessingJob?> DequeueAsync(
        IReadOnlySet<DocumentJobType> supportedJobTypes,
        CancellationToken cancellationToken = default);

    ValueTask CompleteAsync(
        DocumentProcessingResult result,
        CancellationToken cancellationToken = default);
}
