using Contentverse.Contracts.Jobs;

namespace Contentverse.Contracts.Services;

public sealed record WorkerCapability(
    string ServiceName,
    IReadOnlySet<DocumentJobType> SupportedJobTypes);
