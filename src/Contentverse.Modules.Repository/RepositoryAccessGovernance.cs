namespace Contentverse.Modules.Repository;

public sealed record RepositoryAccessRequestRecord(
    Guid RequestId, Guid RequesterUserId, string RequesterName, Guid RoomId, Guid? FolderId,
    string ResourceName, Guid RepositoryRoleId, string RoleName, string Justification,
    string Status, DateTimeOffset RequestedAt, DateTimeOffset? DesiredExpiresAt,
    string? DecidedByName, DateTimeOffset? DecidedAt, string? DecisionNote,
    DateTimeOffset? AccessExpiresAt, int RequiredApprovalSteps, int CompletedApprovalSteps,
    string? FirstApproverName, DateTimeOffset? FirstApprovedAt);

public sealed record RepositoryAccessGrantReviewRecord(
    Guid GrantId, Guid RequestId, Guid UserId, string UserName, Guid RoomId, Guid? FolderId,
    string ResourceName, Guid RepositoryRoleId, string RoleName, DateTimeOffset GrantedAt,
    DateTimeOffset ExpiresAt, DateTimeOffset ReviewDueAt, string Status);

public sealed record CreateRepositoryAccessRequestCommand(
    string TenantId, Guid RequesterUserId, Guid RoomId, Guid? FolderId,
    Guid RepositoryRoleId, string Justification, DateTimeOffset? DesiredExpiresAt);

public sealed record DecideRepositoryAccessRequestCommand(
    string TenantId, Guid RequestId, string Decision, Guid DecidedByUserId, string DecidedBy,
    string? DecisionNote, DateTimeOffset? AccessExpiresAt);

public sealed record ReviewRepositoryAccessGrantCommand(
    string TenantId, Guid GrantId, string Decision, string ReviewedBy,
    string? ReviewNote, DateTimeOffset? ExpiresAt);

public sealed record RepositoryAccessGovernancePolicy(
    string TenantId, int DefaultMaximumDurationDays,
    IReadOnlyDictionary<string, int> RoleMaximumDurationDays,
    IReadOnlyList<string> SensitiveRoleCodes,
    bool RequireDecisionNote, int ReviewIntervalDays, int ReminderDays,
    int EscalationDays, bool NotifyAdministrators, IReadOnlyList<Guid> ReviewerUserIds,
    long Version);

public sealed record SaveRepositoryAccessGovernancePolicyCommand(
    string TenantId, int DefaultMaximumDurationDays,
    IReadOnlyDictionary<string, int> RoleMaximumDurationDays,
    IReadOnlyCollection<string> SensitiveRoleCodes,
    bool RequireDecisionNote, int ReviewIntervalDays, int ReminderDays,
    int EscalationDays, bool NotifyAdministrators, IReadOnlyCollection<Guid> ReviewerUserIds,
    long ExpectedVersion, string UpdatedBy);

public sealed record RepositoryGovernanceNotificationCandidate(
    string TenantId, Guid RecipientUserId, Guid? RoomId, Guid? FolderId, string Stage,
    string EntityType, Guid EntityId, string Title, string Message, string ActionUrl,
    bool Urgent, bool RouteToGovernanceReviewers);

public interface IRepositoryAccessGovernanceRepository
{
    ValueTask<RepositoryAccessRequestRecord> CreateRequestAsync(
        CreateRepositoryAccessRequestCommand command, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<RepositoryAccessRequestRecord>> ListMyRequestsAsync(
        string tenantId, Guid userId, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<RepositoryAccessRequestRecord>> ListRequestsAsync(
        string tenantId, string? status, CancellationToken cancellationToken = default);
    ValueTask<RepositoryAccessRequestRecord?> DecideRequestAsync(
        DecideRepositoryAccessRequestCommand command, CancellationToken cancellationToken = default);
    ValueTask<bool> CanCompleteSecondApprovalAsync(
        string tenantId, Guid requestId, Guid userId, string actorId, bool isTenantAdministrator,
        CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<Guid>> ListGovernanceReviewerUserIdsAsync(
        string tenantId, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<RepositoryAccessGrantReviewRecord>> ListGrantReviewsAsync(
        string tenantId, bool dueOnly, CancellationToken cancellationToken = default);
    ValueTask<RepositoryAccessGrantReviewRecord?> ReviewGrantAsync(
        ReviewRepositoryAccessGrantCommand command, CancellationToken cancellationToken = default);
    ValueTask<RepositoryAccessGovernancePolicy> GetPolicyAsync(
        string tenantId, CancellationToken cancellationToken = default);
    ValueTask<RepositoryAccessGovernancePolicy> SavePolicyAsync(
        SaveRepositoryAccessGovernancePolicyCommand command, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<RepositoryGovernanceNotificationCandidate>> ListNotificationCandidatesAsync(
        CancellationToken cancellationToken = default);
}

public sealed class RepositoryAccessGovernanceException(string message) : InvalidOperationException(message);
