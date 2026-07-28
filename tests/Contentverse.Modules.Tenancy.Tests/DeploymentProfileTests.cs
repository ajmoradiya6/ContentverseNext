using Contentverse.Modules.Tenancy;
using Contentverse.Platform.Deployment;
using Xunit;

namespace Contentverse.Modules.Tenancy.Tests;

public sealed class DeploymentProfileTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Unknown")]
    [InlineData("Hybrid")]
    public void Parse_rejects_missing_or_unsupported_modes(string? value)
    {
        var exception = Assert.Throws<InvalidOperationException>(
            () => DeploymentProfile.Parse(value));

        Assert.Contains("Deployment:Mode", exception.Message);
    }

    [Fact]
    public void Saas_profile_exposes_subscription_administration_only()
    {
        var profile = DeploymentProfile.Parse("SaaS");

        Assert.Equal(DeploymentMode.Saas, profile.Mode);
        Assert.Equal("Saas", profile.AdministrationExperience);
        Assert.True(profile.Capabilities.MemberInvitations);
        Assert.True(profile.Capabilities.SubscriptionManagement);
        Assert.False(profile.Capabilities.LicenseImport);
        Assert.False(profile.Capabilities.GroupMappings);
        Assert.False(profile.Capabilities.ConcurrentSeats);
    }

    [Fact]
    public void On_premises_profile_exposes_enterprise_license_administration()
    {
        var profile = DeploymentProfile.Parse("OnPremises");

        Assert.Equal(DeploymentMode.OnPremises, profile.Mode);
        Assert.Equal("OnPremises", profile.AdministrationExperience);
        Assert.False(profile.Capabilities.MemberInvitations);
        Assert.False(profile.Capabilities.SubscriptionManagement);
        Assert.True(profile.Capabilities.LicenseImport);
        Assert.True(profile.Capabilities.GroupMappings);
        Assert.True(profile.Capabilities.ConcurrentSeats);
    }

    [Fact]
    public void Tenant_mode_mismatch_fails_closed()
    {
        var profile = new DeploymentProfile(DeploymentMode.Saas);
        var tenant = new TenantRecord(
            "tenant-a",
            "Tenant A",
            DeploymentMode.OnPremises,
            TenantStatus.Active);

        var exception = Assert.Throws<DeploymentModeMismatchException>(
            () => profile.EnsureTenantCompatible(tenant));

        Assert.Equal(DeploymentMode.Saas, exception.ConfiguredMode);
        Assert.Equal(DeploymentMode.OnPremises, exception.ActualMode);
        Assert.Equal("tenant", exception.MismatchSource);
        Assert.Equal("tenant-a", exception.Identifier);
    }

    [Fact]
    public void License_mode_mismatch_fails_closed()
    {
        var profile = new DeploymentProfile(DeploymentMode.OnPremises);

        var exception = Assert.Throws<DeploymentModeMismatchException>(
            () => profile.EnsureLicenseCompatible(
                DeploymentMode.Saas,
                "license-a"));

        Assert.Equal("license", exception.MismatchSource);
        Assert.Equal("license-a", exception.Identifier);
    }
}
