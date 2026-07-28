using Contentverse.Modules.Tenancy;

namespace Contentverse.Modules.Identity;

public sealed record ExternalIdentityProvider(
    string ProviderId,
    TenantContext Tenant,
    ExternalIdentityProviderType Type,
    string DisplayName,
    bool IsEnabled);
