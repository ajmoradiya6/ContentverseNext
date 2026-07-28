using Contentverse.Modules.Tenancy;

namespace Contentverse.Modules.Licensing;

public interface ILicenseVerifier
{
    ValueTask<EntitlementDecision> CheckEntitlementAsync(
        TenantContext tenant,
        string featureName,
        CancellationToken cancellationToken = default);
}
