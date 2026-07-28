using Contentverse.Modules.Identity;

namespace Contentverse.Modules.UserPreferences;

public interface IUserPreferenceRepository
{
    ValueTask<UserPreferenceSet> ResolveAllAsync(ApplicationUser user, Guid? roomId, CancellationToken cancellationToken = default);
    ValueTask<ResolvedUserPreference> SaveAsync(ApplicationUser user, SaveUserPreferenceCommand command, CancellationToken cancellationToken = default);
    ValueTask<bool> ResetAsync(ApplicationUser user, string tenantId, Guid? roomId, string preferenceKey, long? expectedVersion, string changedBy, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<UserPreferenceHistoryEntry>> GetHistoryAsync(ApplicationUser user, string tenantId, Guid? roomId, string preferenceKey, int limit, CancellationToken cancellationToken = default);
}

public interface IUserPreferenceResolver
{
    ValueTask<UserPreferenceSet> ResolveAllAsync(ApplicationUser user, Guid? roomId, CancellationToken cancellationToken = default);
    void InvalidateUser(string tenantId, string externalUserId);
    void InvalidateTenant(string tenantId);
}
