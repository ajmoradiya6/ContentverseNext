namespace Contentverse.Modules.Audit;

public sealed record AuditEvent(
    Guid AuditEventId,
    string TenantId,
    string? UserId,
    string Action,
    string EntityType,
    string? EntityId,
    bool Succeeded,
    string? FailureReason,
    IReadOnlyDictionary<string, string> Metadata,
    DateTimeOffset OccurredAt);
