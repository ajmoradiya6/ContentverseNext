namespace Contentverse.Modules.Identity;

public sealed record ApplicationUser(
    string UserId,
    string TenantId,
    string DisplayName,
    string Email,
    bool IsActive,
    IReadOnlySet<string> Roles,
    IReadOnlySet<string> ExternalGroups,
    IReadOnlySet<ExternalIdentity> ExternalIdentities)
{
    public Guid? CanonicalUserId { get; init; }
    public bool EmailVerified { get; init; }
    public IReadOnlySet<string> Permissions { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyList<ResolvedAccessProfile> AccessProfiles { get; init; } = [];
}
