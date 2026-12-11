using Contentverse.Contracts.Jobs;
using Contentverse.Contracts.Services;

namespace Contentverse.Worker.BatchScanning;

public sealed class BatchScanningWorkerCapabilityProvider : IWorkerCapabilityProvider
{
    public WorkerCapability GetCapability() => new(
        ServiceName: "Contentverse.Worker.BatchScanning",
        SupportedJobTypes: new HashSet<DocumentJobType>
        {
            DocumentJobType.BatchScanImport,
            DocumentJobType.CaptureAiInference,
            DocumentJobType.BuildDocumentSemanticIndex,
            DocumentJobType.DocumentQuestionAnswer
        });
}
