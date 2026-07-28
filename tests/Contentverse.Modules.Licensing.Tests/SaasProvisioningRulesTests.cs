using Contentverse.Modules.Licensing;
using Xunit;

namespace Contentverse.Modules.Licensing.Tests;

public sealed class SaasProvisioningRulesTests
{
    [Fact]
    public void Valid_business_subscription_is_accepted()
    {
        SaasProvisioningRules.Validate(Command());
    }

    [Fact]
    public void Document_repository_feature_is_required()
    {
        var command = Command() with
        {
            FeatureCodes = new HashSet<string> { "viewer.annotations" }
        };

        var exception = Assert.Throws<ArgumentException>(
            () => SaasProvisioningRules.Validate(command));

        Assert.Contains("repository.documents", exception.Message);
    }

    [Theory]
    [InlineData("Tenant-A")]
    [InlineData("tenant a")]
    [InlineData("-tenant")]
    public void Tenant_id_must_be_a_lowercase_code(string tenantId)
    {
        var exception = Assert.Throws<ArgumentException>(
            () => SaasProvisioningRules.Validate(
                Command() with { TenantId = tenantId }));

        Assert.Contains(nameof(ProvisionSaasTenantCommand.TenantId), exception.Message);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1000001)]
    public void Purchased_capacity_is_bounded(int seats)
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => SaasProvisioningRules.Validate(
                Command() with { PurchasedSeats = seats }));
    }

    [Fact]
    public void Direct_signup_setup_accepts_zero_seats()
    {
        var command = Command() with
        {
            PurchasedSeats = 0,
            SubscriptionStatus = SaasSubscriptionStatus.Setup
        };

        SaasProvisioningRules.Validate(command);
    }

    [Fact]
    public void Active_subscription_rejects_zero_seats()
    {
        var command = Command() with { PurchasedSeats = 0 };

        Assert.Throws<ArgumentException>(
            () => SaasProvisioningRules.Validate(command));
    }

    [Fact]
    public void Setup_subscription_rejects_purchased_seats()
    {
        var command = Command() with
        {
            SubscriptionStatus = SaasSubscriptionStatus.Setup
        };

        Assert.Throws<ArgumentException>(
            () => SaasProvisioningRules.Validate(command));
    }

    [Theory]
    [InlineData("not-an-email")]
    [InlineData("one@example.com,two@example.com")]
    public void Owner_email_must_be_a_single_address(string email)
    {
        Assert.Throws<ArgumentException>(
            () => SaasProvisioningRules.Validate(
                Command() with { OwnerEmail = email }));
    }

    private static ProvisionSaasTenantCommand Command() =>
        new(
            "customer-a",
            "Customer A",
            "contentverse-saas-business",
            "Contentverse Business",
            15,
            new HashSet<string> { "repository.documents" },
            "owner@example.com",
            "Customer Owner",
            null,
            "keycloak",
            "https://identity.example.com/realms/contentverse",
            "contentverse-web",
            true);
}
