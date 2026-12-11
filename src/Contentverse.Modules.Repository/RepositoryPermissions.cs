namespace Contentverse.Modules.Repository;

public static class RepositoryPermissionCodes
{
    public const string Browse = "repository.browse";
    public const string Read = "document.read";
    public const string Create = "document.create";
    public const string CreateFolder = "folder.create";
    public const string Modify = "document.modify";
    public const string CheckOut = "document.checkout";
    public const string Annotate = "document.annotate";
    public const string Delete = "document.delete";
    public const string Download = "document.download";
    public const string Print = "document.print";
    public const string Share = "document.share";
    public const string ParticipateInWorkflow = "workflow.task.participate";
    public const string ManageAccess = "repository.access.manage";
}

public sealed record RepositoryPermissionDefinition(
    string PermissionCode,
    string DisplayName,
    string? Description,
    string Category);

public sealed record RepositoryRoleRecord(
    Guid RepositoryRoleId,
    string? TenantId,
    string RoleCode,
    string DisplayName,
    string? Description,
    bool IsSystem,
    bool IsActive,
    long Version,
    IReadOnlyList<string> Permissions);

public sealed record SaveRepositoryRoleCommand(
    string TenantId,
    string RoleCode,
    string DisplayName,
    string? Description,
    bool IsActive,
    IReadOnlyCollection<string> Permissions,
    long? ExpectedVersion,
    string UpdatedBy);

public sealed record RepositoryGroupRecord(
    Guid GroupId,
    string TenantId,
    string GroupCode,
    string DisplayName,
    string? Description,
    string Source,
    string? ProviderId,
    string? ExternalGroupId,
    bool IsActive,
    long Version,
    IReadOnlyList<Guid> MemberUserIds);

public sealed record SaveRepositoryGroupCommand(
    Guid? GroupId,
    string TenantId,
    string GroupCode,
    string DisplayName,
    string? Description,
    bool IsActive,
    IReadOnlyCollection<Guid> MemberUserIds,
    long? ExpectedVersion,
    string UpdatedBy);

public sealed record RepositoryPrincipalRecord(
    string SubjectType,
    Guid SubjectId,
    string DisplayName,
    string? Detail,
    string Source);

public sealed record RepositoryAccessAssignmentRecord(
    Guid AssignmentId,
    string SubjectType,
    Guid SubjectId,
    string SubjectName,
    Guid? RepositoryRoleId,
    string? RoleCode,
    string? RoleName,
    string Effect);

public sealed record RepositoryRoomAccessOverview(
    Guid RoomId,
    string RoomCode,
    string DisplayName,
    string? Description,
    bool IsConfigured,
    long GroupAssignmentCount,
    long UserExceptionCount,
    long AssignmentCount,
    long RestrictedFolderCount);

public sealed record RepositoryAccessResolution(
    Guid RoomId,
    Guid? FolderId,
    string ResourceName,
    bool HasLocalOverride,
    string SourceType,
    Guid SourceId,
    string SourceName,
    long LocalVersion,
    bool CanManage,
    IReadOnlyList<RepositoryAccessAssignmentRecord> Assignments)
{
    public string AccessMode => RepositoryPermissionModel.ResolveAccessMode(
        new RepositoryPermissionLocation(RoomId, FolderId), HasLocalOverride).ToString();
}

public sealed record SaveRepositoryAccessAssignment(
    string SubjectType,
    Guid SubjectId,
    Guid? RepositoryRoleId,
    string Effect);

public sealed record SaveRepositoryAccessCommand(
    string TenantId,
    Guid RoomId,
    Guid? FolderId,
    IReadOnlyCollection<SaveRepositoryAccessAssignment> Assignments,
    long ExpectedVersion,
    string UpdatedBy,
    RepositoryFolderAccessMode AccessMode = RepositoryFolderAccessMode.Restricted);

public sealed record RepositoryPermissionPrincipal(
    Guid? CanonicalUserId,
    bool IsTenantAdministrator,
    bool CanManageLicensing,
    bool CanViewDocuments,
    bool CanManageDocuments,
    IReadOnlySet<string> ExternalGroups);

public sealed class RepositoryPermissionConcurrencyException(string message)
    : InvalidOperationException(message);

