namespace Contentverse.Modules.Identity;

public sealed record DirectorySyncPolicyRecord(
    string TenantId, string ProviderId, string ProviderName, bool IsEnabled,
    string MissingUserAction, int GracePeriodDays, bool ReactivateWhenFound,
    bool ReleaseNamedSeat, long Version, DateTimeOffset? LastSyncAt,
    string? LastSyncStatus, int LastUserCount, int LastGroupCount, string UpdatedBy);

public sealed record SaveDirectorySyncPolicyCommand(
    string TenantId, string ProviderId, bool IsEnabled, string MissingUserAction,
    int GracePeriodDays, bool ReactivateWhenFound, bool ReleaseNamedSeat,
    long? ExpectedVersion, string UpdatedBy);

public sealed record DirectorySnapshotUser(
    string Subject, string DisplayName, string Email, bool IsEnabled,
    IReadOnlyCollection<string> Groups);

public sealed record ApplyDirectorySnapshotCommand(
    string TenantId, string ProviderId, string Source, bool IsComplete,
    IReadOnlyCollection<DirectorySnapshotUser> Users, string AppliedBy);

public sealed record DirectorySyncRunRecord(
    Guid RunId, string TenantId, string ProviderId, string Source, string Status,
    bool IsComplete, int ReceivedUsers, int CreatedUsers, int UpdatedUsers,
    int SuspendedUsers, int ReactivatedUsers, int GroupMemberships,
    string? FailureReason, DateTimeOffset StartedAt, DateTimeOffset CompletedAt);

public sealed class DirectorySyncConcurrencyException(string message) : InvalidOperationException(message);

public interface IDirectorySynchronizationRepository
{
    ValueTask<IReadOnlyList<DirectorySyncPolicyRecord>> ListPoliciesAsync(
        string tenantId, CancellationToken cancellationToken = default);
    ValueTask<DirectorySyncPolicyRecord> SavePolicyAsync(
        SaveDirectorySyncPolicyCommand command, CancellationToken cancellationToken = default);
    ValueTask<DirectorySyncRunRecord> ApplySnapshotAsync(
        ApplyDirectorySnapshotCommand command, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<DirectorySyncRunRecord>> ListRunsAsync(
        string tenantId, string? providerId, int limit, CancellationToken cancellationToken = default);
}
