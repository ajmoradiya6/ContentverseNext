namespace Contentverse.Modules.Identity;

public sealed record CanonicalIdentityAccess(
    Guid CanonicalUserId,
    bool IsActive,
    bool AccessConfigurationExists,
    IReadOnlySet<string> Permissions,
    IReadOnlyList<ResolvedAccessProfile> AccessProfiles);
