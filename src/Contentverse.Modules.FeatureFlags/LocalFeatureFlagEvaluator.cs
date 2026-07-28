using Contentverse.Modules.Licensing;
using Contentverse.Modules.Tenancy;

namespace Contentverse.Modules.FeatureFlags;

public sealed class LocalFeatureFlagEvaluator(
    ITenantContextAccessor tenantContextAccessor,
    ILicenseVerifier licenseVerifier) : IFeatureFlagEvaluator
{
    public async ValueTask<FeatureFlagDecision> IsEnabledAsync(
        string featureName,
        CancellationToken cancellationToken = default)
    {
        var tenant = tenantContextAccessor.Current;
        var entitlement = await licenseVerifier.CheckEntitlementAsync(tenant, featureName, cancellationToken);

        if (!entitlement.IsEntitled)
        {
            return new FeatureFlagDecision(
                featureName,
                IsEnabled: false,
                entitlement.Reason,
                entitlement.TrustLevel);
        }

        return new FeatureFlagDecision(
            featureName,
            IsEnabled: true,
            "Feature flag and entitlement checks passed.",
            entitlement.TrustLevel);
    }
}
