namespace Contentverse.Modules.Licensing;

public sealed record EntitlementDecision(
    string FeatureName,
    bool IsEntitled,
    string Reason,
    LicenseTrustLevel TrustLevel)
{
    public static EntitlementDecision Allowed(string featureName) =>
        new(
            featureName,
            IsEntitled: true,
            Reason: "Entitlement is enabled.",
            TrustLevel: LicenseTrustLevel.UnsignedDevelopment);

    public static EntitlementDecision Denied(string featureName, string reason) =>
        new(
            featureName,
            IsEntitled: false,
            Reason: reason,
            TrustLevel: LicenseTrustLevel.None);

    public static EntitlementDecision Allowed(
        string featureName,
        string reason,
        LicenseTrustLevel trustLevel) =>
        new(featureName, IsEntitled: true, reason, trustLevel);

    public static EntitlementDecision Denied(
        string featureName,
        string reason,
        LicenseTrustLevel trustLevel) =>
        new(featureName, IsEntitled: false, reason, trustLevel);
}
