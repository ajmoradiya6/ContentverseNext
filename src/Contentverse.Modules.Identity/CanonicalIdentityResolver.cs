using Contentverse.Modules.Tenancy;

namespace Contentverse.Modules.Identity;

public sealed class CanonicalIdentityResolver(
    IIdentityResolver externalIdentityResolver,
    ICanonicalIdentityAccessRepository accessRepository) : IIdentityResolver
{
    public async ValueTask<IdentityResolutionResult> ResolveCurrentUserAsync(
        TenantContext tenant,
        CancellationToken cancellationToken = default)
    {
        var external = await externalIdentityResolver.ResolveCurrentUserAsync(tenant, cancellationToken);
        if (!external.IsAuthenticated || external.User is null)
        {
            return external;
        }

        var access = await accessRepository.ProvisionAndResolveAsync(external.User, cancellationToken);
        return IdentityResolutionResult.Authenticated(external.User with
        {
            UserId = access.CanonicalUserId.ToString(),
            CanonicalUserId = access.CanonicalUserId,
            IsActive = access.IsActive,
            Roles = access.AccessConfigurationExists
                ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                : external.User.Roles,
            Permissions = access.Permissions,
            AccessProfiles = access.AccessProfiles
        });
    }
}
