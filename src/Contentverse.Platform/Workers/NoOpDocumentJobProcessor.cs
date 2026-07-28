using Contentverse.Contracts.Jobs;
using Contentverse.Contracts.Services;

namespace Contentverse.Platform.Workers;

public sealed class NoOpDocumentJobProcessor(string serviceName) : IDocumentJobProcessor
{
    public ValueTask<DocumentProcessingResult> ProcessAsync(
        DocumentProcessingJob job,
        CancellationToken cancellationToken = default)
    {
        var result = new DocumentProcessingResult(
            job.JobId,
            job.TenantId,
            job.JobType,
            Succeeded: false,
            Status: $"{serviceName} is not connected to a real processor yet.",
            OutputObjectKey: null,
            ErrorCode: "ProcessorNotConfigured",
            ErrorMessage: "This worker boundary exists, but the processor implementation is pending.",
            CompletedAt: DateTimeOffset.UtcNow);

        return ValueTask.FromResult(result);
    }
}
