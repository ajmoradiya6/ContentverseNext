using System.Text.Json;

namespace Contentverse.Modules.UserPreferences;

public enum UserPreferenceSource { ProductDefault, Deployment, Tenant, Room, User, UserRoom }
public enum UserPreferenceValueType { String, Integer, Boolean, Json }

public sealed class UserPreferenceConcurrencyException(string message) : InvalidOperationException(message);

public sealed record ResolvedUserPreference(
    string PreferenceKey,
    UserPreferenceValueType ValueType,
    JsonElement Value,
    UserPreferenceSource Source,
    long Version,
    DateTimeOffset? UpdatedAt);

public sealed record UserPreferenceSet(
    Guid UserId,
    string TenantId,
    Guid? RoomId,
    IReadOnlyList<ResolvedUserPreference> Values);

public sealed record SaveUserPreferenceCommand(
    string TenantId,
    Guid? RoomId,
    string PreferenceKey,
    JsonElement Value,
    long? ExpectedVersion,
    string UpdatedBy);

public sealed record UserPreferenceHistoryEntry(
    Guid HistoryId,
    string PreferenceKey,
    Guid? RoomId,
    JsonElement? OldValue,
    JsonElement? NewValue,
    string Operation,
    long Version,
    string ChangedBy,
    DateTimeOffset ChangedAt);
