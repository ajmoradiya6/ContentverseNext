using Contentverse.Modules.Identity;
using Contentverse.Modules.Tenancy;
using Contentverse.Platform.Deployment;
using Xunit;

namespace Contentverse.Modules.Identity.Tests;

public sealed class CanonicalIdentityResolverTests
{
    private static readonly TenantContext Tenant =
        new("tenant-a", "Tenant A", DeploymentMode.OnPremises);

    [Fact]
    public async Task Authenticated_external_user_is_replaced_with_canonical_access()
    {
        var canonicalId = Guid.Parse("10000000-0000-0000-0000-000000000001");
        var profile = new ResolvedAccessProfile(
            Guid.NewGuid(), "enterprise-author", "Enterprise Author", Guid.NewGuid(), "enterprise-named", 100);
        var external = User("keycloak-subject");
        var resolver = new CanonicalIdentityResolver(
            new StubIdentityResolver(IdentityResolutionResult.Authenticated(external)),
            new StubAccessRepository(new CanonicalIdentityAccess(
                canonicalId, true, true,
                new HashSet<string>(StringComparer.OrdinalIgnoreCase) { IdentityPermissions.DocumentsManage },
                [profile])));

        var result = await resolver.ResolveCurrentUserAsync(Tenant);

        Assert.True(result.IsAuthenticated);
        Assert.NotNull(result.User);
        Assert.Equal(canonicalId, result.User.CanonicalUserId);
        Assert.Equal(canonicalId.ToString(), result.User.UserId);
        Assert.Empty(result.User.Roles);
        Assert.True(result.User.CanManageDocuments());
        Assert.Equal(profile, Assert.Single(result.User.AccessProfiles));
        Assert.Equal("keycloak-subject", Assert.Single(result.User.ExternalIdentities).Subject);
    }

    [Fact]
    public async Task Canonical_suspension_is_preserved()
    {
        var resolver = new CanonicalIdentityResolver(
            new StubIdentityResolver(IdentityResolutionResult.Authenticated(User("subject"))),
            new StubAccessRepository(new CanonicalIdentityAccess(
                Guid.NewGuid(), false, true,
                new HashSet<string>(StringComparer.OrdinalIgnoreCase) { IdentityPermissions.TenantAdmin },
                [])));

        var result = await resolver.ResolveCurrentUserAsync(Tenant);

        Assert.NotNull(result.User);
        Assert.False(result.User.IsActive);
    }

    [Fact]
    public async Task Anonymous_result_does_not_call_database_provisioning()
    {
        var repository = new StubAccessRepository(
            new CanonicalIdentityAccess(Guid.NewGuid(), true, true, new HashSet<string>(), []));
        var resolver = new CanonicalIdentityResolver(
            new StubIdentityResolver(IdentityResolutionResult.Anonymous("anonymous")), repository);

        var result = await resolver.ResolveCurrentUserAsync(Tenant);

        Assert.False(result.IsAuthenticated);
        Assert.Equal(0, repository.Calls);
    }

    [Fact]
    public void Tenant_admin_permission_grants_lifecycle_administration()
    {
        var user = User("subject") with
        {
            Permissions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                IdentityPermissions.TenantAdmin
            }
        };

        Assert.True(user.CanAdministerTenant());
        Assert.True(user.CanManageLicensing());
        Assert.False(user.CanManageDocuments());
    }

    private static ApplicationUser User(string subject) =>
        new(
            subject, Tenant.TenantId, "Test User", "test@example.com", true,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "/Contentverse/Authors" },
            new HashSet<ExternalIdentity>
            {
                new("keycloak", subject, "test-user", "test@example.com")
            });

    private sealed class StubIdentityResolver(IdentityResolutionResult result) : IIdentityResolver
    {
        public ValueTask<IdentityResolutionResult> ResolveCurrentUserAsync(
            TenantContext tenant,
            CancellationToken cancellationToken = default) => ValueTask.FromResult(result);
    }

    private sealed class StubAccessRepository(CanonicalIdentityAccess result)
        : ICanonicalIdentityAccessRepository
    {
        public int Calls { get; private set; }

        public ValueTask<CanonicalIdentityAccess> ProvisionAndResolveAsync(
            ApplicationUser externalUser,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            return ValueTask.FromResult(result);
        }
    }
}
