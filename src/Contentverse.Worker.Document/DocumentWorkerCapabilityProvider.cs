using Contentverse.Contracts.Jobs;
using Contentverse.Contracts.Services;

namespace Contentverse.Worker.Document;

public sealed class DocumentWorkerCapabilityProvider : IWorkerCapabilityProvider
{
    public WorkerCapability GetCapability() => new(
        ServiceName: "Contentverse.Worker.Document",
        SupportedJobTypes: new HashSet<DocumentJobType>
        {
            DocumentJobType.NormalizeDocument,
            DocumentJobType.GenerateThumbnail,
            DocumentJobType.RenderPreview
        });
}
