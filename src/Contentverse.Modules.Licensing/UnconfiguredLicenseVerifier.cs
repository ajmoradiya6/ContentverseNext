using Contentverse.Modules.Tenancy;

namespace Contentverse.Modules.Licensing;

public sealed class UnconfiguredLicenseVerifier : ILicenseVerifier
{
    public ValueTask<EntitlementDecision> CheckEntitlementAsync(
        TenantContext tenant,
        string featureName,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tenant);

        var decision = string.IsNullOrWhiteSpace(featureName)
            ? EntitlementDecision.Denied(featureName, "Feature name is required.")
            : EntitlementDecision.Denied(featureName, "No license verifier has been configured.");

        return ValueTask.FromResult(decision);
    }
}
