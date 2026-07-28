namespace Contentverse.Contracts.Jobs;

public sealed record DocumentProcessingJob(
    Guid JobId,
    string TenantId,
    string RequestedByUserId,
    DocumentJobType JobType,
    string SourceObjectKey,
    string? TargetObjectKey,
    IReadOnlyDictionary<string, string> Metadata,
    DateTimeOffset CreatedAt);
