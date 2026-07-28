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

public interface IAuditTrailReader
{
    ValueTask<IReadOnlyList<AuditEventRecord>> ListAsync(
        string tenantId,
        int limit,
        CancellationToken cancellationToken = default);
}
