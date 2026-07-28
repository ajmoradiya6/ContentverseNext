using Contentverse.Contracts.Jobs;
using Contentverse.Contracts.Services;

namespace Contentverse.Worker.Office;

public sealed class OfficeWorkerCapabilityProvider : IWorkerCapabilityProvider
{
    public WorkerCapability GetCapability() => new(
        ServiceName: "Contentverse.Worker.Office",
        SupportedJobTypes: new HashSet<DocumentJobType>
        {
            DocumentJobType.ConvertOfficeDocument
        });
}
