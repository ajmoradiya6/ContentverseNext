using Contentverse.Platform.Time;

namespace Contentverse.Modules.Repository;

public sealed record DocumentCollaborationOptions(
    TimeSpan ViewerSessionLifetime,
    TimeSpan EditLeaseLifetime)
{
    public static DocumentCollaborationOptions Default { get; } = new(
        TimeSpan.FromSeconds(90),
        TimeSpan.FromSeconds(120));
}

public sealed record DocumentViewerSession(
    Guid SessionId,
    string UserId,
    string DisplayName,
    DateTimeOffset LastHeartbeatAt,
    DateTimeOffset ExpiresAt);

public sealed record DocumentEditLease(
    Guid LeaseId,
    Guid DocumentId,
    Guid SessionId,
    string HolderUserId,
    string HolderDisplayName,
    Guid BaseDocumentVersionId,
    Guid? WorkflowInstanceId,
    Guid? WorkflowWorkItemId,
    DateTimeOffset AcquiredAt,
    DateTimeOffset LastHeartbeatAt,
    DateTimeOffset ExpiresAt);

public sealed record DocumentCollaborationStatus(
    IReadOnlyList<DocumentViewerSession> Viewers,
    DocumentEditLease? ActiveEditor);

public enum EditLeaseAcquisitionOutcome
{
    Acquired,
    Renewed,
    HeldByAnotherSession
}

public sealed record EditLeaseAcquisition(
    EditLeaseAcquisitionOutcome Outcome,
    DocumentEditLease Lease);

public sealed record DocumentCollaborationRecoveryResult(
    int ExpiredViewerSessions,
    int ExpiredEditLeases);

public interface IDocumentCollaborationRepository
{
    ValueTask<bool> UpsertViewerSessionAsync(
        string tenantId, Guid documentId, Guid sessionId, string userId, string displayName,
        DateTimeOffset at, DateTimeOffset expiresAt, CancellationToken cancellationToken = default);
    ValueTask<bool> ReleaseViewerSessionAsync(
        string tenantId, Guid documentId, Guid sessionId, string userId,
        CancellationToken cancellationToken = default);
    ValueTask<DocumentCollaborationStatus> GetStatusAsync(
        string tenantId, Guid documentId, DateTimeOffset at,
        CancellationToken cancellationToken = default);
    ValueTask<EditLeaseAcquisition> TryAcquireEditLeaseAsync(
        string tenantId, Guid documentId, Guid sessionId, string userId, string displayName,
        Guid baseDocumentVersionId, Guid? workflowInstanceId, Guid? workflowWorkItemId,
        DateTimeOffset at, DateTimeOffset expiresAt, CancellationToken cancellationToken = default);
    ValueTask<DocumentEditLease?> HeartbeatEditLeaseAsync(
        string tenantId, Guid documentId, Guid leaseId, Guid sessionId, string userId,
        DateTimeOffset at, DateTimeOffset expiresAt, CancellationToken cancellationToken = default);
    ValueTask<DocumentEditLease?> FindOwnedActiveEditLeaseAsync(
        string tenantId, Guid documentId, Guid leaseId, Guid sessionId, string userId,
        DateTimeOffset at, CancellationToken cancellationToken = default);
    ValueTask<bool> ReleaseEditLeaseAsync(
        string tenantId, Guid documentId, Guid leaseId, Guid sessionId, string userId,
        string reason, DateTimeOffset at, CancellationToken cancellationToken = default);
    ValueTask<DocumentEditLease?> ForceReleaseActiveEditLeaseAsync(
        string tenantId, Guid documentId, string reason, DateTimeOffset at,
        CancellationToken cancellationToken = default);
    ValueTask<DocumentCollaborationRecoveryResult> RecoverStaleAsync(
        string tenantId, Guid documentId, DateTimeOffset at,
        CancellationToken cancellationToken = default);
}

public interface IDocumentCollaborationService
{
    ValueTask<bool> HeartbeatViewerAsync(string tenantId, Guid documentId, Guid sessionId,
        string userId, string displayName, CancellationToken cancellationToken = default);
    ValueTask<bool> LeaveViewerAsync(string tenantId, Guid documentId, Guid sessionId,
        string userId, CancellationToken cancellationToken = default);
    ValueTask<DocumentCollaborationStatus> GetStatusAsync(string tenantId, Guid documentId,
        CancellationToken cancellationToken = default);
    ValueTask<EditLeaseAcquisition> AcquireEditLeaseAsync(string tenantId, Guid documentId,
        Guid sessionId, string userId, string displayName, Guid baseDocumentVersionId,
        Guid? workflowInstanceId, Guid? workflowWorkItemId, CancellationToken cancellationToken = default);
    ValueTask<DocumentEditLease?> HeartbeatEditLeaseAsync(string tenantId, Guid documentId,
        Guid leaseId, Guid sessionId, string userId, CancellationToken cancellationToken = default);
    ValueTask<DocumentEditLease?> FindOwnedActiveEditLeaseAsync(string tenantId, Guid documentId,
        Guid leaseId, Guid sessionId, string userId, CancellationToken cancellationToken = default);
    ValueTask<bool> ReleaseEditLeaseAsync(string tenantId, Guid documentId, Guid leaseId,
        Guid sessionId, string userId, string reason, CancellationToken cancellationToken = default);
    ValueTask<DocumentEditLease?> ForceReleaseActiveEditLeaseAsync(string tenantId, Guid documentId,
        string reason, CancellationToken cancellationToken = default);
    ValueTask<DocumentCollaborationRecoveryResult> RecoverStaleAsync(string tenantId, Guid documentId,
        CancellationToken cancellationToken = default);
}

