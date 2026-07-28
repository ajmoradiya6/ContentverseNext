using System.Text.Json;

namespace Contentverse.Modules.Identity;

public sealed record IdentityProviderRecord(
    string ProviderId,
    string TenantId,
    ExternalIdentityProviderType Type,
    string DisplayName,
    string? AuthorityUrl,
    string? ClientId,
    string? ClientSecretReference,
    JsonElement Metadata,
    bool IsEnabled,
    long Version,
    string UpdatedBy,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record SaveIdentityProviderCommand(
    string ProviderId,
    string TenantId,
    ExternalIdentityProviderType Type,
    string DisplayName,
    string? AuthorityUrl,
    string? ClientId,
    string? ClientSecretReference,
    JsonElement Metadata,
    bool IsEnabled,
    long? ExpectedVersion,
    string UpdatedBy);

public sealed record IdentityProviderHistoryEntry(
    Guid HistoryId,
    string ProviderId,
    ExternalIdentityProviderType Type,
    string DisplayName,
    string? AuthorityUrl,
    string? ClientId,
    string? ClientSecretReference,
    JsonElement Metadata,
    bool IsEnabled,
    long Version,
    string ChangedBy,
    DateTimeOffset ChangedAt);

public sealed class IdentityProviderConcurrencyException(string message) : InvalidOperationException(message);

public interface IIdentityProviderRepository
{
    ValueTask<IReadOnlyList<IdentityProviderRecord>> ListAsync(string tenantId, CancellationToken cancellationToken = default);
    ValueTask<IdentityProviderRecord> SaveAsync(SaveIdentityProviderCommand command, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<IdentityProviderHistoryEntry>> GetHistoryAsync(string tenantId, string providerId, int limit, CancellationToken cancellationToken = default);
}
