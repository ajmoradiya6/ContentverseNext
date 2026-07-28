using Contentverse.Modules.Licensing;

namespace Contentverse.Modules.FeatureFlags;

public sealed record FeatureFlagDecision(
    string FeatureName,
    bool IsEnabled,
    string Reason,
    LicenseTrustLevel LicenseTrustLevel);