public sealed class DocumentCollaborationService(
    IDocumentCollaborationRepository repository,
    ISystemClock clock,
    DocumentCollaborationOptions options) : IDocumentCollaborationService
{
    public ValueTask<bool> HeartbeatViewerAsync(string tenantId, Guid documentId, Guid sessionId,
        string userId, string displayName, CancellationToken cancellationToken = default)
    {
        var now = clock.UtcNow;
        return repository.UpsertViewerSessionAsync(tenantId, documentId, sessionId, userId,
            displayName, now, now.Add(options.ViewerSessionLifetime), cancellationToken);
    }

    public ValueTask<bool> LeaveViewerAsync(string tenantId, Guid documentId, Guid sessionId,
        string userId, CancellationToken cancellationToken = default) =>
        repository.ReleaseViewerSessionAsync(tenantId, documentId, sessionId, userId, cancellationToken);

    public ValueTask<DocumentCollaborationStatus> GetStatusAsync(string tenantId, Guid documentId,
        CancellationToken cancellationToken = default) =>
        repository.GetStatusAsync(tenantId, documentId, clock.UtcNow, cancellationToken);

    public ValueTask<EditLeaseAcquisition> AcquireEditLeaseAsync(string tenantId, Guid documentId,
        Guid sessionId, string userId, string displayName, Guid baseDocumentVersionId,
        Guid? workflowInstanceId, Guid? workflowWorkItemId, CancellationToken cancellationToken = default)
    {
        var now = clock.UtcNow;
        return repository.TryAcquireEditLeaseAsync(tenantId, documentId, sessionId, userId,
            displayName, baseDocumentVersionId, workflowInstanceId, workflowWorkItemId,
            now, now.Add(options.EditLeaseLifetime), cancellationToken);
    }

    public ValueTask<DocumentEditLease?> HeartbeatEditLeaseAsync(string tenantId, Guid documentId,
        Guid leaseId, Guid sessionId, string userId, CancellationToken cancellationToken = default)
    {
        var now = clock.UtcNow;
        return repository.HeartbeatEditLeaseAsync(tenantId, documentId, leaseId, sessionId, userId,
            now, now.Add(options.EditLeaseLifetime), cancellationToken);
    }

    public ValueTask<DocumentEditLease?> FindOwnedActiveEditLeaseAsync(string tenantId, Guid documentId,
        Guid leaseId, Guid sessionId, string userId, CancellationToken cancellationToken = default) =>
        repository.FindOwnedActiveEditLeaseAsync(tenantId, documentId, leaseId, sessionId, userId,
            clock.UtcNow, cancellationToken);

    public ValueTask<bool> ReleaseEditLeaseAsync(string tenantId, Guid documentId, Guid leaseId,
        Guid sessionId, string userId, string reason, CancellationToken cancellationToken = default) =>
        repository.ReleaseEditLeaseAsync(tenantId, documentId, leaseId, sessionId, userId,
            NormalizeReason(reason), clock.UtcNow, cancellationToken);

    public ValueTask<DocumentEditLease?> ForceReleaseActiveEditLeaseAsync(string tenantId, Guid documentId,
        string reason, CancellationToken cancellationToken = default) =>
        repository.ForceReleaseActiveEditLeaseAsync(tenantId, documentId,
            NormalizeAdministrativeReason(reason), clock.UtcNow, cancellationToken);

    public ValueTask<DocumentCollaborationRecoveryResult> RecoverStaleAsync(string tenantId, Guid documentId,
        CancellationToken cancellationToken = default) =>
        repository.RecoverStaleAsync(tenantId, documentId, clock.UtcNow, cancellationToken);

    private static string NormalizeReason(string reason) => reason.Trim() switch
    {
        "Saved" => "Saved",
        "Closed" => "Closed",
        "Cancelled" => "Cancelled",
        "LostEligibility" => "LostEligibility",
        _ => "Released"
    };

    private static string NormalizeAdministrativeReason(string reason) => reason.Trim() switch
    {
        "AdministratorRecovery" => "AdministratorRecovery",
        _ => "AdministratorTakeover"
    };
}
