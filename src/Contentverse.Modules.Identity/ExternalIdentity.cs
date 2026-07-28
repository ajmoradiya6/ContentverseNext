namespace Contentverse.Modules.Identity;

public sealed record ExternalIdentity(
    string ProviderId,
    string Subject,
    string? UserPrincipalName,
    string? Email);
