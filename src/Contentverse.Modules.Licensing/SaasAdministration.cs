using Contentverse.Modules.Tenancy;

namespace Contentverse.Modules.Licensing;

public enum SaasSubscriptionStatus
{
    Setup,
    Trialing,
    Active,
    PastDue,
    Suspended,
    Cancelled
}

public enum SaasContentRole
{
    Member,
    Viewer
}

public enum SaasMembershipStatus
{
    Active,
    Suspended,
    Removed
}

public enum SaasInvitationStatus
{
    Pending,
    Accepted,
    Revoked,
    Expired
}

public enum SaasRoomAccessScope
{
    None,
    Selected,
    AllCurrentAndFuture
}

public sealed record SaasRoomAccessRecord(
    Guid RoomId,
    string RoomCode,
    string DisplayName);

public sealed record SaasSubscriptionSummary(
    string TenantId,
    string PlanCode,
    string PlanName,
    SaasSubscriptionStatus Status,
    int PurchasedSeats,
    int AssignedSeats,
    int PendingSeats,
    int AvailableSeats,
    DateTimeOffset CurrentPeriodStartsAt,
    DateTimeOffset? CurrentPeriodEndsAt,
    long Version);

public sealed record SaasRoomOverviewSummary(
    int TotalRooms,
    int ActiveRooms,
    int ArchivedRooms,
    int AssignedUsers);

public sealed record SaasRoomOverviewItem(
    Guid RoomId,
    string RoomCode,
    string DisplayName,
    string? Description,
    string Status,
    int MemberCount,
    long DocumentCount,
    long StorageBytes,
    int ConfigurationOverrideCount,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset LastActivityAt);

public sealed record SaasRoomOverview(
    SaasRoomOverviewSummary Summary,
    IReadOnlyList<SaasRoomOverviewItem> Rooms);

public sealed record SaasMemberRecord(
    Guid UserId,
    string DisplayName,
    string Email,
    SaasContentRole? ContentRole,
    bool IsTenantAdministrator,
    bool IsTenantOwner,
    SaasRoomAccessScope RoomAccessScope,
    IReadOnlyList<SaasRoomAccessRecord> Rooms,
    SaasMembershipStatus Status,
    long Version,
    DateTimeOffset JoinedAt,
    DateTimeOffset UpdatedAt);

public sealed record SaasInvitationRecord(
    Guid InvitationId,
    string Email,
    string? DisplayName,
    SaasContentRole? ContentRole,
    bool IsTenantAdministrator,
    SaasRoomAccessScope RoomAccessScope,
    IReadOnlyList<SaasRoomAccessRecord> Rooms,
    SaasInvitationStatus Status,
    DateTimeOffset ExpiresAt,
    DateTimeOffset CreatedAt,
    long Version);

public sealed record CreatedSaasInvitation(
    SaasInvitationRecord Invitation,
    string AcceptanceToken);

public sealed record SaasInvitationPreview(
    Guid InvitationId,
    string TenantId,
    string TenantName,
    string Email,
    string? DisplayName,
    SaasContentRole? ContentRole,
    bool IsTenantAdministrator,
    SaasRoomAccessScope RoomAccessScope,
    IReadOnlyList<SaasRoomAccessRecord> Rooms,
    SaasInvitationStatus Status,
    DateTimeOffset ExpiresAt);

public sealed record SaasOrganizationMembership(
    string TenantId,
    string TenantName,
    SaasSubscriptionStatus SubscriptionStatus,
    SaasContentRole? ContentRole,
    bool IsTenantAdministrator,
    bool IsTenantOwner,
    TenantStatus OrganizationStatus,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ScheduledDeletionAt);

public sealed record SaasOrganizationDetails(
    string TenantId,
    string TenantName,
    SaasSubscriptionStatus SubscriptionStatus,
    TenantStatus OrganizationStatus,
    bool IsTenantAdministrator,
    bool IsTenantOwner,
    Guid CurrentUserId,
    int PurchasedSeats,
    int ActiveMembers,
    int ActiveRooms,
    long DocumentCount,
    DateTimeOffset CreatedAt,
    DateTimeOffset? DeletionRequestedAt,
    DateTimeOffset? ScheduledDeletionAt);

public sealed record CreateSaasInvitationCommand(
    string TenantId,
    string Email,
    string? DisplayName,
    SaasContentRole? ContentRole,
    bool IsTenantAdministrator,
    SaasRoomAccessScope RoomAccessScope,
    IReadOnlySet<Guid> RoomIds,
    Guid InvitedByUserId,
    DateTimeOffset ExpiresAt);

public sealed record UpdateSaasMemberCommand(
    string TenantId,
    Guid UserId,
    SaasContentRole? ContentRole,
    bool IsTenantAdministrator,
    SaasRoomAccessScope RoomAccessScope,
    IReadOnlySet<Guid> RoomIds,
    SaasMembershipStatus Status,
    long ExpectedVersion,
    Guid UpdatedByUserId);