public sealed record RepositoryPermissionMatch(string Effect, bool IncludesPermission);

public sealed record RepositoryPermissionEvaluation(
    string PermissionCode,
    string DisplayName,
    string Category,
    bool Allowed,
    string ReasonCode,
    string Reason,
    IReadOnlyList<string> MatchedAssignments,
    IReadOnlyList<RepositoryPermissionTraceStep>? Trace = null);

public sealed record RepositoryPermissionTraceStep(
    string Stage, string Result, string Summary, IReadOnlyList<string> Evidence);

public sealed record SimulateRepositoryUserAccessCommand(
    string TenantId, Guid UserId, Guid RoomId, Guid? FolderId,
    string Effect, Guid? RepositoryRoleId, bool SimulateInactive);

public sealed record RepositoryAccessSimulationResult(
    RepositoryUserAccessReport Current, IReadOnlyList<RepositoryPermissionEvaluation> SimulatedPermissions,
    string Scenario, int AllowedBefore, int AllowedAfter,
    IReadOnlyList<string> NewlyAllowed, IReadOnlyList<string> NewlyDenied,
    bool IsPersisted, DateTimeOffset GeneratedAt);

public sealed record RepositoryUserAccessReport(
    Guid UserId,
    string UserDisplayName,
    string UserEmail,
    bool UserActive,
    Guid RoomId,
    Guid? FolderId,
    string ResourceName,
    string SourceType,
    Guid SourceId,
    string SourceName,
    bool HasSecurityScope,
    IReadOnlyList<string> RepositoryGroups,
    IReadOnlyList<string> ExternalGroups,
    DateTimeOffset? ExternalGroupsObservedAt,
    IReadOnlyList<string> AccessProfiles,
    IReadOnlyList<string> ProductPermissions,
    IReadOnlyList<RepositoryPermissionEvaluation> Permissions,
    DateTimeOffset GeneratedAt);

public static class RepositoryPermissionDecision
{
    public static bool Evaluate(
        bool productEligible,
        bool hasSecurityScope,
        IReadOnlyCollection<RepositoryPermissionMatch> matches)
    {
        if (!productEligible) return false;
        if (!hasSecurityScope) return false;
        if (matches.Any(value => value.Effect == "NoAccess")) return false;
        return matches.Any(value => value.Effect == "Allow" && value.IncludesPermission);
    }
}

public sealed record RepositoryAuthorizationReadiness(
    bool IsReady,
    bool CutoverMigrationApplied,
    bool LegacyGrantArchiveAvailable,
    long UnconfiguredRoomCount,
    long EmptyRestrictedScopeCount,
    long RestrictedScopeWithoutBrowseCount,
    long RestrictedScopeWithoutManagerCount,
    long PendingLegacyDocumentGrantReviewCount,
    DateTimeOffset CheckedAt,
    IReadOnlyList<string> Blockers)
{
    public static RepositoryAuthorizationReadiness Create(
        bool cutoverMigrationApplied,
        bool legacyGrantArchiveAvailable,
        long unconfiguredRoomCount,
        long emptyRestrictedScopeCount,
        long restrictedScopeWithoutBrowseCount,
        long restrictedScopeWithoutManagerCount,
        long pendingLegacyDocumentGrantReviewCount,
        DateTimeOffset checkedAt)
    {
        var blockers = new List<string>();
        if (!cutoverMigrationApplied)
            blockers.Add("Authorization cutover migration 0127 has not been applied.");
        if (!legacyGrantArchiveAvailable)
            blockers.Add("The legacy document-grant review archive is not available.");
        AddCount(blockers, unconfiguredRoomCount, "active room does", "active rooms do", "not have room access configured");
        AddCount(blockers, emptyRestrictedScopeCount, "restricted location has", "restricted locations have", "no assignments");
        AddCount(blockers, restrictedScopeWithoutBrowseCount, "restricted location has", "restricted locations have", "no Browse grant");
        AddCount(blockers, restrictedScopeWithoutManagerCount, "restricted location has", "restricted locations have", "no access manager");
        AddCount(blockers, pendingLegacyDocumentGrantReviewCount, "legacy document grant requires", "legacy document grants require", "review");
        return new(blockers.Count == 0, cutoverMigrationApplied, legacyGrantArchiveAvailable,
            unconfiguredRoomCount, emptyRestrictedScopeCount, restrictedScopeWithoutBrowseCount,
            restrictedScopeWithoutManagerCount, pendingLegacyDocumentGrantReviewCount,
            checkedAt, blockers);
    }

    private static void AddCount(List<string> blockers, long count, string singular, string plural, string detail)
    {
        if (count > 0) blockers.Add($"{count} {(count == 1 ? singular : plural)} {detail}.");
    }
}

