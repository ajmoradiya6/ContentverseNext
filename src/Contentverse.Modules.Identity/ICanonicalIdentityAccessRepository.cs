namespace Contentverse.Modules.Identity;

public interface ICanonicalIdentityAccessRepository
{
    ValueTask<CanonicalIdentityAccess> ProvisionAndResolveAsync(
        ApplicationUser externalUser,
        CancellationToken cancellationToken = default);
}
