namespace Contentverse.Modules.Licensing;

public sealed record PermissionRecord(
    string PermissionCode,
    string DisplayName,
    string? Description,
    string? RequiredFeatureCode);

public sealed record SeatPoolAdministrationRecord(
    Guid SeatPoolId,
    string PoolCode,
    string DisplayName,
    string PlanCode,
    LicenseSeatType SeatType,
    int Capacity,
    int AssignedOrLeased,
    string Status,
    DateTimeOffset StartsAt,
    DateTimeOffset? ExpiresAt);

public sealed record AccessProfileRecord(
    Guid AccessProfileId,
    string TenantId,
    string ProfileCode,
    string DisplayName,
    string? Description,
    Guid? SeatPoolId,
    string? SeatPoolCode,
    int Priority,
    bool IsSystem,
    bool IsActive,
    long Version,
    string UpdatedBy,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<string> Permissions);

public sealed record SaveAccessProfileCommand(
    string TenantId,
    string ProfileCode,
    string DisplayName,
    string? Description,
    Guid? SeatPoolId,
    int Priority,
    bool IsActive,
    IReadOnlyCollection<string> Permissions,
    long? ExpectedVersion,
    string UpdatedBy);

public sealed record AccessProfileHistoryRecord(
    Guid HistoryId,
    Guid AccessProfileId,
    string ProfileCode,
    string DisplayName,
    string? Description,
    Guid? SeatPoolId,
    int Priority,
    bool IsSystem,
    bool IsActive,
    IReadOnlyList<string> Permissions,
    long Version,
    string ChangedBy,
    DateTimeOffset ChangedAt);

public sealed record ExternalGroupMappingRecord(
    Guid MappingId,
    string TenantId,
    string ProviderId,
    string ExternalGroupId,
    string? ExternalGroupPath,
    Guid AccessProfileId,
    string ProfileCode,
    int Priority,
    bool IsActive,
    long Version,
    string UpdatedBy,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record SaveExternalGroupMappingCommand(
    Guid MappingId,
    string TenantId,
    string ProviderId,
    string ExternalGroupId,
    string? ExternalGroupPath,
    Guid AccessProfileId,
    int Priority,
    bool IsActive,
    long? ExpectedVersion,
    string UpdatedBy);

public sealed record ExternalGroupMappingHistoryRecord(
    Guid HistoryId,
    Guid MappingId,
    string ProviderId,
    string ExternalGroupId,
    string? ExternalGroupPath,
    Guid AccessProfileId,
    int Priority,
    bool IsActive,
    long Version,
    string ChangedBy,
    DateTimeOffset ChangedAt);

public sealed record CanonicalUserRecord(
    Guid UserId,
    string DisplayName,
    string Email,
    bool IsActive,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record NamedSeatAssignmentRecord(
    Guid AssignmentId,
    Guid SeatPoolId,
    Guid UserId,
    string UserDisplayName,
    string UserEmail,
    Guid? AssignedByUserId,
    DateTimeOffset AssignedAt);

public sealed record NamedSeatAssignmentResult(
    bool Assigned,
    string ReasonCode,
    NamedSeatAssignmentRecord? Assignment);

public sealed class AccessAdministrationConcurrencyException(string message)
    : InvalidOperationException(message);

public interface IAccessAdministrationRepository
{
    ValueTask<IReadOnlyList<PermissionRecord>> ListPermissionsAsync(
        string tenantId,
        DateTimeOffset at,
        CancellationToken cancellationToken = default);

    ValueTask<IReadOnlyList<SeatPoolAdministrationRecord>> ListSeatPoolsAsync(
        string tenantId,
        DateTimeOffset at,
        CancellationToken cancellationToken = default);

    ValueTask<IReadOnlyList<AccessProfileRecord>> ListProfilesAsync(
        string tenantId,
        CancellationToken cancellationToken = default);

    ValueTask<AccessProfileRecord> SaveProfileAsync(
        SaveAccessProfileCommand command,
        DateTimeOffset at,
        CancellationToken cancellationToken = default);

    ValueTask<IReadOnlyList<AccessProfileHistoryRecord>> GetProfileHistoryAsync(
        string tenantId,
        Guid accessProfileId,
        int limit,
        CancellationToken cancellationToken = default);

    ValueTask<IReadOnlyList<ExternalGroupMappingRecord>> ListGroupMappingsAsync(
        string tenantId,
        CancellationToken cancellationToken = default);

    ValueTask<ExternalGroupMappingRecord> SaveGroupMappingAsync(
        SaveExternalGroupMappingCommand command,
        CancellationToken cancellationToken = default);

    ValueTask<IReadOnlyList<ExternalGroupMappingHistoryRecord>> GetGroupMappingHistoryAsync(
        string tenantId,
        Guid mappingId,
        int limit,
        CancellationToken cancellationToken = default);

    ValueTask<IReadOnlyList<CanonicalUserRecord>> ListUsersAsync(
        string tenantId,
        string? search,
        int limit,
        CancellationToken cancellationToken = default);

    ValueTask<IReadOnlyList<NamedSeatAssignmentRecord>> ListNamedAssignmentsAsync(
        string tenantId,
        Guid seatPoolId,
        CancellationToken cancellationToken = default);

    ValueTask<NamedSeatAssignmentResult> AssignNamedSeatAsync(
        string tenantId,
        Guid seatPoolId,
        Guid userId,
        Guid assignedByUserId,
        DateTimeOffset at,
        CancellationToken cancellationToken = default);

    ValueTask<bool> ReleaseNamedSeatAsync(
        string tenantId,
        Guid seatPoolId,
        Guid userId,
        Guid releasedByUserId,
        DateTimeOffset at,
        string reason,
        CancellationToken cancellationToken = default);
}
