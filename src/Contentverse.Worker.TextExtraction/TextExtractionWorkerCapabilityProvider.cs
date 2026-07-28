using Contentverse.Contracts.Jobs;
using Contentverse.Contracts.Services;

namespace Contentverse.Worker.TextExtraction;

public sealed class TextExtractionWorkerCapabilityProvider : IWorkerCapabilityProvider
{
    public WorkerCapability GetCapability() => new(
        ServiceName: "Contentverse.Worker.TextExtraction",
        SupportedJobTypes: new HashSet<DocumentJobType>
        {
            DocumentJobType.ExtractText,
            DocumentJobType.RunOcr,
            DocumentJobType.IndexDocument
        });
}
