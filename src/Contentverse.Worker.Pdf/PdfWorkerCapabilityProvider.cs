using Contentverse.Contracts.Jobs;
using Contentverse.Contracts.Services;

namespace Contentverse.Worker.Pdf;

public sealed class PdfWorkerCapabilityProvider : IWorkerCapabilityProvider
{
    public WorkerCapability GetCapability() => new(
        ServiceName: "Contentverse.Worker.Pdf",
        SupportedJobTypes: new HashSet<DocumentJobType>
        {
            DocumentJobType.RenderPdf,
            DocumentJobType.SplitPdf,
            DocumentJobType.MergePdf
        });
}
