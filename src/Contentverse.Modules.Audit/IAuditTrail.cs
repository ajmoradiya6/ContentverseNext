namespace Contentverse.Modules.Audit;

public interface IAuditTrail
{
    ValueTask AppendAsync(
        AuditEvent auditEvent,
        CancellationToken cancellationToken = default);
}

public sealed record AuditEventRecord(
    Guid AuditEventId,
    string? UserId,
    string Action,
    string EntityType,
    string? EntityId,
    bool Succeeded,
    string? FailureReason,
    IReadOnlyDictionary<string, string> Metadata,
    DateTimeOffset OccurredAt);

public sealed record RepositoryPermissionAuditRecord(
    Guid AuditEventId,
    string? UserId,
    string ActorDisplayName,
    string Action,
    string EntityType,
    string? EntityId,
    bool Succeeded,
    string? FailureReason,
    IReadOnlyDictionary<string, string> Metadata,
    DateTimeOffset OccurredAt);

public sealed record RepositoryPermissionAuditPage(
    IReadOnlyList<RepositoryPermissionAuditRecord> Items,
    int Total,
    int Skip,
    int Take);

public interface IAuditTrailReader
{
    ValueTask<IReadOnlyList<AuditEventRecord>> ListAsync(
        string tenantId,
        int limit,
        CancellationToken cancellationToken = default);

    ValueTask<IReadOnlyList<AuditEventRecord>> ListForDocumentAsync(
        string tenantId,
        Guid documentId,
        int limit,
        CancellationToken cancellationToken = default);

    ValueTask<IReadOnlyList<AuditEventRecord>> ListAfterAsync(
        string tenantId,
        DateTimeOffset occurredAfter,
        Guid auditEventIdAfter,
        IReadOnlyCollection<string> actions,
        int limit,
        CancellationToken cancellationToken = default);

    ValueTask<RepositoryPermissionAuditPage> ListRepositoryPermissionHistoryAsync(
        string tenantId,
        string? action,
        string? userId,
        DateTimeOffset? occurredFrom,
        DateTimeOffset? occurredTo,
        int skip,
        int take,
        CancellationToken cancellationToken = default);
}
