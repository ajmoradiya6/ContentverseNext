using System.Text.Json;

namespace Contentverse.Modules.Configuration;

public enum InsuranceConnectorConformanceSessionStatus
{
    Pending,
    Running,
    Succeeded,
    Failed,
    Cancelled,
    NeedsAttention
}

public enum InsuranceConnectorConformanceJobStatus
{
    Pending,
    Processing,
    Succeeded,
    Failed
}

public enum InsuranceConnectorConformanceExecutionKind { Initial, IdempotencyReplay }

public sealed record InsuranceConnectorConformanceSession(
    Guid SessionId, string TenantId, Guid AdapterId, Guid ConnectionId,
    long ConnectionVersion, string AdapterCode, string AdapterVersion, string CustomerSystemProfile,
    string ConnectorSubject,
    string ContractVersion, string ConformanceSuiteVersion,
    InsuranceConnectorConformanceSessionStatus Status,
    int TotalJobs, int SucceededJobs, int FailedJobs,
    InsuranceConnectorConformanceAttestation? Attestation,
    string? FailureCode, long Version, string CreatedBy,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, DateTimeOffset? CompletedAt);

public sealed record InsuranceConnectorConformanceJobLease(
    Guid JobId, Guid SessionId, Guid AdapterId, Guid ConnectionId,
    string AdapterCode, string AdapterVersion, string CustomerSystemProfile,
    string OperationCode, InsuranceConnectorConformanceExecutionKind ExecutionKind,
    JsonElement Request, int Attempt, int MaximumAttempts,
    Guid LeaseId, DateTimeOffset LeaseExpiresAt);

public sealed record InsuranceConnectorConformanceJobResult(
    Guid JobId, Guid SessionId, string OperationCode,
    InsuranceConnectorConformanceExecutionKind ExecutionKind,
    InsuranceConnectorConformanceJobStatus Status,
    JsonElement Request, JsonElement? Response, int Attempt, int MaximumAttempts,
    string? ErrorCode);

public sealed record InsuranceConnectorConformanceEvent(
    Guid EventId, Guid SessionId, string EntityType, Guid EntityId,
    string? OperationCode, string? PreviousStatus, string CurrentStatus,
    int? Attempt, string ActorUserId, DateTimeOffset OccurredAt);

public sealed record StartInsuranceConnectorConformanceSessionCommand(
    Guid SessionId, string TenantId, Guid AdapterId, long ExpectedAdapterVersion,
    int MaximumAttempts, string UserId);

public sealed record CompleteInsuranceConnectorConformanceJobCommand(
    string TenantId, Guid JobId, string WorkerId, Guid LeaseId, int ExpectedAttempt,
    bool Succeeded, JsonElement? Response, string? ErrorCode, string UserId);

public interface IInsuranceConnectorConformanceSessionRepository
{
    ValueTask<InsuranceConnectorConformanceSession> CreateAsync(
        StartInsuranceConnectorConformanceSessionCommand command,
        CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<InsuranceConnectorConformanceSession>> ListAsync(
        string tenantId, int limit, CancellationToken cancellationToken = default);
    ValueTask<InsuranceConnectorConformanceSession?> FindAsync(
        string tenantId, Guid sessionId, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<InsuranceConnectorConformanceJobLease>> ClaimAsync(
        string tenantId, string workerId, string userId, int take, TimeSpan lease,
        CancellationToken cancellationToken = default);
    ValueTask<Guid?> CompleteJobAsync(
        CompleteInsuranceConnectorConformanceJobCommand command,
        CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<InsuranceConnectorConformanceJobResult>> ListResultsAsync(
        string tenantId, Guid sessionId, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<InsuranceConnectorConformanceEvent>> ListEventsAsync(
        string tenantId, Guid sessionId, CancellationToken cancellationToken = default);
    ValueTask<InsuranceConnectorConformanceSession> FinalizeAsync(
        string tenantId, Guid sessionId, InsuranceConnectorConformanceAttestation? attestation,
        string? failureCode, string userId, CancellationToken cancellationToken = default);
    ValueTask<InsuranceConnectorConformanceSession> CancelAsync(
        string tenantId, Guid sessionId, long expectedVersion, string userId,
        CancellationToken cancellationToken = default);
}
