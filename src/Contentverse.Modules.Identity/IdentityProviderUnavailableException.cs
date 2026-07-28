namespace Contentverse.Modules.Identity;

public sealed class IdentityProviderUnavailableException(
    string tenantId,
    string providerId) : Exception(
        $"Identity provider '{providerId}' is disabled or unavailable for tenant '{tenantId}'.")
{
    public string TenantId { get; } = tenantId;

    public string ProviderId { get; } = providerId;
}
