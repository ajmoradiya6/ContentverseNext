namespace Contentverse.Modules.Repository;

public sealed record RepositoryApprovalAssignment(
    Guid AssignmentId, string SubjectType, Guid SubjectId, string SubjectName, string Source);

public sealed record RepositoryApprovalDelegationResolution(
    Guid RoomId, Guid? FolderId, string ResourceName, bool HasLocalOverride,
    string? SourceType, Guid? SourceId, string? SourceName, long LocalVersion,
    bool RequireSecondApproval, IReadOnlyList<RepositoryApprovalAssignment> Assignments);

public sealed record SaveRepositoryApprovalDelegationCommand(
    string TenantId, Guid RoomId, Guid? FolderId,
    IReadOnlyCollection<(string SubjectType, Guid SubjectId)> Assignments,
    bool RequireSecondApproval, long ExpectedVersion, string UpdatedBy);

public interface IRepositoryApprovalDelegationRepository
{
    ValueTask<RepositoryApprovalDelegationResolution?> ResolveAsync(
        string tenantId, Guid roomId, Guid? folderId, CancellationToken cancellationToken = default);
    ValueTask<RepositoryApprovalDelegationResolution?> SaveAsync(
        SaveRepositoryApprovalDelegationCommand command, CancellationToken cancellationToken = default);
    ValueTask<RepositoryApprovalDelegationResolution?> ResetAsync(
        string tenantId, Guid roomId, Guid folderId, long expectedVersion, string updatedBy,
        CancellationToken cancellationToken = default);
    ValueTask<bool> CanApproveAsync(
        string tenantId, Guid userId, Guid roomId, Guid? folderId, bool isTenantAdministrator,
        CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<Guid>> ListApproverUserIdsAsync(
        string tenantId, Guid roomId, Guid? folderId, CancellationToken cancellationToken = default);
}