public sealed class SaasAdministrationConflictException(
    string reasonCode,
    string message) : InvalidOperationException(message)
{
    public string ReasonCode { get; } = reasonCode;
}

public interface ISaasAdministrationRepository
{
    ValueTask<SaasSubscriptionSummary?> GetSubscriptionAsync(
        string tenantId,
        DateTimeOffset at,
        CancellationToken cancellationToken = default);

    ValueTask<SaasRoomOverview> GetRoomOverviewAsync(
        string tenantId,
        CancellationToken cancellationToken = default);

    ValueTask<IReadOnlyList<SaasMemberRecord>> ListMembersAsync(
        string tenantId,
        CancellationToken cancellationToken = default);

    ValueTask<IReadOnlyList<SaasMemberRecord>> ListMembersWithPermissionAsync(
        string tenantId,
        string permissionCode,
        CancellationToken cancellationToken = default);

    ValueTask<IReadOnlyList<SaasInvitationRecord>> ListInvitationsAsync(
        string tenantId,
        DateTimeOffset at,
        CancellationToken cancellationToken = default);

    ValueTask<CreatedSaasInvitation> CreateInvitationAsync(
        CreateSaasInvitationCommand command,
        DateTimeOffset at,
        CancellationToken cancellationToken = default);

    ValueTask<SaasInvitationPreview?> FindInvitationAsync(
        string acceptanceToken,
        DateTimeOffset at,
        CancellationToken cancellationToken = default);

    ValueTask<SaasMemberRecord> AcceptInvitationAsync(
        string acceptanceToken,
        Guid userId,
        string verifiedEmail,
        DateTimeOffset at,
        CancellationToken cancellationToken = default);

    ValueTask<SaasInvitationRecord?> RevokeInvitationAsync(
        string tenantId,
        Guid invitationId,
        Guid revokedByUserId,
        DateTimeOffset at,
        CancellationToken cancellationToken = default);

    ValueTask<SaasMemberRecord> UpdateMemberAsync(
        UpdateSaasMemberCommand command,
        DateTimeOffset at,
        CancellationToken cancellationToken = default);

    ValueTask<IReadOnlySet<Guid>> ListAccessibleRoomIdsAsync(
        string tenantId,
        Guid userId,
        CancellationToken cancellationToken = default);

    ValueTask<bool> CanAccessRoomAsync(
        string tenantId,
        Guid userId,
        Guid roomId,
        CancellationToken cancellationToken = default);
}

public interface ISaasOrganizationRepository
{
    ValueTask<IReadOnlyList<SaasOrganizationMembership>> ListForExternalIdentityAsync(
        string providerId,
        string providerSubject,
        CancellationToken cancellationToken = default);

    ValueTask<SaasOrganizationDetails?> FindForExternalIdentityAsync(
        string providerId,
        string providerSubject,
        string tenantId,
        CancellationToken cancellationToken = default);

    ValueTask RegisterDirectSignupAsync(
        string providerId,
        string providerSubject,
        string tenantId,
        DateTimeOffset at,
        CancellationToken cancellationToken = default);

    ValueTask RenameAsync(
        string tenantId,
        string displayName,
        DateTimeOffset at,
        CancellationToken cancellationToken = default);

    ValueTask RequestClosureAsync(
        string tenantId,
        Guid requestedByUserId,
        DateTimeOffset requestedAt,
        DateTimeOffset scheduledDeletionAt,
        CancellationToken cancellationToken = default);

    ValueTask RestoreAsync(
        string tenantId,
        DateTimeOffset at,
        CancellationToken cancellationToken = default);
}

public static class SaasMembershipRules
{
    public static bool ConsumesSeat(
        SaasContentRole? contentRole,
        SaasMembershipStatus status) =>
        contentRole is not null && status is not SaasMembershipStatus.Removed;

    public static void ValidateAccess(
        SaasContentRole? contentRole,
        bool isTenantAdministrator,
        SaasRoomAccessScope roomAccessScope,
        IReadOnlySet<Guid> roomIds)
    {
        if (contentRole is null && !isTenantAdministrator)
        {
            throw new ArgumentException(
                "A SaaS user must have content access or tenant-administrator access.");
        }
        if (contentRole is null && (roomAccessScope is not SaasRoomAccessScope.None || roomIds.Count > 0))
            throw new ArgumentException("Room access requires a content role.");
        if (contentRole is not null && roomAccessScope is SaasRoomAccessScope.None)
            throw new ArgumentException("Choose selected rooms or all current and future rooms for content access.");
        if (roomAccessScope is SaasRoomAccessScope.Selected && roomIds.Count == 0)
            throw new ArgumentException("Choose at least one room.");
        if (roomAccessScope is not SaasRoomAccessScope.Selected && roomIds.Count > 0)
            throw new ArgumentException("Explicit room IDs are only valid for selected-room access.");
    }
}