public interface IRepositoryPermissionRepository
{
    ValueTask<IReadOnlyList<RepositoryPermissionDefinition>> ListPermissionDefinitionsAsync(
        CancellationToken cancellationToken = default);

    ValueTask<IReadOnlyList<RepositoryRoleRecord>> ListRolesAsync(
        string tenantId,
        CancellationToken cancellationToken = default);

    ValueTask<RepositoryRoleRecord> SaveRoleAsync(
        SaveRepositoryRoleCommand command,
        CancellationToken cancellationToken = default);

    ValueTask<IReadOnlyList<RepositoryGroupRecord>> ListGroupsAsync(
        string tenantId,
        CancellationToken cancellationToken = default);

    ValueTask<RepositoryGroupRecord> SaveGroupAsync(
        SaveRepositoryGroupCommand command,
        CancellationToken cancellationToken = default);

    ValueTask<IReadOnlyList<RepositoryPrincipalRecord>> ListPrincipalsAsync(
        string tenantId,
        CancellationToken cancellationToken = default);

    ValueTask<IReadOnlyList<RepositoryRoomAccessOverview>> ListRoomAccessOverviewAsync(
        string tenantId,
        CancellationToken cancellationToken = default);

    ValueTask<RepositoryAuthorizationReadiness> GetAuthorizationReadinessAsync(
        string? tenantId = null,
        CancellationToken cancellationToken = default);

    ValueTask<RepositoryAccessResolution?> ResolveAccessAsync(
        string tenantId,
        Guid roomId,
        Guid? folderId,
        RepositoryPermissionPrincipal principal,
        CancellationToken cancellationToken = default);

    ValueTask<RepositoryAccessResolution?> SaveAccessAsync(
        SaveRepositoryAccessCommand command,
        RepositoryPermissionPrincipal principal,
        CancellationToken cancellationToken = default);

    ValueTask<RepositoryAccessResolution?> ResetAccessAsync(
        string tenantId,
        Guid roomId,
        Guid folderId,
        long expectedVersion,
        string updatedBy,
        RepositoryPermissionPrincipal principal,
        CancellationToken cancellationToken = default);

    ValueTask<bool> CanManageAccessAsync(
        string tenantId,
        Guid roomId,
        Guid? folderId,
        RepositoryPermissionPrincipal principal,
        CancellationToken cancellationToken = default);

    ValueTask<bool> HasPermissionAsync(
        string tenantId,
        Guid roomId,
        Guid? folderId,
        RepositoryPermissionPrincipal principal,
        string permissionCode,
        CancellationToken cancellationToken = default);

    ValueTask<IReadOnlySet<Guid>> FilterDocumentsAsync(
        string tenantId,
        IReadOnlyCollection<Guid> documentIds,
        RepositoryPermissionPrincipal principal,
        string permissionCode,
        CancellationToken cancellationToken = default);

    ValueTask<IReadOnlySet<Guid>> FilterFoldersAsync(
        string tenantId,
        Guid roomId,
        IReadOnlyCollection<Guid> folderIds,
        RepositoryPermissionPrincipal principal,
        string permissionCode,
        CancellationToken cancellationToken = default);

    ValueTask<RepositoryUserAccessReport?> ExplainUserAccessAsync(
        string tenantId,
        Guid userId,
        Guid roomId,
        Guid? folderId,
        CancellationToken cancellationToken = default);

    ValueTask<RepositoryAccessSimulationResult?> SimulateUserAccessAsync(
        SimulateRepositoryUserAccessCommand command,
        CancellationToken cancellationToken = default);
}
