namespace Contentverse.Contracts.Jobs;

public sealed record DocumentProcessingResult(
    Guid JobId,
    string TenantId,
    DocumentJobType JobType,
    bool Succeeded,
    string Status,
    string? OutputObjectKey,
    string? ErrorCode,
    string? ErrorMessage,
    DateTimeOffset CompletedAt);
