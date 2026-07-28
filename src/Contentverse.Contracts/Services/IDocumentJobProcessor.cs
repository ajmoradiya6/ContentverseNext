using Contentverse.Contracts.Jobs;

namespace Contentverse.Contracts.Services;

public interface IDocumentJobProcessor
{
    ValueTask<DocumentProcessingResult> ProcessAsync(
        DocumentProcessingJob job,
        CancellationToken cancellationToken = default);
}
