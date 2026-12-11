namespace Contentverse.Contracts.Jobs;

public sealed record DocumentProcessingJob(
    Guid JobId,
    string TenantId,
    string RequestedByUserId,
    DocumentJobType JobType,
    string SourceObjectKey,
    string? TargetObjectKey,
    IReadOnlyDictionary<string, string> Metadata,
    DateTimeOffset CreatedAt,
    int Priority = 100,
    int Attempt = 0,
    Guid? LeaseId = null);

public sealed record DocumentProcessingWriteClaim(
    Guid JobId,
    Guid LeaseId,
    int Attempt,
    string JobType,
    string MetadataKey,
    string MetadataValue);
