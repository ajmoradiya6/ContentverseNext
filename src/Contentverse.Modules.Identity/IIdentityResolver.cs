using Contentverse.Modules.Tenancy;

namespace Contentverse.Modules.Identity;

public interface IIdentityResolver
{
    ValueTask<IdentityResolutionResult> ResolveCurrentUserAsync(
        TenantContext tenant,
        CancellationToken cancellationToken = default);
}
