namespace Contentverse.Modules.Repository;

public sealed record RepositoryAccessRiskFinding(
    Guid FindingId, string TenantId, string Category, string Severity, string Status,
    string Title, string Description, string Recommendation, string? SubjectType,
    Guid? SubjectId, string? SubjectName, string? RoleName, Guid? RoomId, Guid? FolderId,
    string? ResourceName, string SourceType, Guid SourceId,
    IReadOnlyDictionary<string, string> Evidence, DateTimeOffset FirstDetectedAt,
    DateTimeOffset LastDetectedAt, string? AcknowledgedBy, DateTimeOffset? AcknowledgedAt,
    DateTimeOffset? ResolvedAt, long Version, string? RemediationAction = null,
    string? RemediatedBy = null, DateTimeOffset? RemediatedAt = null);

public sealed record RepositoryAccessRiskRemediationResult(
    RepositoryAccessRiskFinding Finding, string Action, Guid? ReplacementAssignmentId);

public sealed record RepositoryAccessRiskScanResult(
    string TenantId, int DetectedCount, int OpenCount, int AcknowledgedCount, int ResolvedCount,
    DateTimeOffset ScannedAt);

public interface IRepositoryAccessRiskRepository
{
    ValueTask<IReadOnlyList<RepositoryAccessRiskFinding>> ListAsync(
        string tenantId, string? status = null, string? severity = null, string? category = null,
        CancellationToken cancellationToken = default);
    ValueTask<RepositoryAccessRiskScanResult> ScanAsync(
        string tenantId, CancellationToken cancellationToken = default);
    ValueTask<int> ScanAllAsync(CancellationToken cancellationToken = default);
    ValueTask<RepositoryAccessRiskFinding?> SetStatusAsync(
        string tenantId, Guid findingId, string status, long expectedVersion, string actor,
        CancellationToken cancellationToken = default);
    ValueTask<RepositoryAccessRiskRemediationResult?> RemediateAsync(
        string tenantId, Guid findingId, string action, Guid? groupId,
        long expectedVersion, string actor, CancellationToken cancellationToken = default);
}
