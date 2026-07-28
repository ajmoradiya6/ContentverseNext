namespace Contentverse.Modules.Identity;

public sealed record IdentityResolutionResult(
    bool IsAuthenticated,
    ApplicationUser? User,
    string Reason)
{
    public static IdentityResolutionResult Authenticated(ApplicationUser user) =>
        new(IsAuthenticated: true, user, "User resolved.");

    public static IdentityResolutionResult Anonymous(string reason) =>
        new(IsAuthenticated: false, User: null, reason);
}
