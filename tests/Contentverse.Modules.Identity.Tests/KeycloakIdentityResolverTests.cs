using System.Security.Claims;
using Contentverse.Modules.Identity;
using Contentverse.Modules.Tenancy;
using Contentverse.Platform.Deployment;
using Xunit;

namespace Contentverse.Modules.Identity.Tests;

public sealed class KeycloakIdentityResolverTests
{
    private static readonly TenantContext Tenant =
        new("tenant-a", "Tenant A", DeploymentMode.OnPremises);

    [Fact]
    public async Task Resolves_subject_from_standard_oidc_sub_claim()
    {
        var result = await CreateResolver(new Claim("sub", "keycloak-subject"))
            .ResolveCurrentUserAsync(Tenant);

        Assert.Equal("keycloak-subject", result.User?.UserId);
    }

    [Fact]
    public async Task Resolves_subject_from_mapped_name_identifier_claim()
    {
        var result = await CreateResolver(new Claim(ClaimTypes.NameIdentifier, "mapped-subject"))
            .ResolveCurrentUserAsync(Tenant);

        Assert.Equal("mapped-subject", result.User?.UserId);
    }

    [Fact]
    public async Task Rejects_token_without_email_claim()
    {
        var identity = new ClaimsIdentity(
            [new Claim("sub", "keycloak-subject"), new Claim("preferred_username", "test-user")],
            "Bearer");
        var resolver = new KeycloakIdentityResolver(
            new ClaimsPrincipal(identity),
            "keycloak",
            new Dictionary<string, IReadOnlySet<string>>(StringComparer.OrdinalIgnoreCase));

        await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await resolver.ResolveCurrentUserAsync(Tenant));
    }

    [Fact]
    public async Task Saas_requires_a_verified_email()
    {
        var tenant = Tenant with { DeploymentMode = DeploymentMode.Saas };

        await Assert.ThrowsAsync<IdentityEmailVerificationRequiredException>(
            async () => await CreateResolver(new Claim("sub", "keycloak-subject"))
                .ResolveCurrentUserAsync(tenant));
    }

    [Fact]
    public async Task Saas_accepts_a_verified_email()
    {
        var tenant = Tenant with { DeploymentMode = DeploymentMode.Saas };
        var resolver = CreateResolver(
            new Claim("sub", "keycloak-subject"),
            new Claim("email_verified", "true"));

        var result = await resolver.ResolveCurrentUserAsync(tenant);

        Assert.True(result.User?.EmailVerified);
    }

    private static KeycloakIdentityResolver CreateResolver(
        Claim subjectClaim,
        params Claim[] additionalClaims)
    {
        var identity = new ClaimsIdentity(
            [
                subjectClaim,
                new Claim("preferred_username", "test-user"),
                new Claim("email", "test-user@example.com"),
                .. additionalClaims
            ],
            "Bearer");

        return new KeycloakIdentityResolver(
            new ClaimsPrincipal(identity),
            "keycloak",
            new Dictionary<string, IReadOnlySet<string>>(StringComparer.OrdinalIgnoreCase));
    }
}
