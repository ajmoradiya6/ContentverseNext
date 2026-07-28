using Contentverse.Modules.Licensing;
using Contentverse.Modules.Tenancy;
using Contentverse.Platform.Time;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlLicenseVerifier(
    ITenantEntitlementRepository entitlements,
    ISystemClock clock) : ILicenseVerifier
{
    public async ValueTask<EntitlementDecision> CheckEntitlementAsync(
        TenantContext tenant,
        string featureName,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tenant);

        if (string.IsNullOrWhiteSpace(featureName))
        {
            return EntitlementDecision.Denied(featureName, "Feature name is required.");
        }

        var entitlement = await entitlements.FindActiveEntitlementAsync(
            tenant.TenantId,
            featureName,
            clock.UtcNow,
            cancellationToken);

        return entitlement is null
            ? EntitlementDecision.Denied(
                featureName,
                "Feature is not included in active tenant entitlements.",
                LicenseTrustLevel.None)
            : EntitlementDecision.Allowed(
                featureName,
                $"Feature is included in tenant entitlements from {entitlement.Source}.",
                entitlement.Source switch
                {
                    "SignedLicense" => LicenseTrustLevel.Signed,
                    "SaasControlPlane" => LicenseTrustLevel.ControlPlane,
                    _ => LicenseTrustLevel.UnsignedDevelopment
                });
    }
}
